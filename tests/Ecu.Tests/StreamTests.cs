using Ecu.StateMachine;
using Ecu.Uart;
using System.Text;

public class StreamTests
{
    static byte[] Hex(string s)=>Convert.FromHexString(s);
    static readonly string Book=Path.Combine(AppContext.BaseDirectory,"Products","StreamDemo","Stream.xlsx");
    static Profile ProfileFor(UartWire wire,int? length=null)=>new(
        new Settings("test",9600,[new("hex:20 {value}","Scale","hex:A0 {value}")],
            RxHeaderHex:"AA55",RxTerminatorHex:"03",TxHeaderHex:"55AA",TxTerminatorHex:"03",
            RxBodyBytes:length),wire:wire);

    [Theory]
    [InlineData(CheckField.Crc16Modbus,"374B")]
    [InlineData(CheckField.Xor8,"31")]
    [InlineData(CheckField.Sum8,"DD")]
    [InlineData(CheckField.None,"")]
    public void ReferenceValues(CheckField check,string expected)=>
        Assert.Equal(Hex(expected),new UartWire(Check:check).Digest("123456789"u8));

    [Theory]
    [InlineData(SizeField.U8,"02")]
    [InlineData(SizeField.U16BE,"0002")]
    [InlineData(SizeField.U16LE,"0200")]
    [InlineData(SizeField.None,"")]
    public void SplitAndCombinedFrames(SizeField size,string length)
    {
        var profile=ProfileFor(new(size,CheckField.Xor8),size==SizeField.None ? 2 : null);
        var sample=Hex("AA55"+length+"20032303");
        Assert.Equal(sample,profile.Example(0,3));
        var rx=new Receiver(profile,(_,n)=>new(new("A",0),new("A",n!.Value),Output.Reply,7));
        foreach(byte part in sample[..^1]) Assert.Empty(rx.Feed([part],1));
        var frames=rx.Feed([sample[^1],..sample],2);
        Assert.Equal(2,frames.Count);
        Assert.All(frames,f=>Assert.Equal(Hex("55AA"+length+"A003A303"),f.Response));
        Assert.False(rx.Pending);
    }

    [Fact]
    public void CorruptChecksumDoesNotDispatch()
    {
        var p=ProfileFor(new(SizeField.U8,CheckField.Crc16Modbus));
        int calls=0;
        var rx=new Receiver(p,(_,n)=>{calls++; return new(new("A",0),new("A",n!.Value),Output.Reply,7);});
        var results=rx.Feed(Hex("AA5502202A000003AA5502202A99AF03"),0);
        Assert.Equal(2,results.Count);
        Assert.Null(results[0].Response);
        Assert.Contains("不一致",results[0].Detail);
        Assert.NotNull(results[1].Response);
        Assert.Equal(1,calls);
    }

    [Fact]
    public void IncompatibleSettingsFailOnLoad()
    {
        Assert.Throws<FormatException>(()=>ProfileFor(new(SizeField.U8),2));
        Assert.Throws<FormatException>(()=>ProfileFor(new(Check:CheckField.Sum8)));
        Assert.Throws<FormatException>(()=>ProfileFor(new(ReplyDelayMs:-1)));
    }

    [Fact]
    public void NotificationsFollowCommittedStateAndStopAfterExpiry()
    {
        var machine=new Machine(ExcelProduct.Load(Book,out var p));
        var notices=new List<UartNotice>();
        p!.Published+=notices.Add;
        p.Apply(machine,"UART1","Start",null,0);
        p.Advance(machine,1999);
        Assert.Empty(notices);
        p.Advance(machine,2000);
        Assert.Equal("READY Active\r\n",Encoding.ASCII.GetString(Assert.Single(notices).Data));
        p.Apply(machine,"UART1","Scale",101,2010);
        Assert.Single(notices);
        p.Apply(machine,"UART1","Scale",42,2020);
        Assert.Equal("CHANGED 89\r\n",Encoding.ASCII.GetString(notices.Last().Data));
        p.Advance(machine,2250);
        Assert.Equal("TICK 1 OUT=89\r\n",Encoding.ASCII.GetString(notices[^2].Data));
        Assert.Equal(Hex("55AA02E00189B003"),notices[^1].Data);
        p.Advance(machine,10000);
        Assert.Equal("TIMEOUT Lost\r\n",Encoding.ASCII.GetString(notices.Last().Data));
        notices.Clear();
        p.Advance(machine,30000);
        Assert.Empty(notices);
    }
}
