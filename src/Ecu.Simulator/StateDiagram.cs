using Ecu.StateMachine;

namespace Ecu.Simulator;

internal record StateMove(DateTimeOffset Time,string From,string To,string Source,int Row,bool Voltage)
{
    public string Clock=>Time.ToString("HH:mm:ss.fff");
    public string Route=>$"{From} → {To}";
    public string Reference=>DiagramRule.Location(Row,Voltage);
}
internal record DiagramSnapshot(Definition Definition,int Generation,Snapshot Current,string Last,StateMove[] Moves)
{
    public MachineStatus[] Machines {get;init;}=[];
}

// An isolated, event-only machine. It intentionally has no I/O, clock or product actions.
internal sealed class DiagramTrial(Definition definition)
{
    readonly Machine machine=new(new Definition(definition.Initial,definition.Rules,null,null,
        definition.Configuration.Explicit?definition.Configuration.Nodes:null));
    public Snapshot Current=>machine.Current;
    public MachineStatus[] Machines=>machine.Status;
    public Rule[] Choices=>Machines.SelectMany(s=>definition.Configuration.Effective(definition,s.State)).ToArray();
    public Transition Send(string trigger,string argument)
    {
        int? input=null;
        if(!string.IsNullOrWhiteSpace(argument))
        {
            if(!int.TryParse(argument,out int n)) throw new FormatException("入力値は整数で指定してください。");
            input=n;
        }
        return machine.Apply(trigger,input);
    }
}
internal record DiagramRule(int Row,bool Voltage,string From,string To,string Event,string Condition,string Update,string Output)
{
    internal static string Location(int n,bool voltage)=>n==0?"標準":n<0?$"新規 {-n}":$"{(voltage?"電圧遷移":"状態遷移")}!{n}";
    public string Reference=>Location(Row,Voltage);
    public string Caption=>Condition=="" ? Event : $"{Event}  {Condition}";
    public bool Same(StateMove move)=>Voltage==move.Voltage && Row==move.Row && From==move.From && To==move.To;
}
internal record DiagramLink(int Start,int End,int Lane,DiagramRule[] Rules)
{
    public bool Forward=>Start<End;
    public string Caption=>Rules.Length==1 ? Rules[0].Caption : $"{Rules[0].Caption}  +{Rules.Length-1}";
}
internal sealed class StateDiagram
{
    public string[] States {get;}
    public DiagramRule[] Rules {get;}
    public List<DiagramLink> Links {get;}=[];
    public Dictionary<string,int> Loops {get;}
    public HashSet<string> Unreachable {get;}
    public StateDiagram(Definition definition,string? machine=null)
    {
        var config=definition.Configuration;
        var eventRules=config.Explicit?config.Leaves.SelectMany(s=>config.Effective(definition,s)):definition.Rules;
        var voltages=config.Explicit?config.Leaves.SelectMany(s=>definition.VoltageRules
            .Where(r=>config.Ancestors(s).Contains(r.From)).Select(r=>r with {From=s,To=config.Leaf(r.To)})):definition.VoltageRules;
        Rules=eventRules.Where(r=>machine==null || config.Owner(r.From)==machine).Select(r=>new DiagramRule(r.Row,false,r.From,r.To,r.Event,
            r.Min==null?"":r.Min==r.Max?$"= {r.Min}":$"{r.Min}～{r.Max}",r.Update.ToString(),r.Output.ToString()))
            .Concat(voltages.Where(r=>machine==null || config.Owner(r.From)==machine).Select(r=>new DiagramRule(r.Row,true,r.From,r.To,"電圧",
                string.Join(" ・ ",new[]{r.RequiredOn==""?"":r.RequiredOn+" ON",r.RequiredOff==""?"":r.RequiredOff+" OFF"}.Where(s=>s!="")),"Keep","—"))).ToArray();
        Loops=Rules.Where(r=>r.From==r.To).GroupBy(r=>r.From).ToDictionary(g=>g.Key,g=>g.Count());
        var edges=Rules.Where(r=>r.From!=r.To).ToLookup(r=>r.From);
        var order=new List<string>();
        var seen=new HashSet<string>();
        Unreachable=new();
        foreach(var start in config.Starts)
        {
            if(machine!=null && config.Owner(start.State)!=machine) continue;
            int first=order.Count;
            order.Add(start.State);
            seen.Add(start.State);
            for(int n=first;n<order.Count;n++)
                foreach(var edge in edges[order[n]])
                    if(seen.Add(edge.To)) order.Add(edge.To);
            foreach(var leaf in config.Leaves.Where(s=>config.Owner(s)==config.Owner(start.State) && !seen.Contains(s)))
                if(Unreachable.Add(leaf)) order.Add(leaf);
        }
        States=order.ToArray();
        RouteLinks();
    }

    // Only the drawing is narrowed. The searchable table keeps the full definition.
    public StateDiagram Nearby(IEnumerable<string> current)=>new(this,current);
    StateDiagram(StateDiagram all,IEnumerable<string> current)
    {
        var centers=current.Intersect(all.States).ToHashSet();
        Rules=all.Rules.Where(r=>centers.Contains(r.From)||centers.Contains(r.To)).ToArray();
        var before=Rules.Where(r=>centers.Contains(r.To)).Select(r=>r.From).Except(centers);
        var after=Rules.Where(r=>centers.Contains(r.From)).Select(r=>r.To).Except(centers);
        var neighbours=before.Concat(after).Distinct().ToArray();
        int half=neighbours.Length/2;
        States=neighbours.Take(half).Concat(centers).Concat(neighbours.Skip(half)).ToArray();
        Loops=all.Loops;
        Unreachable=all.Unreachable;
        RouteLinks();
    }

    void RouteLinks()
    {
        var index=States.Select((s,i)=>(s,i)).ToDictionary(p=>p.s,p=>p.i);
        // Short edges stay close to the state cards. Forward and reverse routes use separate lanes.
        var lanes=new Dictionary<bool,List<List<(int Lo,int Hi)>>>{{true,[]},{false,[]}};
        foreach(var group in Rules.Where(r=>r.From!=r.To).GroupBy(r=>(Start:index[r.From],End:index[r.To]))
            .OrderBy(g=>Math.Abs(g.Key.End-g.Key.Start)))
        {
            var (a,b)=group.Key;
            int lo=Math.Min(a,b),hi=Math.Max(a,b);
            var pool=lanes[a<b];
            int lane=pool.FindIndex(track=>track.All(t=>hi<=t.Lo || lo>=t.Hi));
            if(lane<0){ lane=pool.Count; pool.Add([]); }
            pool[lane].Add((lo,hi));
            Links.Add(new(a,b,lane,group.ToArray()));
        }
    }
}
