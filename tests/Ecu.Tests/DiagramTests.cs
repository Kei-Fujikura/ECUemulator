using Ecu.Simulator;
using Ecu.StateMachine;

public class DiagramTests
{
    static string Can=>Path.Combine(AppContext.BaseDirectory,"Products","CanDemo","Can.xlsx");
    static string Power=>Path.Combine(AppContext.BaseDirectory,"Power.xlsx");
    [Fact] public void LocalDrawingKeepsFullTableAndOnlyAdjacentStates()
    {
        var graph=new StateDiagram(new Definition(new("S0",0),
            Enumerable.Range(0,31).Select(n=>new Rule($"S{n}","Next",null,null,$"S{(n+1)%31}",Update.Keep,Output.Reply,n+7))));
        var near=graph.Nearby(["S12"]);
        Assert.Equal(new[]{"S11","S12","S13"},near.States);
        Assert.Equal(2,near.Links.Count);
        Assert.All(near.Links,l=>Assert.True(l.Start==1||l.End==1));
        Assert.Equal(31,graph.Rules.Length);
        Assert.Equal(31,graph.Links.Count);
    }
    [Fact] public void GroupAndSeparateEdges()
    {
        var definition=new Definition(new("A",0),[
            new("A","Start",null,null,"B",Update.Keep,Output.Reply,7),
            new("A","Wake",null,null,"B",Update.Keep,Output.Reply,8),
            new("B","Stop",null,null,"A",Update.Keep,Output.Reply,9),
            new("B","Tick",null,null,"B",Update.Keep,Output.Reply,10),
            new("C","Wake",null,null,"A",Update.Keep,Output.Reply,11)]);
        var graph=new StateDiagram(definition);
        Assert.Equal(3,graph.Links.Count);
        Assert.Equal(2,graph.Links.Single(l=>l.Forward).Rules.Length);
        Assert.Equal(1,graph.Loops["B"]);
        Assert.Equal("C",Assert.Single(graph.Unreachable));
        Assert.Equal(2,graph.Links.Where(l=>!l.Forward).Select(l=>l.Lane).Distinct().Count());
    }
    [Fact] public void PreserveRouteDespiteSelfTransitions()
    {
        var model=new LevelModel();
        model.Load(Can);
        model.Can("CAN1",0x351,[0xc0]);
        model.Can("CAN1",0x350,[0xa1,42]);
        var snapshot=model.Diagram;
        var change=Assert.Single(snapshot.Moves);
        Assert.Equal("Ready → Locked",change.Route);
        Assert.Equal("状態遷移!9",change.Reference);
        Assert.Contains("Reject",snapshot.Last);
        model.Reset();
        Assert.Empty(model.Diagram.Moves);
        Assert.Single(snapshot.Moves);
    }
    [Fact] public void LimitAndReset()
    {
        var model=new LevelModel();
        model.Load(Can);
        for(int i=0;i<35;i++) model.Can("CAN1",0x351,[(byte)(0xc0+i%2)]);
        Assert.Equal(32,model.Diagram.Moves.Length);
        Assert.Equal("Locked",model.Diagram.Moves[0].To);
        model.Load(null);
        Assert.Empty(model.Diagram.Moves);
    }
    [Fact] public void VoltageEdgesAreReachable()
    {
        var model=new LevelModel();
        model.Load(Power);
        model.Voltage("BATT",12);
        model.Voltage("ACC",12);
        var s=model.Diagram;
        Assert.Equal(2,s.Moves.Length);
        var graph=new StateDiagram(s.Definition);
        Assert.Empty(graph.Unreachable);
        Assert.All(s.Moves,m=>Assert.Contains(graph.Rules,r=>r.Voltage && r.Same(m)));
    }
    [Fact] public void TrialIsIndependent()
    {
        var model=new LevelModel();
        model.Load(Can);
        var trial=new DiagramTrial(model.Diagram.Definition);
        Assert.Equal(42,trial.Send("SetLevel","42").After.Value);
        Assert.Equal("Locked",trial.Send("Lock","").After.State);
        Assert.Equal(Output.Reject,trial.Send("SetLevel","33").Output);
        Assert.Equal(42,trial.Current.Value);
        Assert.Null(trial.Send("SetLevel","101").Row);
        Assert.Throws<FormatException>(()=>trial.Send("SetLevel","abc"));
        Assert.Equal(new Snapshot("Ready",20),model.View.State);
        Assert.Empty(model.Diagram.Moves);
    }
    [Fact] public void NewRowsHaveDistinctPreviewKeys()
    {
        var edit=new TransitionBook(Can);
        edit.Rows.Add(new(){From="Locked",To="Ready",Event="Clear"});
        edit.Rows.Add(new(){From="Ready",To="Ready",Event="KeepAlive"});
        var graph=new StateDiagram(edit.Preview());
        Assert.Equal("新規 1",graph.Rules.Single(r=>r.Event=="Clear").Reference);
        Assert.Equal("新規 2",graph.Rules.Single(r=>r.Event=="KeepAlive").Reference);
        Assert.Equal(8,ExcelTable.Load(Can).Rules.Count);
    }
}
