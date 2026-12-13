using Ecu.Simulator;
using Ecu.StateMachine;
using Ecu.Uart;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

public class VariantTests : IDisposable
{
    readonly string source=Path.Combine(AppContext.BaseDirectory,"Products","TimerDemo","Timed.xlsx");
    readonly string dir=Directory.CreateTempSubdirectory().FullName;
    string Master=>Path.Combine(dir,"Series.xlsx");
    string Single=>Path.Combine(dir,"Product.xlsx");
    string Sample(string name)=>Path.Combine(AppContext.BaseDirectory,"Products",name+"Demo",name+".xlsx");
    public void Dispose()=>Directory.Delete(dir,true);

    [Theory]
    [InlineData("Shared","CAN通信","D7:D1006","状態遷移","B")]
    [InlineData("Stream","自発送信","D7:D1006","内部変数","A")]
    [InlineData("Chain","状態遷移","E7:E1006","状態構成","B")]
    [InlineData("Shared","UART通信","A7:A1006","UART設定","A")]
    [InlineData("Shared","タイマー","E7:E1006","状態遷移","B")]
    public void InputListsSurviveExport(string product,string sheet,string range,string sourceName,string column)
    {
        new VariantBook(Sample(product)).Write(Master,null);
        new VariantBook(Master).Write(Single,"CAM-01");
        foreach(var path in new[]{Master,Single})
        {
            using var zip=ZipFile.OpenRead(path);
            var (doc,_)=WorkbookXml.OpenSheet(zip,sheet);
            var x=doc.Root!.Name.Namespace;
            var validations=doc.Root.Element(x+"dataValidations")!;
            Assert.Equal(validations.Elements().Count(),(int)validations.Attribute("count")!);
            var rule=validations.Elements().Single(r=>(string?)r.Attribute("sqref")==range);
            Assert.Equal($"INDIRECT(\"'{sourceName}'!${column}$7:${column}$1006\")",rule.Element(x+"formula1")!.Value);
            Assert.NotEmpty(doc.Descendants(x+"conditionalFormatting"));
        }
    }

    [Fact]
    public void NotesDoNotChangeBehaviorOrIntroduceGhostRows()
    {
        new VariantBook(source).Write(Master,null,true);
        using(var zip=ZipFile.Open(Master,ZipArchiveMode.Update))
        foreach(var (name,col) in new[]{("品番一覧","C"),("動作差分","D"),("動作一覧","B")})
        {
            var (doc,part)=WorkbookXml.OpenSheet(zip,name);
            var x=doc.Root!.Name.Namespace;
            var row=doc.Descendants(x+"row").Single(r=>(int)r.Attribute("r")! == 7);
            row.Add(new XElement(x+"c",new XAttribute("r",col+"7"),new XElement(x+"f","1+1")));
            doc.Root!.Element(x+"sheetData")!.Add(new XElement(x+"row",new XAttribute("r",35),
                new XElement(x+"c",new XAttribute("r",col+"35"),new XElement(x+"v",123))));
            WorkbookXml.SaveSheet(zip,doc,part);
        }
        var book=new VariantBook(Master);
        Assert.Equal(3,book.Items.Count);
        Assert.Contains("→ 500",book.Preview(book.Find("CAM-02")));
    }

    [Fact]
    public void BlankTargetAndUpdateStayButOutputIsMandatory()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory,"Products","Starter","Starter.xlsx"),Master);
        var before=ExcelTable.Load(Master);
        Edit("状態遷移","E7",null);
        Edit("状態遷移","F7",null);
        Assert.Equal(before.Rules.ToArray(),ExcelTable.Load(Master).Rules.ToArray());
        Assert.Empty(new WorkbookReview(Master,[]).Issues);
        Edit("状態遷移","G7",null);
        Assert.Contains("G7",Assert.Throws<FormatException>(()=>ExcelTable.Load(Master)).Message);
    }

    [Theory]
    [InlineData("CAM-01",true,"PONG")]
    [InlineData("CAM-02",false,"ACK")]
    [InlineData("CAM-03",false,"ACK")]
    public void UartVariantSuppressesOnlyOnePublication(string number,bool tick,string expected)
    {
        new VariantBook(Sample("Stream")).Write(Master,null,true);
        new VariantBook(Master).Write(Single,number);
        var machine=new Machine(ExcelProduct.Load(Single,out var product));
        var notices=new List<UartNotice>();
        product!.Published+=notices.Add;
        product.Apply(machine,"UART1","Start",null,0);
        product.Advance(machine,2000);
        Assert.Equal("READY Active\r\n",Encoding.ASCII.GetString(Assert.Single(notices).Data));
        notices.Clear();
        product.Advance(machine,2250);
        Assert.Equal(tick,notices.Any(n=>n.Channel=="UART1"));
        Assert.Equal("55AA02E00189B003",Convert.ToHexString(Assert.Single(notices,n=>n.Channel=="UART2").Data));
        var rx=new Receiver(product.Profiles["UART1"],(e,v)=>product.Apply(machine,"UART1",e,v,2300));
        Assert.Equal(expected+"\r\n",Encoding.ASCII.GetString(Assert.Single(rx.Feed("PING\r\n"u8.ToArray(),2300)).Response!));
        product.Advance(machine,10299);
        Assert.Equal("Active",machine.Current.State);
        product.Advance(machine,10300);
        Assert.Equal("TIMEOUT Lost\r\n",Encoding.ASCII.GetString(notices.Last().Data));
    }
    [Fact]
    public void InvalidSwitchAndMalformedReplyDoNotProduceFile()
    {
        new VariantBook(Sample("Stream")).Write(Master,null,true);
        Edit("動作差分","C7","停止");
        Assert.Contains("C7",Assert.Throws<FormatException>(()=>new VariantBook(Master)).Message);
        Edit("動作差分","C7","あり");
        Edit("動作差分","C8","hex:GG");
        Assert.ThrowsAny<FormatException>(()=>new VariantBook(Master).Write(Single,"CAM-02"));
        Assert.False(File.Exists(Single));
    }
    [Fact]
    public void CanMuteKeepsTimerAndRequestResponse()
    {
        new VariantBook(Sample("Shared")).Write(Master,null);
        using(var zip=ZipFile.Open(Master,ZipArchiveMode.Update))
        {
            var (doc,part)=WorkbookXml.OpenSheet(zip,"動作差分");
            var (catalog,_)=WorkbookXml.OpenSheet(zip,"設定項目");
            var x=doc.Root!.Name.Namespace;
            var labels=catalog.Descendants(x+"row").Where(r=>(int)r.Attribute("r")!>=7)
                .ToDictionary(r=>r.Elements().ElementAt(1).Value,r=>r.Elements().First().Value);
            int n=7;
            foreach(var (key,value) in new Dictionary<string,string>{
                ["CAN通知.CAN1.Active.Pulse.0x560"]="なし",
                ["CAN正常.CAN1.Power"]="DA {value}",
                ["CAN拒否.CAN1.WriteDrive"]="EE"})
                doc.Root!.Element(x+"sheetData")!.Add(Row(x,n++,"派生1",labels[key],value));
            WorkbookXml.SaveSheet(zip,doc,part);
        }
        var book=new VariantBook(Master);
        var model=new LevelModel();
        book.Load(model,"CAM-02");
        Assert.Equal("EE",Convert.ToHexString(model.Can("CAN1",0x361,Convert.FromHexString("A1D204FF838B"))!.Value.Data));
        Assert.Equal("DA01",Convert.ToHexString(model.Can("CAN1",0x360,[0xC0,1])!.Value.Data));
        model.TickAt(Environment.TickCount64+1000);
        Assert.Null(model.LatestCan);
        Assert.Equal("0",model.Product!.Variables.Single(v=>v.Name=="Counter").Value);
        book.Load(model,"CAM-01");
        Assert.Equal("D001",Convert.ToHexString(model.Can("CAN1",0x360,[0xC0,1])!.Value.Data));
        model.TickAt(Environment.TickCount64+1000);
        Assert.Equal(0x560u,model.LatestCan!.Id);
    }
    [Fact]
    public void HostDefinitionsSurviveExport()
    {
        var path=Path.Combine(AppContext.BaseDirectory,"Products","Starter","Starter.xlsx");
        new VariantBook(path).Write(Master,null);
        new VariantBook(Master).Write(Single,"CAM-02");
        var original=UartHost481.ExcelRequest.Load(path);
        var requests=UartHost481.ExcelRequest.Load(Single);
        Assert.NotEmpty(original);
        Assert.Equal(original.Select(x=>x.Name),requests.Select(x=>x.Name));
        Assert.Equal(original.Select(x=>Convert.ToHexString(x.Data)),requests.Select(x=>Convert.ToHexString(x.Data)));
        Assert.Empty(new WorkbookReview(Single,[]).Issues);
    }
    static XElement Row(XNamespace x,int n,params string[] values)=>new(x+"row",new XAttribute("r",n),
        values.Select((v,i)=>new XElement(x+"c",new XAttribute("r",$"{(char)('A'+i)}{n}"),new XAttribute("t","inlineStr"),
            new XElement(x+"is",new XElement(x+"t",v)))));
    [Fact]
    public void IncompleteSeriesCannotBeLoadedAsSingle()
    {
        new VariantBook(source).Write(Master,null,true);
        using(var zip=ZipFile.Open(Master,ZipArchiveMode.Update))
        {
            var book=WorkbookXml.Read(zip,"xl/workbook.xml");
            var x=book.Root!.Name.Namespace;
            book.Descendants(x+"sheet").Single(s=>(string?)s.Attribute("name")=="動作差分").Remove();
            WorkbookXml.SaveSheet(zip,book,"xl/workbook.xml");
        }
        Assert.Contains("動作差分",Assert.Throws<FormatException>(()=>new VariantBook(Master)).Message);
        Assert.Throws<FormatException>(()=>new LevelModel().Load(Master));
    }
    [Fact]
    public void DropdownsAndReorderedEntriesAreIndependentOfRowNumber()
    {
        new VariantBook(source).Write(Master,null,true);
        using(var zip=ZipFile.Open(Master,ZipArchiveMode.Update))
        {
            var (doc,part)=WorkbookXml.OpenSheet(zip,"動作差分");
            var x=doc.Root!.Name.Namespace;
            Assert.Equal(2,doc.Descendants(x+"dataValidation").Count());
            Assert.Single(doc.Descendants(x+"autoFilter"));
            Assert.Single(doc.Descendants(x+"conditionalFormatting"));
            var data=doc.Root!.Element(x+"sheetData")!;
            data.Elements().Where(r=>(int)r.Attribute("r")!>=7).Remove();
            data.Add(Row(x,8,"短時間起動","補正値","0"),Row(x,15,"短時間起動","Boot の時間 (ms)","600"));
            WorkbookXml.SaveSheet(zip,doc,part);
            var (catalog,target)=WorkbookXml.OpenSheet(zip,"設定項目");
            catalog.Descendants(x+"t").Single(t=>t.Value=="Offset の初期値").Value="補正値";
            WorkbookXml.SaveSheet(zip,catalog,target);
        }
        var b=new VariantBook(Master);
        Assert.Contains("補正値　5 → 0",b.Preview(b.Find("CAM-02")));
        b.Write(Single,"CAM-02");
        using var result=ZipFile.OpenRead(Single);
        Assert.DoesNotContain("動作差分",WorkbookXml.Read(result,"xl/workbook.xml").ToString());
        Assert.DoesNotContain("設定項目",WorkbookXml.Read(result,"xl/workbook.xml").ToString());
    }
    void Edit(string sheet,string address,string? value)
    {
        using var zip=ZipFile.Open(Master,ZipArchiveMode.Update);
        var (doc,part)=WorkbookXml.OpenSheet(zip,sheet);
        var x=doc.Root!.Name.Namespace;
        var c=doc.Descendants(x+"c").Single(e=>(string?)e.Attribute("r")==address);
        if(value==null) c.Remove(); else c.Descendants(x+"t").Single().Value=value;
        WorkbookXml.SaveSheet(zip,doc,part);
    }
    [Theory]
    [InlineData("CAM-01",2000,"OUT=89")]
    [InlineData("CAM-02",500,"OUT=96")]
    [InlineData("CAM-03",500,"OUT=96")]
    public void ExpandAndRun(string number,int boot,string expected)
    {
        new VariantBook(source).Write(Master,null,true);
        var original=File.ReadAllBytes(Master);
        var book=new VariantBook(Master);
        Assert.Contains("CAM-03",book.SharedNumbers(book.Find("CAM-02")));
        Assert.DoesNotContain("CAM-03",book.Preview(book.Find("CAM-02")));
        Assert.Throws<FormatException>(()=>new LevelModel().Load(Master));
        book.Write(Single,number);
        Assert.False(VariantBook.IsSeries(Single));
        Assert.Equal(original,File.ReadAllBytes(Master));
        var m=new Machine(ExcelProduct.Load(Single,out var p));
        p!.SyncState(m,0);
        long now=0;
        string Send(string cmd)
        {
            var rx=new Receiver(p.Profiles["UART1"],(e,v)=>p.Apply(m,"UART1",e,v,now));
            return Encoding.ASCII.GetString(rx.Feed(Encoding.ASCII.GetBytes(cmd+"\r\n"),now).Single().Response!).TrimEnd();
        }
        Assert.Equal("Booting",Send("START"));
        p.Advance(m,now=boot-1);
        Assert.Equal("ERR",Send("SCALE=42"));
        p.Advance(m,now=boot);
        Assert.Equal(expected,Send("SCALE=42"));
    }
    [Fact]
    public void SingleCopyAndUnassignedValues()
    {
        new VariantBook(source).Write(Master,null);
        var b=new VariantBook(Master);
        var m=new LevelModel();
        b.Load(m,"CAM-02");
        Assert.Equal("5",m.Product!.Variables.Single(v=>v.Name=="Offset").Value);
        Assert.Throws<FormatException>(()=>b.Load(m,"unknown"));
        Assert.Throws<IOException>(()=>b.Write(Master,"CAM-01"));
        Assert.Equal(1,m.Generation);
    }
    [Fact]
    public void BlankInheritsZeroOverridesAndChangedSourceStopsLoad()
    {
        new VariantBook(source).Write(Master,null,true);
        var old=new VariantBook(Master);
        Edit("動作差分","C7",null);
        Edit("動作差分","C8","0");
        Assert.Throws<IOException>(()=>old.Write(Single,"CAM-02"));
        Assert.False(File.Exists(Single));
        var b=new VariantBook(Master);
        Assert.DoesNotContain("Timer.",b.Preview(b.Find("CAM-02")));
        var model=new LevelModel();
        b.Load(model,"CAM-02");
        Assert.Equal("0",model.Product!.Variables.Single(v=>v.Name=="Offset").Value);
    }
    [Theory]
    [InlineData("品番一覧","A8","CAM-01")]
    [InlineData("品番一覧","B8","未知")]
    [InlineData("設定項目","B7","Timer.Unknown.ms")]
    [InlineData("動作差分","B7","不明")]
    [InlineData("動作差分","A7","標準")]
    [InlineData("動作差分","B8","Boot の時間 (ms)")]
    [InlineData("動作一覧","A8","標準")]
    [InlineData("動作差分","A7","未登録")]
    [InlineData("動作差分","C7","9")]
    [InlineData("動作差分","C8","256")]
    public void Invalid(string sheet,string cell,string value)
    {
        new VariantBook(source).Write(Master,null,true);
        Edit(sheet,cell,value);
        Assert.Contains(cell,Assert.Throws<FormatException>(()=>new VariantBook(Master)).Message);
    }
}
