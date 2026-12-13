using Ecu.StateMachine;
using Ecu.Uart;
using System.Text;

public class TimedTests
{
    readonly Machine machine;
    readonly ExcelProduct product;
    long now;
    public TimedTests()
    {
        machine=new Machine(ExcelProduct.Load(Path.Combine(AppContext.BaseDirectory,"Products","TimerDemo","Timed.xlsx"),out var p));
        product=p!;
        product.SyncState(machine,0);
    }
    void At(long time)
    {
        now=time;
        product.Advance(machine,now);
    }
    string Value(string name)=>product.Variables.Single(v=>v.Name==name).Value;
    string? Send(string cmd)
    {
        var rx=new Receiver(product.Profiles["UART1"],(e,v)=>product.Apply(machine,"UART1",e,v,now));
        var data=rx.Feed(Encoding.ASCII.GetBytes(cmd+"\r\n"),now).Single().Response;
        return data==null ? null : Encoding.ASCII.GetString(data).TrimEnd();
    }
    void Start()
    {
        Assert.Equal("Booting",Send("START"));
        At(1999);
        Assert.Equal("ERR",Send("SCALE=10"));
        At(2000);
        Assert.Equal("Active",Send("STATE?"));
    }
    [Fact]
    public void ExpiryAndRestart()
    {
        Start();
        Assert.Equal("OUT=89",Send("SCALE=42"));
        At(3999);
        Assert.Equal("PONG",Send("PING"));
        At(5998);
        Assert.Equal("Active",Send("STATE?"));
        At(5999);
        Assert.Equal("Lost",Send("STATE?"));
        Assert.Equal("OUT=0",Send("OUT?"));
        Assert.Empty(product.Timers(now));
    }
    [Fact]
    public void CounterWrapAndMissedPeriods()
    {
        Start();
        for(int i=1;i<=16;i++)
        {
            At(2000+i*250);
            Send("PING");
            Assert.Equal((i%16).ToString(),Send("COUNT?"));
        }
        At(6900);
        Assert.Equal("1",Send("COUNT?"));
        Assert.Equal(100,product.Timers(now).Single(x=>x.Name=="Tick").RemainingMs);
    }
    [Fact]
    public void PowerAndResetCancelTimers()
    {
        Send("START");
        machine.SetVoltage("BATT",0);
        product.SyncState(machine,500);
        At(2100);
        Assert.Null(Send("STATE?"));
        Assert.Empty(product.Timers(now));
        machine.SetVoltage("BATT",12);
        Assert.Equal("Idle",Send("STATE?"));
        Send("START");
        product.Reset();
        Assert.Empty(product.Timers(now));
    }
    [Fact]
    public void RequireAndAddAreTransactional()
    {
        Start();
        Assert.Equal("OUT=89",Send("SCALE=42"));
        Assert.Equal("ERR",Send("SCALE=101"));
        Assert.Equal("42",Value("Raw"));
        machine.SetVoltage("BATT",10.5m);
        Assert.Equal("ERR",Send("SCALE=12"));
        Assert.Equal("89",Value("Result"));
        machine.SetVoltage("BATT",11);
        for(int i=0;i<255;i++) Assert.Equal("OUT=105",Send("SCALE=50"));
        Assert.Equal("255",Value("HighCount"));
        Assert.Equal("ERR",Send("SCALE=51"));
        Assert.Equal("105",Value("Result"));
        Assert.Equal("50",Value("Raw"));
    }
    [Theory]
    [InlineData("1+2*3",7)]
    [InlineData("!(0 || 1)",0)]
    [InlineData("0 && 1/0",0)]
    [InlineData("(10 - 4) % 5",1)]
    [InlineData("12.5 >= 11 && 3 != 4",1)]
    public void Evaluate(string input,int expected) =>
        Assert.Equal(expected,Formula.Compile(input,new HashSet<string>())(new Dictionary<string,decimal>()));

    [Theory]
    [InlineData("unknown + 1")]
    [InlineData("(4*2")]
    [InlineData("0 garbage")]
    [InlineData("=1+1")]
    public void InvalidFormula(string input) =>
        Assert.Throws<FormatException>(()=>Formula.Compile(input,new HashSet<string>()));
}
