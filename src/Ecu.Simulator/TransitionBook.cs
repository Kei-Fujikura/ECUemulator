using Ecu.StateMachine;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using System.Collections.ObjectModel;

namespace Ecu.Simulator;

internal sealed class TransitionRow
{
    public int Row {get;init;}
    public string Number=>Row==0?"新規":Row.ToString();
    public string From {get;set;}="";
    public string Event {get;set;}="";
    public string Min {get;set;}="";
    public string Max {get;set;}="";
    public string To {get;set;}="";
    public Update Update {get;set;}
    public Output Output {get;set;}
    public TransitionRow() {}
    public TransitionRow(Rule rule,bool copy=false)
    {
        Row=copy?0:rule.Row;
        From=rule.From; Event=rule.Event;
        Min=rule.Min?.ToString()??""; Max=rule.Max?.ToString()??"";
        To=rule.To; Update=rule.Update; Output=rule.Output;
    }
    public Rule Parse(int row)
    {
        int? Bound(string s)=>string.IsNullOrWhiteSpace(s)?null:int.TryParse(s,out int n)?n:
            throw new FormatException($"状態遷移!{row}   上下限には整数を指定します。");
        return new(From.Trim(),Event.Trim(),Bound(Min),Bound(Max),To.Trim(),Update,Output,row);
    }
    public static object?[] Cells(Rule r)=>[r.From,r.Event,r.Min,r.Max,r.To,r.Update.ToString(),r.Output.ToString()];
}

internal sealed class NodeRow
{
    public int Row {get;init;}
    public string Number=>Row==0?"新規":Row.ToString();
    public string Machine {get;set;}="";
    public string Name {get;set;}="";
    public string Parent {get;set;}="";
    public string Child {get;set;}="";
    public string Value {get;set;}="";
    public NodeRow() {}
    public NodeRow(StateNode n)
    {
        Row=n.Row; Machine=n.Machine; Name=n.Name; Parent=n.Parent??"";
        Child=n.InitialChild??""; Value=n.InitialValue?.ToString()??"";
    }
    public StateNode Parse()
    {
        string? Optional(string s)=>string.IsNullOrWhiteSpace(s)?null:s.Trim();
        int? value=Optional(Value)==null?null:int.TryParse(Value,out var v) && v is >=0 and <=100?v:
            throw new FormatException($"状態構成 {Name} の初期値は 0～100 の整数で指定します。");
        return new(Machine.Trim(),Name.Trim(),Optional(Parent),Optional(Child),value,Row);
    }
    public static object?[] Cells(StateNode n)=>[n.Machine,n.Name,n.Parent,n.InitialChild,n.InitialValue];
}
internal sealed class ActionRow
{
    public int Row {get;init;}
    public string Number=>Row==0?"新規":Row.ToString();
    public string State {get;set;}="";
    public string Event {get;set;}="";
    public string Condition {get;set;}="";
    public string Operation {get;set;}="Set";
    public string Target {get;set;}="";
    public string Expression {get;set;}="";
    public object?[] Cells()=>new[]{State,Event,Condition,Operation,Target,Expression}
        .Select(s=>string.IsNullOrWhiteSpace(s)?null:(object)s.Trim()).ToArray();
}
internal sealed class TransitionBook
{
    readonly string source;
    readonly Definition original;
    readonly byte[] hash;
    public ObservableCollection<TransitionRow> Rows {get;}
    public ObservableCollection<NodeRow> Nodes {get;}
    public ObservableCollection<ActionRow> Actions {get;}=[];
    readonly Dictionary<int,object?[]> originalActions=new();
    public bool HasActions {get;}
    public string Initial {get;set;}
    public string Value {get;set;}
    public Definition Original=>original;
    public Definition Preview()
    {
        if(!int.TryParse(Value,out int initial) || initial is <0 or >100)
            throw new FormatException("初期値は 0～100 の整数です。");
        int next=0;
        return new Definition(new(Initial.Trim(),initial),Rows.Select(r=>r.Parse(r.Row==0?--next:r.Row)),
            original.Ports,original.VoltageRules,original.Configuration.Explicit?Nodes.Select(n=>n.Parse()):null);
    }
    public TransitionBook(string path)
    {
        source=path;
        using(var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            hash=SHA256.HashData(input);
        ExcelTable.Sheet? sheet=null;
        original=ExcelTable.Load(path,(names,read)=>{
            if(names.Contains("アクション")) sheet=read("アクション",["現在状態","イベント","条件式","操作","変数","式"]);
        });
        HasActions=sheet!=null;
        if(sheet!=null)
            foreach(int n in sheet.Rows)
            {
                string Cell(string col)=>sheet.Cells.GetValueOrDefault(col+n,"");
                var row=new ActionRow{Row=n,State=Cell("A"),Event=Cell("B"),Condition=Cell("C"),
                    Operation=Cell("D"),Target=Cell("E"),Expression=Cell("F")};
                originalActions[n]=row.Cells();
                Actions.Add(row);
            }
        Nodes=new(original.Configuration.Nodes.Select(n=>new NodeRow(n)));
        Initial=original.Initial.State;
        Value=original.Initial.Value.ToString();
        Rows=new(original.Rules.Select(r=>new TransitionRow(r)));
    }

    public void Save(string destination,string[] reserved)
    {
        if(!Path.GetExtension(destination).Equals(".xlsx",StringComparison.OrdinalIgnoreCase) || File.Exists(destination))
            throw new IOException("新しい .xlsx ファイル名を指定してください。上書きはできません。");
        if(!int.TryParse(Value,out int initial) || initial is <0 or >100)
            throw new FormatException("初期値は 0～100 の整数です。");
        var current=Rows.Where(r=>r.Row>0).ToDictionary(r=>r.Row,r=>r.Parse(r.Row));
        int newRow=original.Rules.Max(r=>r.Row);
        var added=Rows.Where(r=>r.Row==0).Select(r=>r.Parse(++newRow)).ToArray();
        var draft=Preview();
        var temp=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!,Guid.NewGuid()+".xlsx");
        File.Copy(source,temp);
        try
        {
            using(var input=File.OpenRead(temp))
                if(!SHA256.HashData(input).SequenceEqual(hash))
                    throw new IOException("編集中に元の Excel が変更されました。保存内容を確認し、編集画面を開き直してください。");
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Update))
            {
                if(added.Length>0) WorkbookXml.Append(zip,"状態遷移",added.Select(TransitionRow.Cells).ToArray());
                var (doc,part)=WorkbookXml.OpenSheet(zip,"状態遷移");
                var x=doc.Root!.Name.Namespace;
                var map=doc.Root.Element(x+"sheetData")!.Elements(x+"row").ToDictionary(r=>(int)r.Attribute("r")!);
                void Set(int n,int col,object? value)
                {
                    var row=map[n];
                    var letter=(char)('A'+col);
                    var address=letter.ToString()+n;
                    var cell=row.Elements(x+"c").FirstOrDefault(c=>(string?)c.Attribute("r")==address);
                    if(cell==null)
                    {
                        if(value==null) return;
                        var next=row.Elements(x+"c").FirstOrDefault(c=>((string)c.Attribute("r")!)[0]>letter);
                        cell=new XElement(x+"c",new XAttribute("r",address));
                        if(next==null) row.Add(cell); else next.AddBeforeSelf(cell);
                    }
                    cell.RemoveNodes();
                    cell.SetAttributeValue("t",value==null?null:value is int?"n":"inlineStr");
                    if(value!=null) cell.Add(value is int?new XElement(x+"v",value):
                        new XElement(x+"is",new XElement(x+"t",value)));
                }
                Set(4,1,Initial.Trim());
                Set(4,3,initial);
                foreach(var old in original.Rules)
                {
                    if(current.TryGetValue(old.Row,out var rule) && rule==old) continue;
                    var cells=rule==null?new object?[7]:TransitionRow.Cells(rule);
                    for(int col=0;col<7;col++) Set(old.Row,col,cells[col]);
                }
                WorkbookXml.SaveSheet(zip,doc,part);
                var nodes=draft.Configuration.Nodes;
                if(!nodes.SequenceEqual(original.Configuration.Nodes))
                {
                    var extra=nodes.Where(n=>n.Row==0).Select(NodeRow.Cells).ToArray();
                    if(extra.Length>0) WorkbookXml.Append(zip,"状態構成",extra);
                    (doc,part)=WorkbookXml.OpenSheet(zip,"状態構成");
                    map=doc.Root!.Element(x+"sheetData")!.Elements(x+"row").ToDictionary(r=>(int)r.Attribute("r")!);
                    var kept=nodes.Where(n=>n.Row>0).ToDictionary(n=>n.Row);
                    foreach(var old in original.Configuration.Nodes)
                    {
                        if(kept.TryGetValue(old.Row,out var node) && old==node) continue;
                        var cells=node==null?new object?[5]:NodeRow.Cells(node);
                        for(int col=0;col<5;col++) Set(old.Row,col,cells[col]);
                    }
                    WorkbookXml.SaveSheet(zip,doc,part);
                }
                if(HasActions)
                {
                    var extra=Actions.Where(r=>r.Row==0).Select(r=>r.Cells()).ToArray();
                    if(extra.Length>0) WorkbookXml.Append(zip,"アクション",extra);
                    var kept=Actions.Where(r=>r.Row>0).ToDictionary(r=>r.Row,r=>r.Cells());
                    var changed=originalActions.Keys.Where(n=>!kept.ContainsKey(n)||!kept[n].SequenceEqual(originalActions[n])).ToArray();
                    if(changed.Length>0)
                    {
                        (doc,part)=WorkbookXml.OpenSheet(zip,"アクション");
                        map=doc.Root!.Element(x+"sheetData")!.Elements(x+"row").ToDictionary(r=>(int)r.Attribute("r")!);
                        foreach(int n in changed)
                            for(int col=0;col<6;col++) Set(n,col,kept.GetValueOrDefault(n)?[col]);
                        WorkbookXml.SaveSheet(zip,doc,part);
                    }
                }
            }
            var review=new WorkbookReview(temp,reserved);
            if(review.Issues.Count>0) throw new FormatException(string.Join("\n",review.Issues.Take(5)));
            File.Move(temp,destination);
        }
        finally {File.Delete(temp);}
    }
}
