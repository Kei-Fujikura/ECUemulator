using Ecu.Uart;
using Ecu.StateMachine;
using System.Text;
using System.IO.Compression;
using System.Xml.Linq;

public class ProductTests
{
    static readonly string Book=Path.Combine(AppContext.BaseDirectory,"Products","UartDemo","EcuModel.xlsx");
    readonly Machine machine;
    readonly ExcelProduct product;
    public ProductTests()
    {
        machine=new Machine(ExcelProduct.Load(Book,out var loaded));
        product=loaded!;
    }
    Receiver Port(string name)=>new(product.Profiles[name],(e,v)=>product.Apply(machine,name,e,v));
    string? Send(string line)
    {
        var reply=Assert.Single(Port("UART1").Feed(Encoding.ASCII.GetBytes(line+"\r\n"),0)).Response;
        return reply==null?null:Encoding.ASCII.GetString(reply);
    }

    [Fact]
    public void VariablesHaveSeparateStorageAndBounds()
    {
        Assert.Equal("OK 0\r\n",Send("BRIGHT=0"));
        Assert.Equal("OK 100\r\n",Send("BRIGHT=100"));
        Assert.Equal("ERR\r\n",Send("BRIGHT=101"));
        Assert.Equal("OK 3\r\n",Send("MODE=3"));
        Assert.Equal("ERR\r\n",Send("MODE=4"));
        Assert.Equal("BRIGHT=100\r\n",Send("BRIGHT?"));
        Assert.Equal("OK 50\r\n",Send("DEFAULT"));
        Assert.Equal("MODE=3\r\n",Send("MODE?"));
        product.Reset();
        Assert.Equal("MODE=0\r\n",Send("MODE?"));
    }

    [Fact]
    public void BinaryWriteAndTextReadShareState()
    {
        var reply=Port("UART2").Feed(Convert.FromHexString("AA55020303"),0).Single();
        Assert.Equal("55AA820303",Convert.ToHexString(reply.Response!));
        Assert.Equal("BRIGHT=3\r\n",Send("BRIGHT?"));
        Assert.Equal("Locked\r\n",Send("LOCK"));
        Assert.Equal("ERR\r\n",Send("BRIGHT=50"));
        Assert.Equal("BRIGHT=3\r\n",Send("BRIGHT?"));
        machine.SetVoltage("BATT",0);
        Assert.Null(Send("BRIGHT=50"));
        Assert.Null(Send("MODE=99"));
    }

    [Fact]
    public void LegacyBookHasNoProfileOverride()
    {
        ExcelProduct.Load(Path.Combine(AppContext.BaseDirectory,"Power.xlsx"),out var legacy);
        Assert.Null(legacy);
    }

    [Theory]
    [InlineData("D8","Missing",false)]
    [InlineData("D8","Model",false)]
    [InlineData("G7","text:{Unknown}",false)]
    [InlineData("C8","NoEvent",false)]
    [InlineData("B7","text:NAME?",true)]
    public void DefinitionChangesOnly(string cell,string value,bool valid)
    {
        var path=Path.GetTempFileName();
        try
        {
            File.Copy(Book,path,true);
            using (var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            {
                var e=zip.GetEntry("xl/worksheets/sheet1.xml")!;
                using var stream=e.Open();
                var doc=XDocument.Load(stream);
                var x=doc.Root!.Name.Namespace;
                var c=doc.Descendants(x+"c").Single(c=>(string?)c.Attribute("r")==cell);
                c.SetAttributeValue("t","inlineStr");
                c.ReplaceNodes(new XElement(x+"is",new XElement(x+"t",value)));
                stream.Position=0;
                stream.SetLength(0);
                doc.Save(stream);
            }
            if (!valid)
            {
                var error=Assert.Throws<FormatException>(()=>ExcelProduct.Load(path,out _));
                Assert.Contains("UART通信",error.Message);
                return;
            }
            var m=new Machine(ExcelProduct.Load(path,out var p));
            var rx=new Receiver(p!.Profiles["UART1"],(e,v)=>p.Apply(m,"UART1",e,v));
            Assert.Null(rx.Feed("ID?\r\n"u8,0).Single().Response);
            Assert.Equal("DEMO-CAM-05\r\n",Encoding.ASCII.GetString(rx.Feed("NAME?\r\n"u8,1).Single().Response!));
        }
        finally { File.Delete(path); }
    }
}
