using Ecu.Simulator;
using Ecu.StateMachine;
using Ecu.Uart;
using System.Text;
using System.IO.Compression;

public sealed class ChainTests:IDisposable
{
    static string Book=>Path.Combine(AppContext.BaseDirectory,"Products","ChainDemo","Chain.xlsx");
    readonly string dir=Directory.CreateTempSubdirectory().FullName;
    readonly LevelModel ecu=new();
    public void Dispose()=>Directory.Delete(dir,true);
    public ChainTests()=>ecu.Load(Book);
    string Power(byte value)=>Convert.ToHexString(ecu.Can("CAN1",0x380,[0xa0,value])!.Value.Data);
    string Line(string line)
    {
        var rx=new Receiver(ecu.Product!.Profiles["UART1"],(e,n)=>ecu.VirtualUart("UART1",e,n));
        return Encoding.UTF8.GetString(Assert.Single(rx.Feed(Encoding.ASCII.GetBytes(line+"\r\n"),0)).Response!).TrimEnd();
    }
    void CompleteBoot()=>ecu.TickAt(Environment.TickCount64+1500);
    void Edit(Action<TransitionBook> edit,bool load=true)
    {
        var book=new TransitionBook(Book);
        edit(book);
        string target=Path.Combine(dir,Guid.NewGuid()+".xlsx");
        book.Save(target,[]);
        if(load) ecu.Load(target);
    }
    [Fact] public void HierarchyAndConditions()
    {
        var p=ecu.Product!;
        Assert.Equal(new[]{7},p.ActionRows);
        Assert.Equal("B001",Power(1));
        Assert.Equal(new[]{8,10,11},p.ActionRows);
        Assert.Equal("Wake",Assert.Single(p.Deliveries).Event);
        Assert.Equal("1,0,1,0",Line("INFO?"));
        Assert.Equal("ERR",Line("TEST"));
        Assert.Contains("C18",p.LastIssue);
        CompleteBoot();
        Assert.Equal(new[]{12,13,14},p.ActionRows);
        Assert.Equal("Online",ecu.Machines[2].State);
        Assert.Equal("OK 1",Line("TEST"));
        Assert.Equal("Offline",Line("MUTE"));
        Assert.Equal("ERR",Line("TEST"));
        Assert.Equal("Online",Line("RESUME"));
        Assert.Equal("OK 2",Line("TEST"));
        Assert.Equal("B000",Power(0));
        Assert.Equal(new[]{9,7,15,16,17},p.ActionRows);
        Assert.Equal(new[]{"Shutdown","Disconnect"},p.Deliveries.Select(d=>d.Event));
        Assert.Equal("0,0,1,2",Line("INFO?"));
        Assert.Equal(new[]{"Off","Sleep","Offline"},ecu.Machines.Select(m=>m.State));
        ecu.Reset();
        Assert.Equal("0,0,0,0",Line("INFO?"));
    }
    [Fact] public void SelfAndAbortBoot()
    {
        Power(1);
        Power(1);
        Assert.Empty(ecu.Product!.ActionRows);
        Power(0);
        CompleteBoot();
        Assert.Empty(ecu.Timers);
        Assert.Equal("0,0,1,0",Line("INFO?"));
        Assert.Equal("ERR",Line("RESUME"));
    }
    [Fact] public void FailureInSecondMachineRollsBackEverything()
    {
        Edit(b=>b.Actions.Add(new(){State="Starting",Event="@Entry",Operation="Require",Condition="State.Ready"}));
        var sent=0;
        ecu.Product!.Committed+=(_,_)=>sent++;
        Assert.Equal("E0",Power(1));
        Assert.Equal(0,sent);
        Assert.Empty(ecu.Timers);
        Assert.Empty(ecu.Diagram.Moves);
        Assert.Empty(ecu.Product.Deliveries);
        Assert.Equal(new[]{"Off","Sleep","Offline"},ecu.Machines.Select(m=>m.State));
        Assert.Equal("0,0,0,0",Line("INFO?"));
    }
    [Fact] public void LimitCycles()
    {
        Edit(b=>{
            b.Rows.Add(new(){From="Starting",To="Starting",Event="Again"});
            b.Actions.Add(new(){State="Starting",Event="@Entry",Operation="Emit",Target="System",Expression="Again"});
            b.Actions.Add(new(){State="Starting",Event="Again",Operation="Emit",Target="System",Expression="Again"});
        });
        Assert.Equal("E0",Power(1));
        Assert.Contains("32",ecu.Issue);
        Assert.Empty(ecu.Diagram.Moves);
        Assert.Equal("0,0,0,0",Line("INFO?"));
    }
    [Fact] public void TargetAndFifo()
    {
        Edit(b=>{
            b.Rows.Add(new(){From="Offline",To="Online",Event="Wake"});
            b.Actions.Add(new(){State="IG",Event="@Entry",Operation="Emit",Target="Link",Expression="Connect"});
            b.Actions.Add(new(){State="Starting",Event="@Entry",Operation="Emit",Target="Link",Expression="Disconnect"});
        });
        Assert.Equal("B001",Power(1));
        Assert.Equal(new[]{"Wake","Connect","Disconnect"},ecu.Product!.Deliveries.Select(d=>d.Event));
        Assert.Equal("Offline",ecu.Machines[2].State);
    }
    [Fact] public void UnavailableTarget()
    {
        Edit(b=>b.Actions.Single(a=>a.Row==8).Expression="Shutdown");
        Assert.Equal("E0",Power(1));
        Assert.Contains("Shutdown",ecu.Issue);
        Assert.Equal("Off",ecu.View.State.State);
    }
    [Fact] public void RejectInvalidReferences()
    {
        Assert.Throws<FormatException>(()=>Edit(b=>b.Actions.Single(a=>a.Row==18).Condition="State.Unknown"));
        Assert.Throws<FormatException>(()=>Edit(b=>b.Actions.Single(a=>a.Row==8).Target="Bad"));
        Assert.Throws<FormatException>(()=>Edit(b=>b.Actions.Single(a=>a.Row==7).State="Missing"));
        Assert.Empty(Directory.GetFiles(dir));
    }
    [Fact] public void VoltageRollbackAndEntry()
    {
        var copy=Path.Combine(dir,"voltage.xlsx");
        var power=Path.Combine(AppContext.BaseDirectory,"Products","TimerDemo","Timed.xlsx");
        File.Copy(power,copy);
        using(var zip=ZipFile.Open(copy,ZipArchiveMode.Update))
            WorkbookXml.Append(zip,"アクション",[
                ["Idle","@Entry",null,"Set","Result","5"],
                ["Off","@Entry","State.Idle","Require",null,null]
            ]);
        ecu.Load(copy);
        Assert.Equal("5",ecu.Product!.Variables.Single(v=>v.Name=="Result").Value);
        Assert.Throws<FormatException>(()=>ecu.Voltage("BATT",0));
        Assert.Equal("Idle",ecu.View.State.State);
        Assert.True(ecu.Ports.Single(p=>p.Port.Name=="BATT").IsOn);
    }
}
