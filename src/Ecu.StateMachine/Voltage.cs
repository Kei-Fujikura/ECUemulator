namespace Ecu.StateMachine;

public sealed record AnalogPort(string Name, decimal Minimum, decimal Maximum, decimal Initial,
    decimal On, decimal Off, int Row = 0);
public sealed record VoltageRule(string From, string RequiredOn, string RequiredOff, string To, int Row = 0);
public sealed record PortReading(AnalogPort Port, decimal Volts, bool IsOn);
public sealed record VoltageChange(Snapshot Before, Snapshot After, string Cause, IReadOnlyList<int> Rows)
{
    public IReadOnlyList<VoltageHop> Hops {get;init;}=Array.Empty<VoltageHop>();
}

internal sealed class VoltageLogic
{
    sealed record Guard(VoltageRule Rule, Dictionary<string, bool> Conditions);
    readonly Dictionary<string, List<Guard>> guards = new();
    public IReadOnlyList<AnalogPort> Ports { get; }

    readonly Configuration configuration;
    public VoltageLogic(IEnumerable<AnalogPort> ports, IEnumerable<VoltageRule> rules, Configuration config)
    {
        configuration=config;
        var states=config.Leaves.SelectMany(config.Ancestors).ToHashSet();
        Ports = Array.AsReadOnly(ports.ToArray());
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Ports)
        {
            if (string.IsNullOrWhiteSpace(p.Name) || p.Name != p.Name.Trim() || p.Name.Contains(',') || !names.Add(p.Name))
                throw new FormatException($"電圧ポート {p.Row} 行目の名前が空、重複、または不正です。");
            if (p.Minimum > p.Off || p.Off >= p.On || p.On > p.Maximum ||
                p.Initial < p.Minimum || p.Initial > p.Maximum)
                throw new FormatException($"電圧ポート {p.Row} 行目は最小 ≦ OFF ＜ ON ≦ 最大、初期値は範囲内にしてください。");
        }
        foreach (var rule in rules)
        {
            if (!states.Contains(rule.From) || !states.Contains(rule.To) || rule.From == rule.To || config.Owner(rule.From)!=config.Owner(rule.To))
                throw new FormatException($"電圧遷移 {rule.Row} 行目の状態名または遷移先が不正です。");
            var conditions = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            void Add(string csv, bool on)
            {
                if (string.IsNullOrWhiteSpace(csv)) return;
                foreach (var name in csv.Split(',', StringSplitOptions.TrimEntries))
                    if (!names.Contains(name) || !conditions.TryAdd(name, on))
                        throw new FormatException($"電圧遷移 {rule.Row} 行目のポート「{name}」が未定義または重複しています。");
            }
            Add(rule.RequiredOn, true);
            Add(rule.RequiredOff, false);
            if (conditions.Count == 0) throw new FormatException($"電圧遷移 {rule.Row} 行目に条件がありません。");
            if (!guards.TryGetValue(rule.From, out var list)) guards.Add(rule.From, list = []);
            foreach (var other in list)
                if (!conditions.Any(pair => other.Conditions.TryGetValue(pair.Key, out var expected) && pair.Value != expected))
                    throw new FormatException($"電圧遷移 {other.Rule.Row} 行目と {rule.Row} 行目が同時に成立します。");
            list.Add(new(rule, conditions));
        }
    }

    public VoltageChange Evaluate(Snapshot start, Dictionary<string, PortReading> readings, string cause)
    {
        var state = start.State;
        var seen = new HashSet<string>();
        var rows = new List<int>();
        List<VoltageHop> hops=[];
        while (true)
        {
            var guard = configuration.Ancestors(state).SelectMany(s=>guards.GetValueOrDefault(s)??[])
                .FirstOrDefault(g => g.Conditions.All(c => readings[c.Key].IsOn == c.Value));
            if (guard == null) break;
            if (!seen.Add(state)) throw new FormatException($"電圧遷移が循環します。{string.Join(", ", rows)} 行目を確認してください。");
            rows.Add(guard.Rule.Row);
            var next=configuration.Leaf(guard.Rule.To);
            hops.Add(new(state,next,guard.Rule.Row));
            state=next;
        }
        return new(start, start with { State = state }, cause, rows.AsReadOnly()){Hops=hops.AsReadOnly()};
    }
}
