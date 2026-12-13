using Ecu.Simulator;
using Ecu.Uart;
using System.Text;
using System.IO.Compression;
using System.Xml.Linq;

public class SharedTests
{
    static string Book=>Path.Combine(AppContext.BaseDirectory,"Products","SharedDemo","Shared.xlsx");
    readonly LevelModel model=new(){ClassicChannels=["CAN1"]};
    public SharedTests()=>model.Load(Book);
    string Can(string hex,uint id=0x361)=>Convert.ToHexString(model.Can("CAN1",id,Convert.FromHexString(hex))!.Value.Data);
    string Line(string command)
    {
        var rx=new Receiver(model.Product!.Profiles["UART1"],(e,n)=>model.VirtualUart("UART1",e,n));
        return Encoding.UTF8.GetString(Assert.Single(rx.Feed(Encoding.ASCII.GetBytes(command+"\r\n"),0)).Response!).TrimEnd();
    }
    [Fact] public void ReadNamedSignals()
    {
        var fields=new Dictionary<string,int>{{"Speed",1234},{"Mode",5},{"Temp",-125},{"Fault",1},{"Enabled",1}};
        var req=UartHost481.ExcelRequest.LoadCanFields(Book,"WriteDrive",fields,out var id);
        Assert.Equal(0x361,id);
        Assert.Equal("A1D204FF838B",Convert.ToHexString(req.Data));
        fields["Mode"]=8;
        Assert.Throws<FormatException>(()=>UartHost481.ExcelRequest.LoadCanFields(Book,"WriteDrive",fields,out _));
        fields.Remove("Mode");
        Assert.Throws<FormatException>(()=>UartHost481.ExcelRequest.LoadCanFields(Book,"WriteDrive",fields,out _));
    }
    [Fact] public void NotificationResetAndWrongLength()
    {
        Assert.Null(model.Can("CAN1",0x361,[0xA1,0,1]));
        Assert.Equal("D001",Can("C001",0x360));
        model.TickAt(Environment.TickCount64+1000);
        Assert.NotNull(model.LatestCan);
        model.Load(Book);
        Assert.Null(model.LatestCan);
        Assert.Empty(model.Timers);
    }
    [Fact] public void Bidirectional()
    {
        Assert.Equal("E1",Can("A1D204FF838B"));
        Assert.Equal("0,200,0,0,0",Line("STATUS?"));
        Assert.Equal("D001",Can("C001",0x360));
        Assert.Equal("B1D204FF838B",Can("A1D204FF838B"));
        Assert.Equal("1234,-125,1,5,1",Line("STATUS?"));
        Assert.Equal("OK 2",Line("MODE=2"));
        Assert.Equal("B0D204FF8385",Can("A0"));
        Assert.Equal("E1",Can("A100007FFF00"));
        Assert.Equal("1234,-125,1,2,1",Line("STATUS?"));
        Assert.Equal("D000",Can("C000",0x360));
        Assert.Equal("ERR",Line("MODE=7"));
        Assert.Equal("B0D204FF8385",Can("A0"));
    }
    [Fact] public void CounterAndStop()
    {
        var notices=new List<CanNotice>();
        model.CanPublished+=notices.Add;
        Can("C001",0x360);
        Can("A1D204FF838B");
        notices.Clear();
        long start=Environment.TickCount64+1000;
        for(int n=0;n<=16;n++) model.TickAt(start+n*100);
        Assert.Equal(17,notices.Count);
        for(int i=0;i<17;i++)
        {
            Assert.Equal(0x560u,notices[i].Id);
            Assert.Equal("D204FF838B",Convert.ToHexString(notices[i].Data[..5]));
            Assert.Equal((notices[0].Data[5]+i)%16,notices[i].Data[5]);
        }
        Can("C000",0x360);
        model.TickAt(start+5000);
        Assert.Equal(17,notices.Count);
        model.Reset();
        Assert.Null(model.LatestCan);
        Assert.Equal("0,200,0,0,0",Line("STATUS?"));
    }
    [Theory]
    [InlineData("G10","0..3")]
    [InlineData("G10","1..2")]
    [InlineData("G10","6..8")]
    [InlineData("G10","4..2")]
    [InlineData("G9","0..1")]
    public void InvalidBits(string key,string value)
    {
        var path=Path.GetTempFileName();
        try
        {
            File.Copy(Book,path,true);
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            using(var stream=zip.GetEntry("xl/worksheets/sheet4.xml")!.Open())
            {
                var doc=XDocument.Load(stream);
                var x=doc.Root!.Name.Namespace;
                var cell=doc.Descendants(x+"c").Single(c=>(string?)c.Attribute("r")==key);
                cell.SetAttributeValue("t","inlineStr");
                cell.ReplaceNodes(new XElement(x+"is",new XElement(x+"t",value)));
                stream.SetLength(0); stream.Position=0; doc.Save(stream);
            }
            Assert.Contains("データ構造",Assert.Throws<FormatException>(()=>model.Load(path)).Message);
        }
        finally {File.Delete(path);}
    }
}

