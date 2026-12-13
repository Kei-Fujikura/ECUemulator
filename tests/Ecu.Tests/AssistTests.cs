using Ecu.Simulator;
using UartHost481;
using System.IO.Compression;
using System.Xml.Linq;

public class AssistTests
{
    static string Book=>Path.Combine(AppContext.BaseDirectory,"Products","Starter","Starter.xlsx");
    static void Edited(int index,Action<string> test,params (string key,string value)[] cells)
    {
        string file=Path.GetTempFileName();
        try
        {
            File.Copy(Book,file,true);
            using(var zip=ZipFile.Open(file,ZipArchiveMode.Update))
            using(var stream=zip.GetEntry($"xl/worksheets/sheet{index}.xml")!.Open())
            {
                var doc=XDocument.Load(stream);
                var x=doc.Root!.Name.Namespace;
                foreach(var (key,value) in cells)
                {
                    var cell=doc.Descendants(x+"c").Single(c=>(string?)c.Attribute("r")==key);
                    cell.SetAttributeValue("t","inlineStr");
                    cell.ReplaceNodes(new XElement(x+"is",new XElement(x+"t",value)));
                }
                stream.Position=0;
                stream.SetLength(0);
                doc.Save(stream);
            }
            test(file);
        }
        finally { File.Delete(file); }
    }
    [Fact] public void OfflinePreview()
    {
        var r=new WorkbookReview(Book,[]);
        Assert.Empty(r.Issues);
        Assert.Equal(4,r.Preview.Count);
        Assert.Contains("OK 42",r.Preview[0]);
        Assert.Contains("LEVEL=10",r.Preview[1]);
        Assert.Contains("A019",r.Preview[3]);
    }
    [Fact] public void MultipleCorrections()
    {
        Edited(2,path=>{
            var r=new WorkbookReview(path,[]);
            Assert.Contains(r.Issues,s=>s.Contains("UART通信!A7") && s.Contains("UART1"));
            Assert.Contains(r.Issues,s=>s.Contains("UART通信!D8") && s.Contains("Level"));
        },("A7","BAD"),("D8","missing"));
    }
    [Fact] public void RuntimeInput()
    {
        Edited(1,path=>{
            var req=ExcelRequest.Load(path)[0];
            Assert.Equal("5345543D300D0A",Convert.ToHexString(req.Data));
            Assert.Equal(1300,req.TimeoutMs);
            Assert.Contains("OK 0",new WorkbookReview(path,[]).Preview[0]);
        },("D7","0"),("F7","1300"));
    }
    [Theory]
    [InlineData("A7","GetLevel")]
    [InlineData("C7","Unknown")]
    [InlineData("D7","")]
    [InlineData("D10","256")]
    [InlineData("F7","0")]
    [InlineData("E9","Binary")]
    public void InvalidHostInput(string key,string value)
    {
        Edited(1,path=>Assert.Throws<FormatException>(()=>ExcelRequest.Load(path)),(key,value));
    }
    [Fact] public void FrameCheck()
    {
        var req=ExcelRequest.Load(Book)[3];
        Assert.Equal("A019",req.Decode(Convert.FromHexString("55AAA0190D")));
        Assert.Throws<InvalidDataException>(()=>req.Decode(Convert.FromHexString("55AAA01903")));
    }
    [Fact] public void LegacyBook()
    {
        string path=Path.Combine(AppContext.BaseDirectory,"Products","PacketDemo","Packet.xlsx");
        Assert.Empty(new WorkbookReview(path,[]).Issues);
        Assert.Throws<FormatException>(()=>ExcelRequest.Load(path));
    }
}
