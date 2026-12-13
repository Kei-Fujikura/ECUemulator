using Ecu.Simulator;
using Ecu.StateMachine;
using Ecu.Uart;
using System.Text;
using UartHost481;

public class MultiTests
{
    static string Book=>Path.Combine(AppContext.BaseDirectory,"Products","MultiDemo","Multi.xlsx");
    static readonly StateNode[] Nodes=[
        new("A","Root",null,"Mode"), new("A","Mode","Root","Waiting"),new("A","Waiting","Mode"),
        new("A","Working","Mode"),new("A","Stop"),new("B","Dark",InitialValue:3),new("B","Lit")];
    static Definition Nested()=>new(new("Root",7),[
        new("Root","Go",0,100,"Stop",Update.Keep,Output.Reject,7),
        new("Waiting","Go",10,20,"Working",Update.Input,Output.Reply,8),
        new("Mode","Ping",null,null,"Mode",Update.Keep,Output.Reply,9),
        new("Stop","Reset",null,null,"Root",Update.Keep,Output.Reply,10),
        new("Dark","Go",0,100,"Lit",Update.Input,Output.Silent,11),
        new("Lit","Clear",null,null,"Dark",Update.Keep,Output.Reply,12)],null,null,Nodes);

    [Fact] public void PriorityAndBroadcast()
    {
        var m=new Machine(Nested());
        Assert.Equal("Waiting",m.Current.State);
        Assert.Equal(new[]{"Root","Mode","Waiting"},m.Status[0].Path);
        var result=m.Apply("Go",15);
        Assert.Equal(8,result.Row);
        Assert.Equal(11,Assert.Single(result.Others).Row);
        Assert.Equal("Lit",m.Status[1].State);
        Assert.Equal(15,m.Status[1].Value);
        Assert.Equal("Working",m.Apply("Ping").After.State);
        Assert.Equal("Dark",m.Apply("Clear").After.State);
        Assert.Equal(new Snapshot("Working",15),m.Current);
        Assert.Equal(Output.Reject,m.Apply("Go",21).Output);
        Assert.Equal("Stop",m.Current.State);
        Assert.Equal("Waiting",m.Apply("Reset").After.State);
    }
    [Fact] public void ExpandedGraph()
    {
        var graph=new StateDiagram(Nested());
        Assert.Contains(graph.Rules,r=>r.From=="Waiting" && r.Condition=="10～20" && r.To=="Working");
        Assert.Contains(graph.Rules,r=>r.From=="Waiting" && r.Condition=="21～100" && r.To=="Stop");
        Assert.Contains(graph.Rules,r=>r.From=="Waiting" && r.Condition=="0～9" && r.To=="Stop");
        Assert.DoesNotContain("Mode",graph.States);
        Assert.Empty(graph.Unreachable);
        var trial=new DiagramTrial(Nested());
        trial.Send("Go","18");
        Assert.Equal("Lit",trial.Machines[1].State);
        Assert.Contains(trial.Choices,r=>r.Event=="Clear");
    }
    [Fact] public void CanUartAndParentAction()
    {
        var m=new LevelModel();
        m.Load(Book);
        string Send(string text)
        {
            var rx=new Receiver(m.Product!.Profiles["UART1"],(e,n)=>m.VirtualUart("UART1",e,n));
            return Encoding.UTF8.GetString(Assert.Single(rx.Feed(Encoding.ASCII.GetBytes(text+"\r\n"),0)).Response!).TrimEnd();
        }
        string Power(byte n)
        {
            var item=ExcelRequest.LoadCan(Book,"Power",n,out int id);
            return Convert.ToHexString(m.Can(item.Channel,(uint)id,item.Data)!.Value.Data);
        }
        Assert.Equal("Off",Send("DRIVE?"));
        Assert.Equal("Offline",Send("LINK?"));
        Assert.Equal("B001",Power(1));
        Assert.Equal(2,m.Diagram.Moves.Length);
        Assert.Equal("Idle",Send("CHECK"));
        Assert.Equal("Running",Send("START"));
        Assert.Equal("ERR",Send("CHECK"));
        Assert.Equal("Muted",Send("MUTE"));
        Assert.Equal("Running",Send("DRIVE?"));
        Assert.Equal("Muted",Send("LINK?"));
        Assert.Equal("B001",Power(1));
        Assert.Equal("Running",m.Machines[0].State);
        m.TickAt(Environment.TickCount64+1000);
        Assert.NotEqual("0",m.Product!.Variables.Single().Value);
        Assert.Equal("B000",Power(0));
        Assert.Equal(new[]{"Off","Offline"},m.Machines.Select(x=>x.State));
        Assert.Empty(m.Timers);
        m.Reset();
        Assert.Equal("0",m.Product!.Variables.Single().Value);
    }
    [Fact] public void ParentClockKeepsDeadline()
    {
        var machine=new Machine(ExcelProduct.Load(Book,out var product));
        machine.Apply("Power",1);
        product!.SyncState(machine,0);
        product.Apply(machine,"UART1","Begin",null,200);
        product.Apply(machine,"UART1","Mute",null,300);
        Assert.Equal(200,Assert.Single(product.Timers(300)).RemainingMs);
        product.Advance(machine,500);
        Assert.Equal("1",product.Variables.Single().Value);
    }
    [Fact] public void ParallelVoltageAndRollback()
    {
        Definition Make(bool loop)=>new(new("Root",0),Nested().Rules,[new("ACC",0,16,0,10,4)],
            loop?[new("Root","ACC","","Stop",7),new("Dark","ACC","","Lit",8),new("Lit","ACC","","Dark",9)]:
            [new("Root","ACC","","Stop",7),new("Dark","ACC","","Lit",8)],Nodes);
        var machine=new Machine(Make(false));
        Assert.Equal(2,machine.SetVoltage("ACC",12).Hops.Count);
        Assert.Equal("Lit",machine.Status[1].State);
        machine=new Machine(Make(true));
        Assert.Throws<FormatException>(()=>machine.SetVoltage("ACC",12));
        Assert.Equal("Waiting",machine.Current.State);
        Assert.False(machine.Inputs[0].IsOn);
    }
    [Theory]
    [InlineData("cycle")]
    [InlineData("initial")]
    [InlineData("cross")]
    [InlineData("duplicate")]
    [InlineData("child")]
    [InlineData("parent")]
    public void BadConfig(string issue)
    {
        var nodes=Nodes.ToArray();
        var rules=Nested().Rules.ToArray();
        switch(issue)
        {
            case "cycle":nodes[0]=nodes[0] with {Parent="Mode"};break;
            case "initial":nodes[5]=nodes[5] with {InitialValue=null};break;
            case "cross":rules[0]=rules[0] with {To="Lit"};break;
            case "duplicate":nodes[4]=nodes[4] with {Name="Waiting"};break;
            case "child":nodes[0]=nodes[0] with {InitialChild="Waiting"};break;
            case "parent":nodes[0]=nodes[0] with {Parent="Missing"};break;
        }
        Assert.Throws<FormatException>(()=>new Definition(new("Root",0),rules,null,null,nodes));
    }
    [Fact] public void SaveAndReopen()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".xlsx");
        try
        {
            var editor=new TransitionBook(Book);
            editor.Rows.First(r=>r.Row==24).Output=Output.Silent;
            editor.Nodes.Single(n=>n.Name=="Powered").Child="Running";
            editor.Nodes.Add(new(){Name="Logging",Machine="Monitor",Value="12"});
            editor.Nodes.Add(new(){Name="Paused",Machine="Monitor"});
            editor.Rows.Add(new(){From="Logging",To="Paused",Event="Pause"});
            editor.Save(path,[]);
            var d=ExcelTable.Load(path);
            Assert.Equal(3,d.Configuration.Starts.Count);
            var machine=new Machine(d);
            Assert.Equal("Running",machine.Apply("Power",1).After.State);
            Assert.Equal(new Snapshot("Paused",12),machine.Apply("Pause").After);
            Assert.Equal(Output.Silent,d.Find("Running","Inspect")!.Output);
            Assert.Equal(Output.Reply,d.Find("Idle","Inspect")!.Output);
        }
        finally {File.Delete(path);}
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedActionsAreStagedInMachineOrder(bool fail)
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".xlsx");
        try
        {
            File.Copy(Book,path);
            using(var zip=System.IO.Compression.ZipFile.Open(path,System.IO.Compression.ZipArchiveMode.Update))
                WorkbookXml.Append(zip,"アクション",[
                    ["Offline","Power",null,"Add","Count",fail?"255":"3"],
                    ["Off","Power",null,"Set","Count","10"]]);
            var model=new LevelModel();
            model.Load(path);
            var frame=model.Can("CAN1",0x370,[0xa0,1])!.Value;
            Assert.Equal(fail?"E0":"B001",Convert.ToHexString(frame.Data));
            Assert.Equal(fail?"0":"13",model.Product!.Variables.Single().Value);
            Assert.Equal(fail?"Off":"Idle",model.Machines[0].State);
            Assert.Equal(fail?"Offline":"Online",model.Machines[1].State);
            Assert.Equal(fail?0:2,model.Diagram.Moves.Length);
        }
        finally {File.Delete(path);}
    }
}
