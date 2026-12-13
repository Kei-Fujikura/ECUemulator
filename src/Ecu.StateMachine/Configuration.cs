namespace Ecu.StateMachine;

public sealed record StateNode(string Machine,string Name,string? Parent=null,string? InitialChild=null,int? InitialValue=null,int Row=0);
public sealed record MachineStatus(string Name,string State,int Value,string[] Path);
public sealed record MatchedRule(string Machine,Snapshot Before,Rule Rule);
public sealed record VoltageHop(string From,string To,int Row);

// State names are workbook-wide keys, so legacy rules, actions and timers need no extra columns.
public sealed class Configuration
{
    readonly Dictionary<string,StateNode> nodes=new(StringComparer.Ordinal);
    readonly Dictionary<string,string[]> paths=new(StringComparer.Ordinal);
    public IReadOnlyList<StateNode> Nodes {get;}
    public IReadOnlyList<Snapshot> Starts {get;}
    public bool Explicit=>Nodes.Count!=0;
    public string Owner(string state)=>nodes[state].Machine;
    public IEnumerable<string> Ancestors(string state)=>paths.TryGetValue(state,out var path)?Array.AsReadOnly(path):[];
    public string[] Path(string state)=>paths[state].Reverse().ToArray();
    public string Leaf(string state)
    {
        while(nodes[state].InitialChild is string child) state=child;
        return state;
    }
    public string Target(string current,Rule rule)=>rule.From==rule.To?current:Leaf(rule.To);
    public IEnumerable<string> Leaves=>nodes.Values.Where(n=>n.InitialChild==null).Select(n=>n.Name);

    // Expand inherited rules for the editor. A child can override only part of a numeric range.
    public IEnumerable<Rule> Effective(Definition definition,string leaf)
    {
        var scopes=Ancestors(leaf).ToHashSet();
        foreach(var group in definition.Rules.Where(r=>scopes.Contains(r.From)).GroupBy(r=>r.Event))
        {
            if(definition.Find(leaf,group.Key) is {} plain)
                yield return plain with {From=leaf,To=Target(leaf,plain)};
            var cuts=group.Where(r=>r.Min.HasValue).SelectMany(r=>new long[]{r.Min!.Value,(long)r.Max!.Value+1})
                .Distinct().Order().ToArray();
            for(int i=0;i+1<cuts.Length;i++)
                if(definition.Find(leaf,group.Key,(int)cuts[i]) is {} rule)
                    yield return rule with {From=leaf,To=Target(leaf,rule),Min=(int)cuts[i],Max=(int)(cuts[i+1]-1)};
        }
    }

    internal Configuration(Snapshot initial,IReadOnlyList<Rule> rules,IEnumerable<StateNode>? declared)
    {
        Nodes=Array.AsReadOnly(declared?.ToArray()??[]);
        if(declared!=null && !Explicit) throw new FormatException("状態構成 に定義行がありません。");
        var items=Explicit?Nodes:rules.Select(r=>r.From).Distinct().Select(s=>new StateNode("Main",s));
        foreach(var n in items)
            if(string.IsNullOrWhiteSpace(n.Machine) || string.IsNullOrWhiteSpace(n.Name) || !nodes.TryAdd(n.Name,n))
                throw new FormatException($"状態構成 の状態名 {n.Name} が空または重複しています。マシン名も確認してください。");
        if(!nodes.ContainsKey(initial.State)) throw new FormatException($"初期状態 {initial.State} の定義がありません。");
        var parents=nodes.Values.Select(n=>n.Parent).ToHashSet();
        foreach(var n in nodes.Values)
        {
            if(n.Parent!=null && (!nodes.TryGetValue(n.Parent,out var parent) || parent.Machine!=n.Machine))
                throw new FormatException($"状態構成 {n.Name} の親 {n.Parent} が未定義または別マシンです。");
            if(parents.Contains(n.Name)!=(n.InitialChild!=null) || n.InitialChild!=null &&
                (!nodes.TryGetValue(n.InitialChild,out var child) || child.Parent!=n.Name))
                throw new FormatException($"状態構成 {n.Name} の直下にある初期子状態を指定してください。");
        }
        foreach(var n in nodes.Values)
        {
            List<string> chain=[];
            var seen=new HashSet<string>();
            for(string? state=n.Name;state!=null;state=nodes[state].Parent)
            {
                if(!seen.Add(state)) throw new FormatException($"状態構成 {state} の親子関係が循環しています。");
                chain.Add(state);
            }
            paths[n.Name]=chain.ToArray();
        }
        var primary=Owner(initial.State);
        List<Snapshot> starts=[initial with {State=Leaf(initial.State)}];
        foreach(var group in nodes.Values.GroupBy(n=>n.Machine))
        {
            var start=group.Where(n=>n.InitialValue!=null).ToArray();
            if(group.Key==primary)
            {
                if(start.Length!=0) throw new FormatException($"主マシン {primary} の初期値は状態遷移!D4 のみに指定します。");
                continue;
            }
            if(start.Length!=1) throw new FormatException($"状態構成 {group.Key} は初期状態の 1 行だけに初期値を指定します。");
            starts.Add(new(Leaf(start[0].Name),start[0].InitialValue!.Value));
        }
        Starts=starts.AsReadOnly();
        foreach(var r in rules)
            if(!nodes.ContainsKey(r.From)||!nodes.ContainsKey(r.To)||Owner(r.From)!=Owner(r.To))
                throw new FormatException($"状態遷移!{r.Row} 状態が未定義またはマシンをまたぐ遷移です。");
    }
}
