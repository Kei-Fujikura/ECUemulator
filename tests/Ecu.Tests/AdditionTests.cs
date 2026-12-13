using Ecu.Simulator;
using UartHost481;
using Ecu.Uart;
using System.IO.Compression;

public class AdditionTests : IDisposable
{
    static readonly string Book=Path.Combine(AppContext.BaseDirectory,"Products","Starter","Starter.xlsx");
    readonly string dir=Directory.CreateTempSubdirectory().FullName;
    string Target=>Path.Combine(dir,"追加.xlsx");
    static readonly CommandAddition Gain=new("Gain","UART1","Active",false,10,100,35,
        "text:GAIN?","text:GAIN={value}","text:GAIN={value}","text:OK {value}","text:ERR",true);
    static readonly CommandAddition Flag=new("Lamp","UART2","Active",true,0,1,1,
        "hex:30 00","hex:B0 {value}","hex:31 {value}","hex:B1 {value}","hex:FF 03",true);
    public void Dispose()=>Directory.Delete(dir,true);

    [Fact] public void RoundTripAndPreserve()
    {
        var original=File.ReadAllBytes(Book);
        var result=Gain.Save(Book,Target,[]);
        Assert.Contains("内部変数",result);
        Assert.Equal(original,File.ReadAllBytes(Book));
        var path=Path.Combine(dir,"二回目.xlsx");
        Flag.Save(Target,path,[]);
        var requests=ExcelRequest.Load(path).ToDictionary(r=>r.Name);
        var model=new LevelModel();
        model.Load(path);
        string Run(string job)
        {
            var req=requests[job];
            var rx=new Receiver(model.Product!.Profiles[req.Channel],(e,n)=>model.VirtualUart(req.Channel,e,n));
            return req.Decode(Assert.Single(rx.Feed(req.Data,0)).Response!);
        }
        Assert.Equal("GAIN=10",Run("GetGain"));
        Assert.Equal("OK 35",Run("SetGain"));
        Assert.Equal("GAIN=35",Run("GetGain"));
        Assert.Equal("B101",Run("SetLamp"));
        Assert.Equal("B001",Run("GetLamp"));
        Assert.Equal("BENCH-10",Run("ReadId"));
        using var archive=ZipFile.OpenRead(path);
        using var reader=new StreamReader(archive.GetEntry("xl/worksheets/sheet2.xml")!.Open());
        Assert.Contains("dataValidations",reader.ReadToEnd());
    }
    [Fact] public void NoHost()
    {
        var file=Path.Combine(AppContext.BaseDirectory,"Products","PacketDemo","Packet.xlsx");
        (Gain with {Host=false}).Save(file,Target,[]);
        Assert.Empty(new WorkbookReview(Target,[]).Issues);
    }
    [Fact] public void NoOverwrite()
    {
        File.WriteAllText(Target,"keep");
        Assert.Throws<IOException>(()=>Gain.Save(Book,Target,[]));
        Assert.Equal("keep",File.ReadAllText(Target));
    }
    [Theory]
    [InlineData("duplicate")]
    [InlineData("duplicate command")]
    [InlineData("out of bounds")]
    [InlineData("unknown state")]
    [InlineData("unknown channel")]
    [InlineData("mistyped request")]
    [InlineData("collision")]
    public void RefusePartialWrite(string issue)
    {
        var bad=issue switch {
            "duplicate"=>Gain with {Name="Level"},
            "duplicate command"=>Gain with {Read="text:GET?"},
            "out of bounds"=>Flag with {Sample=2},
            "unknown state"=>Gain with {State="Missing"},
            "unknown channel"=>Gain with {Channel="UART99"},
            "collision"=>Gain with {Read="text:GAIN=99",Host=false},
            _=>Gain with {Write="text:GAIN="}
        };
        Assert.Throws<FormatException>(()=>bad.Save(Book,Target,[]));
        Assert.Empty(Directory.GetFiles(dir));
    }
}
