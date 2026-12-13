namespace Ecu.StateMachine;

public enum Update { Keep, Input }
public enum Output { Reply, Reject, Silent }
public sealed record Rule(string From, string Event, int? Min, int? Max, string To,
    Update Update, Output Output, int Row = 0);
public sealed record Snapshot(string State, int Value);
public sealed record Transition(Snapshot Before, Snapshot After, Output Output, int? Row)
{
    public string? RuleState {get;init;}
    public IReadOnlyList<Transition> Others {get;init;}=Array.Empty<Transition>();
    public IEnumerable<Transition> All()
    {
        yield return this;
        foreach(var item in Others) yield return item;
    }
}

/// <summary>Immutable rules. Null bounds mean an event with no numeric argument.</summary>
public sealed class Definition
{
    readonly Dictionary<(string, string), Rule[]> index;
    public Snapshot Initial { get; }
    public IReadOnlyList<Rule> Rules { get; }
    public IReadOnlyList<VoltageRule> VoltageRules { get; }
    public Configuration Configuration {get;}

    internal VoltageLogic Voltage { get; }
    public IReadOnlyList<AnalogPort> Ports => Voltage.Ports;

    public Definition(Snapshot initial, IEnumerable<Rule> rules) : this(initial, rules, null, null) { }

    public Definition(Snapshot initial, IEnumerable<Rule> rules, IEnumerable<AnalogPort>? ports,
        IEnumerable<VoltageRule>? voltageRules = null,IEnumerable<StateNode>? nodes=null)
    {
        Initial = initial;
        Rules = Array.AsReadOnly(rules.ToArray());
        Configuration=new(initial,Rules,nodes);
        foreach (var r in Rules)
        {
            if (string.IsNullOrWhiteSpace(r.From) || string.IsNullOrWhiteSpace(r.Event))
                throw new FormatException($"{r.Row} 行目の状態名、イベントまたは遷移先 {r.To} を確認してください。");
            if ((r.Min == null) != (r.Max == null) || r.Min > r.Max || r.Min == null && r.Update == Update.Input
                || !Enum.IsDefined(r.Update) || !Enum.IsDefined(r.Output))
                throw new FormatException($"{r.Row} 行目の入力範囲または動作が不正です。");
        }
        VoltageRules=Array.AsReadOnly((voltageRules??[]).ToArray());
        Voltage = new(ports ?? [], VoltageRules, Configuration);
        index = Rules.GroupBy(r => (r.From, r.Event))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Min).ToArray());
        foreach (var set in index.Values)
            for (int i = 1; i < set.Length; i++)
                if (set[i].Min == null || set[i - 1].Max >= set[i].Min)
                    throw new FormatException($"{set[i - 1].Row} 行目と {set[i].Row} 行目の条件が重複しています。");
    }

    public Rule? Find(string state, string trigger, int? input = null)
    {
        foreach(var scope in Configuration.Ancestors(state))
            if(index.TryGetValue((scope,trigger),out var candidates))
            {
                var found=candidates.FirstOrDefault(r=>input==null?r.Min==null:r.Min<=input && input<=r.Max);
                if(found!=null) return found;
            }
        return null;
    }
}

/// <summary>One instance per ECU. Calls from multiple transport adapters are serialized.</summary>
public sealed class Machine
{
    readonly object gate = new();
    readonly Definition definition;
    readonly Dictionary<string, PortReading> inputs = new(StringComparer.OrdinalIgnoreCase);
    Snapshot[] active;
    public Machine(Definition definition)
    {
        this.definition = definition;
        foreach (var p in definition.Ports)
            inputs.Add(p.Name, new(p, p.Initial, p.Initial >= p.On));
        active=definition.Configuration.Starts.ToArray();
        InitialChange=Evaluate("初期電圧");
    }
    VoltageChange Evaluate(string cause)
    {
        var results=active.Select(s=>definition.Voltage.Evaluate(s,inputs,cause)).ToArray();
        active=results.Select(r=>r.After).ToArray();
        if(results.Length==1) return results[0];
        return results[0] with {Rows=results.SelectMany(r=>r.Rows).ToArray(),
            Hops=results.SelectMany(r=>r.Hops).ToArray()};
    }

    public VoltageChange InitialChange { get; }
    public PortReading[] Inputs { get { lock (gate) return inputs.Values.ToArray(); } }

    public VoltageChange SetVoltage(string name, decimal volts)
    {
        lock (gate)
        {
            if (!inputs.TryGetValue(name, out var previous)) throw new ArgumentException($"未定義ポート {name}");
            var port = previous.Port;
            if (volts < port.Minimum || volts > port.Maximum)
                throw new ArgumentOutOfRangeException(nameof(volts), $"{name} は {port.Minimum}～{port.Maximum} V です。");
            bool on = volts >= port.On || previous.IsOn && volts > port.Off;
            inputs[name] = new(port, volts, on);
            try
            {
                return Evaluate($"{port.Name}  {volts} V  {(on ? "ON" : "OFF")}");
            }
            catch { inputs[name] = previous; throw; }
        }
    }
    public Snapshot Current { get { lock (gate) return active[0]; } }
    public MachineStatus[] Status
    {
        get { lock(gate) return active.Select(s=>new MachineStatus(definition.Configuration.Owner(s.State),
            s.State,s.Value,definition.Configuration.Path(s.State))).ToArray(); }
    }
    // A cascade commits as a unit, including voltage input changes.
    public T Atomic<T>(Func<T> operation)
    {
        lock(gate)
        {
            var states=active.ToArray();
            var readings=inputs.Values.ToArray();
            try { return operation(); }
            catch
            {
                active=states;
                foreach(var reading in readings) inputs[reading.Port.Name]=reading;
                throw;
            }
        }
    }
    public MatchedRule[] Match(string trigger,int? input=null)=>Match(trigger,input,null);
    public MatchedRule[] Match(string trigger,int? input,string? target)
    {
        lock(gate)
        {
            List<MatchedRule> found=[];
            foreach(var state in active)
                if((target==null || definition.Configuration.Owner(state.State)==target) && definition.Find(state.State,trigger,input) is {} r)
                    found.Add(new(definition.Configuration.Owner(state.State),state,r));
            return found.ToArray();
        }
    }

    public Transition Apply(string trigger,int? input=null)=>Apply(trigger,input,null);
    public Transition Apply(string trigger,int? input,string? target)
    {
        lock (gate)
        {
            var matches=Match(trigger,input,target);
            if(matches.Length==0) return new(active[0],active[0],Output.Reject,null);
            var steps=new List<Transition>();
            foreach(var (name,before,rule) in matches)
            {
                var after=new Snapshot(definition.Configuration.Target(before.State,rule),
                    rule.Update==Update.Input?input!.Value:before.Value);
                steps.Add(new(before,after,rule.Output,rule.Row){RuleState=definition.Configuration.Explicit?rule.From:null});
            }
            foreach(var step in steps) active[Array.IndexOf(active,step.Before)]=step.After;
            return steps.Count==1?steps[0]:steps[0] with {Others=steps.Skip(1).ToArray()};
        }
    }
}


