using Ecu.StateMachine;
using Ecu.Uart;
using System.Text;

public class UartTests
{
    static Profile Sample(string name) => Profile.Load(Path.Combine(AppContext.BaseDirectory,"Uart",name+".json"));
    static Machine Model(string name="Level") => new(ExcelTable.Load(Path.Combine(AppContext.BaseDirectory,name+".xlsx")));
    static byte[] Hex(string value) => Convert.FromHexString(value);

    [Fact]
    public void FragmentedTextAndBackToBackRequests()
    {
        var model = Model();
        var rx = new Receiver(Sample("Text"),model.Apply);
        Assert.Null(Assert.Single(rx.Feed("SET 7\0\r\n"u8,0)).Response);
        Assert.Empty(rx.Feed("SET 7"u8,0));
        Assert.Empty(rx.Feed("5\r"u8,1));
        var replies = rx.Feed("\nGET\r\nSTATE?\r\n"u8,2);
        Assert.Equal(new[]{"OK 75\r\n","LEVEL=75\r\n","Ready\r\n"},replies.Select(x=>Encoding.ASCII.GetString(x.Response!)));
        Assert.False(rx.Pending);
    }

    [Fact]
    public void BinaryContainsTerminatorInsideData()
    {
        var model=Model();
        var rx = new Receiver(Sample("Binary"),model.Apply);
        Assert.Empty(rx.Feed(Hex("FFFFAAAA"),0));
        var answers = rx.Feed(Hex("55020303AA55010003"),1);
        Assert.Equal(Hex("55AA820303"),answers[0].Response);
        Assert.Equal(Hex("55AA810303"),answers[1].Response);
    }

    [Fact]
    public void BadTailAndResync()
    {
        var rx=new Receiver(Sample("Binary"),Model().Apply);
        var results=rx.Feed(Hex("AA55024B00AA55010003"),1);
        Assert.Null(results[0].Response);
        Assert.Equal(Hex("55AA811403"),results[1].Response);
    }

    [Fact]
    public void PerCommandResponseOverride()
    {
        var rx=new Receiver(Sample("Mixed"),Model().Apply);
        Assert.Equal(Hex("AA8114"),Assert.Single(rx.Feed(Hex("0247455403"),0)).Response);
        Assert.Equal("\x02現在値=20\x03",Encoding.UTF8.GetString(Assert.Single(rx.Feed(Hex("021103"),1)).Response!));
    }

    [Fact]
    public void PowerRulesControlSerial()
    {
        var model=Model("Power");
        var rx=new Receiver(Sample("Text"),model.Apply);
        Assert.Null(Assert.Single(rx.Feed("GET\r\n"u8,1)).Response);
        model.SetVoltage("BATT",12);
        Assert.Equal("ERR\r\n"u8.ToArray(),Assert.Single(rx.Feed("SET 32\r\n"u8,2)).Response);
        Assert.Equal(20,model.Current.Value);
        model.SetVoltage("ACC",12);
        Assert.Equal("OK 32\r\n"u8.ToArray(),Assert.Single(rx.Feed("SET 32\r\n"u8,3)).Response);
    }

    [Fact]
    public void InvalidInputOrTimeoutDoesNotWrite()
    {
        var model=Model();
        var rx=new Receiver(Sample("Text"),model.Apply);
        rx.Feed("SET 2"u8,0);
        Assert.True(rx.Expire(500));
        Assert.All(rx.Feed("5\r\nSET 101\r\nSET bad\r\n"u8,510),r=>Assert.Null(r.Response));
        Assert.Equal(20,model.Current.Value);
    }

    [Fact]
    public void DiscardOversizeUntilBoundary()
    {
        var p=new Profile(new("Small",9600,[new("text:GET","Read","text:Y")],RxTerminatorHex:"0D0A",MaxBodyBytes:3));
        var r=new Receiver(p,Model().Apply).Feed("OVERFLOWGET\r\nGET\r\n"u8,0);
        Assert.Equal(2,r.Count);
        Assert.Null(r[0].Response);
        Assert.Equal("Y"u8.ToArray(),r[1].Response);
    }

    [Fact]
    public void FixedNoDelimiter()
    {
        var p=new Profile(new("Fixed",9600,[new("hex:00","Read","hex:{value}")],RxBodyBytes:1));
        var rx=new Receiver(p,Model().Apply);
        Assert.Equal(2,rx.Feed([0,0],1).Count);
    }

    [Fact]
    public void RejectsAmbiguityBeforeDispatch()
    {
        var p=new Profile(new("Mixed",9600,[new("text:SET {value}","Write","text:OK"),
            new("hex:5345542031","Read","text:OK")],RxTerminatorHex:"0A"));
        var m=Model();
        var exchange=Assert.Single(new Receiver(p,m.Apply).Feed("SET 1\n"u8,1));
        Assert.Null(exchange.Response);
        Assert.Equal(20,m.Current.Value);
    }

    [Fact]
    public void MissingFrameBoundaryRejected()
    {
        Assert.Throws<FormatException>(() => new Profile(new("Invalid",9600,[new("text:GET","Read","text:OK")])));
    }
}

