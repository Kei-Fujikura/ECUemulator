using Ecu.StateMachine;
using System.Globalization;

namespace Ecu.Uart;

public sealed partial class ExcelProduct
{
    public sealed record Delivery(string Machine,string Event,int ActionRow,Transition Change);
    public IReadOnlyList<Delivery> Deliveries {get; private set;}=[];
    public IReadOnlyList<int> ActionRows {get; private set;}=[];
    const int MaxDeliveries=32;

    // All state changes happen under Machine.Atomic. Variable writes and publications
    // are staged separately and only become visible when the queue has drained.
    sealed class Chain(ExcelProduct product,Machine machine)
    {
        readonly Configuration config=product.ruleset.Configuration;
        readonly Dictionary<string,string> staged=new();
        readonly Queue<Step> pending=new();
        readonly List<Delivery> delivered=[];
        readonly List<int> ran=[];
        int emissions;
        readonly HashSet<string> exited=new();
        readonly Dictionary<string,string> current=machine.Status.ToDictionary(s=>s.Name,s=>s.State);
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;

        public void Stage(Variable? variable,int? value,FieldValues? fields)
        {
            if(fields!=null)
                foreach(var pair in fields.Values) staged[pair.Key]=pair.Value;
            if(variable!=null && value is int n)
            {
                if(!variable.Allows(n)) throw new FormatException($"{variable.Name} の範囲外");
                staged[variable.Name]=n.ToString(Inv);
            }
        }
        void Run(string state,string trigger,int? input=null)
        {
            if(!product.steps.TryGetValue((state,trigger),out var program)) return;
            var context=new Dictionary<string,decimal>();
            foreach(var v in product.variables.Values.Where(v=>v.Numeric))
            {
                var raw=staged.GetValueOrDefault(v.Name,v.Value);
                if(!decimal.TryParse(raw,NumberStyles.Float,Inv,out var d) || d==0 && double.Parse(raw,Inv)!=0)
                    throw new FormatException($"{v.Name} が演算範囲外です。");
                context[v.Name]=d;
            }
            foreach(var leaf in config.Leaves)
                foreach(var name in config.Ancestors(leaf)) context["State."+name]=0;
            foreach(var leaf in current.Values)
                foreach(var name in config.Ancestors(leaf)) context["State."+name]=1;
            if(input.HasValue) context["Rx.Value"]=input.Value;
            foreach(var p in machine.Inputs)
            {
                context[p.Port.Name+".Voltage"]=p.Volts;
                context[p.Port.Name+".On"]=p.IsOn?1:0;
            }
            foreach(var step in program)
            {
                try
                {
                    if(step.When?.Invoke(context)==0)
                    {
                        if(step.Operation==Op.Require) throw new FormatException($"アクション!C{step.Row} 条件不成立");
                        continue;
                    }
                    ran.Add(step.Row);
                    if(step.Operation==Op.Require) continue;
                    if(step.Operation==Op.Emit)
                    {
                        if(++emissions>MaxDeliveries)
                            throw new FormatException($"アクション!{step.Row} 内部イベントが {MaxDeliveries} 件を超えました。循環を確認してください。");
                        pending.Enqueue(step);
                        continue;
                    }
                    var dest=step.Target!;
                    decimal next=step.Value!(context)+(step.Operation==Op.Add?context[dest.Name]:0);
                    string text=dest.Type==Kind.Float32?((float)next).ToString("R",Inv):next.ToString("0.############################",Inv);
                    if(!dest.Accepts(text)) throw new FormatException($"アクション!F{step.Row} {dest.Name} の範囲外または小数");
                    staged[dest.Name]=text;
                    context[dest.Name]=decimal.Parse(text,NumberStyles.Float,Inv);
                }
                catch(ArithmeticException){throw new FormatException($"アクション!{step.Row} ゼロ除算または桁あふれ");}
            }
        }
        void Exit(string from,string to)
        {
            foreach(string name in config.Ancestors(from).Except(config.Ancestors(to)))
            {
                exited.Add(name);
                Run(name,"@Exit");
            }
        }
        void Enter(string from,string to)
        {
            foreach(string name in config.Path(to).Except(config.Ancestors(from))) Run(name,"@Entry");
        }
        public void Initialize()
        {
            foreach(var state in current.Values)
                foreach(var name in config.Path(state)) Run(name,"@Entry");
        }
        public void Voltage(VoltageChange change)
        {
            foreach(var hop in change.Hops)
            {
                Exit(hop.From,hop.To);
                current[config.Owner(hop.To)]=hop.To;
                Enter(hop.From,hop.To);
            }
        }
        public Transition Fire(string trigger,int? input,MatchedRule[] matches,string? destination=null)
        {
            foreach(var m in matches) Exit(m.Before.State,config.Target(m.Before.State,m.Rule));
            foreach(var m in matches)
                if(m.Rule.Output==Output.Reply) Run(m.Rule.From,trigger,input);
            var change=machine.Apply(trigger,input,destination);
            foreach(var t in change.All()) current[config.Owner(t.After.State)]=t.After.State;
            foreach(var t in change.All()) Enter(t.Before.State,t.After.State);
            return change;
        }
        public void Finish()
        {
            while(pending.TryDequeue(out var step))
            {
                var matches=machine.Match(step.Event!,null,step.Destination);
                if(matches.Length!=1 || matches[0].Rule.Output!=Output.Reply)
                    throw new FormatException($"アクション!{step.Row} {step.Destination} が {step.Event} を受理できません。");
                var change=Fire(step.Event!,null,matches,step.Destination);
                delivered.Add(new(step.Destination!,step.Event!,step.Row,change));
            }
            foreach(var pair in staged) product.variables[pair.Key].Value=pair.Value;
            product.activeStates.ExceptWith(exited);
            product.Deliveries=delivered.AsReadOnly();
            product.ActionRows=ran.AsReadOnly();
        }
    }

    void ClearChain()
    {
        Deliveries=[];
        ActionRows=[];
        LastIssue=null;
    }
    void PublishDeliveries()
    {
        foreach(var d in Deliveries) Publish(d.Event,d.Change);
    }

    public void Initialize(Machine machine,long now)
    {
        Reset();
        ClearChain();
        machine.Atomic(()=>{
            var chain=new Chain(this,machine);
            chain.Initialize();
            chain.Finish();
            return true;
        });
        SyncState(machine,now);
    }

    public VoltageChange ApplyVoltage(Machine machine,string name,decimal volts,long now)
    {
        ClearChain();
        try
        {
            var result=machine.Atomic(()=>{
                var chain=new Chain(this,machine);
                var voltage=machine.SetVoltage(name,volts);
                chain.Voltage(voltage);
                chain.Finish();
                return voltage;
            });
            SyncState(machine,now);
            PublishDeliveries();
            return result;
        }
        catch(FormatException ex){LastIssue=ex.Message;throw;}
    }

    Transition Execute(Machine machine,string trigger,int? input,Variable? variable,int? update,FieldValues? fields=null)
    {
        ClearChain();
        var matches=machine.Match(trigger,input);
        var first=matches.FirstOrDefault();
        var before=first?.Before??machine.Current;
        if(fields?.Error is string error)
        {
            LastIssue=error;
            return new(before,before,first?.Rule.Output==Output.Silent?Output.Silent:Output.Reject,first?.Rule.Row);
        }
        if(first==null) return new(before,before,Output.Reject,null);
        if(steps.Count==0 && update==null && fields==null) return machine.Apply(trigger,input);
        try
        {
            return machine.Atomic(()=>{
                var chain=new Chain(this,machine);
                if(first.Rule.Output==Output.Reply) chain.Stage(variable,update,fields);
                var change=chain.Fire(trigger,input,matches);
                chain.Finish();
                return change;
            });
        }
        catch(FormatException ex)
        {
            LastIssue=ex.Message;
            return new(before,before,Output.Reject,first.Rule.Row);
        }
    }
}
