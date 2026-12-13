using Ecu.StateMachine;
using Ecu.Uart;
using System.Text;
using System.Xml.Linq;
using System.IO.Compression;
using static System.Buffers.Binary.BinaryPrimitives;

public sealed class PacketTests
{
    static readonly string Book=Path.Combine(AppContext.BaseDirectory,"Products","PacketDemo","Packet.xlsx");
    readonly Machine machine;
    readonly ExcelProduct product;
    readonly Receiver binary;
    readonly UartWire wire;
    public PacketTests()
    {
        machine=new Machine(ExcelProduct.Load(Book,out var p));
        product=p!;
        wire=product.Profiles["UART2"].Wire;
        binary=new Receiver(product.Profiles["UART2"],(e,n)=>product.Apply(machine,"UART2",e,n),
            (e,f)=>product.Apply(machine,"UART2",e,null,fields:f));
    }
    static byte[] Sample()=>Convert.FromHexString("00286BEEFF83000054410C8AC01DFEFF0807E8A9A6E9A8934104000003FF55");
    static byte[] Expected(byte opcode,byte[] data) =>
        new UartWire(SizeField.U16BE,CheckField.Xor8).Frame([0x55,0xaa],[opcode,..data],[3]);
    byte[]? Send(byte opcode,byte[] data)
    {
        byte[] tx=wire.Frame([0xaa,0x55],[opcode,..data],[3]);
        Assert.Empty(binary.Feed(tx.AsSpan(0,4),0));
        return Assert.Single(binary.Feed(tx.AsSpan(4),1)).Response;
    }
    string Text(string line)
    {
        var rx=new Receiver(product.Profiles["UART1"],(e,n)=>product.Apply(machine,"UART1",e,n));
        return Encoding.UTF8.GetString(rx.Feed(Encoding.UTF8.GetBytes(line+"\r\n"),0).Single().Response!);
    }
    [Fact]
    public void RoundTrip()
    {
        var initial=Send(0x10,[]);
        Assert.Equal(Convert.FromHexString("55AA00229040E20100FF9C0000484103B62EFBFFFF010AE8A9A6E4BD9CE6A99F4103000003FF7E03"),initial);
        Assert.Equal(Expected(0xA0,Sample()),Send(0x20,Sample()));
        Assert.Equal(Expected(0x90,Sample()),Send(0x10,[]));
        Assert.Equal("試験A,4000000000,13.25,0003FF55\r\n",Text("INFO?"));
        product.Reset();
        Assert.Equal(initial,Send(0x10,[]));
    }
    [Fact]
    public void LockedRejectsAllFields()
    {
        var before=Send(0x10,[]);
        Assert.Equal("Locked\r\n",Text("LOCK"));
        Assert.Equal(Expected(0xff,[2]),Send(0x20,Sample()));
        Assert.Equal(before,Send(0x10,[]));
    }
    [Theory]
    [InlineData("label")]
    [InlineData("length")]
    [InlineData("tail")]
    [InlineData("truncated")]
    [InlineData("long")]
    [InlineData("temp")]
    [InlineData("nan")]
    [InlineData("infinity")]
    public void InvalidFieldRollsBack(string fault)
    {
        var before=Send(0x10,[]);
        byte[] data=Sample();
        switch(fault)
        {
            case "label": data[18]=0xff; break;
            case "length": data[^6]=5; break;
            case "tail": data=[..data,1]; break;
            case "truncated": data=data[..^7]; break;
            case "long": data[17]=33; break;
            case "temp": WriteInt16BigEndian(data.AsSpan(4),1251); break;
            case "nan": WriteSingleLittleEndian(data.AsSpan(6),float.NaN); break;
            case "infinity": WriteSingleLittleEndian(data.AsSpan(6),float.PositiveInfinity); break;
        }
        Assert.Equal(Expected(0xff,[2]),Send(0x20,data));
        Assert.NotNull(product.LastIssue);
        Assert.Equal(before,Send(0x10,[]));
    }
    [Fact]
    public void BoundsAndEmptyFields()
    {
        byte[] data=[..Sample()[..17],0,0,0];
        WriteUInt32LittleEndian(data,uint.MaxValue);
        WriteInt16BigEndian(data.AsSpan(4),-400);
        WriteUInt16BigEndian(data.AsSpan(10),60000);
        WriteInt32LittleEndian(data.AsSpan(12),int.MinValue);
        data[16]=9;
        Assert.Equal(Expected(0xa0,data),Send(0x20,data));
        Assert.Equal(",4294967295,13.25,\r\n",Text("INFO?"));
        Assert.Equal("1",product.Variables.Single(v=>v.Name=="Enabled").Value);
        Assert.Equal("1",product.Variables.Single(v=>v.Name=="Fault").Value);
        byte[] max=[..data[..17],32,..new byte[32],64,0,..new byte[64]];
        Assert.Equal(Expected(0xa0,max),Send(0x20,max));
    }

    [Theory]
    [InlineData("G13","0")]
    [InlineData("F8","2")]
    [InlineData("E14","256")]
    [InlineData("D7","U8")]
    [InlineData("B9","Unknown")]
    public void RejectBadLayoutBeforeUse(string key,string value)
    {
        var path=Path.GetTempFileName();
        try
        {
            File.Copy(Book,path,true);
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            using(var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open())
            {
                var doc=XDocument.Load(stream);
                var x=doc.Root!.Name.Namespace;
                var cell=doc.Descendants(x+"c").Single(c=>(string?)c.Attribute("r")==key);
                cell.SetAttributeValue("t","inlineStr");
                cell.ReplaceNodes(new XElement(x+"is",new XElement(x+"t",value)));
                stream.Position=0;
                stream.SetLength(0);
                doc.Save(stream);
            }
            Assert.Contains("データ構造",Assert.Throws<FormatException>(()=>ExcelProduct.Load(path,out _)).Message);
        }
        finally {File.Delete(path);}
    }
}
