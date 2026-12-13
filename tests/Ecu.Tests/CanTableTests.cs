using Ecu.Simulator;
using Ecu.StateMachine;

public class CanTableTests : IDisposable
{
    static readonly string Book=Path.Combine(AppContext.BaseDirectory,"Products","CanDemo","Can.xlsx");
    readonly string dir=Directory.CreateTempSubdirectory().FullName;
    string Target=>Path.Combine(dir,"更新.xlsx");
    public void Dispose()=>Directory.Delete(dir,true);
    readonly LevelModel model=new(){ClassicChannels=["CAN1"]};
    public CanTableTests()=>model.Load(Book);
    string Send(uint id,string hex)
    {
        var result=model.Can("CAN1",id,Convert.FromHexString(hex));
        return result is {} f?$"{f.Id:X3} {Convert.ToHexString(f.Data)}":"";
    }
    [Fact] public void ExcelClient()
    {
        var item=UartHost481.ExcelRequest.LoadCan(Book,"SetLevel",42,out int id);
        Assert.Equal("CAN1",item.Channel);
        Assert.Equal(0x350,id);
        Assert.Equal("A12A",Convert.ToHexString(item.Data));
        Assert.Throws<FormatException>(()=>UartHost481.ExcelRequest.LoadCan(Book,"SetLevel",null,out _));
        Assert.Throws<FormatException>(()=>UartHost481.ExcelRequest.LoadCan(Book,"Lock",1,out _));
    }
    [Fact] public void LockAndUnlock()
    {
        Assert.Equal("450 B014",Send(0x350,"A0"));
        Assert.Equal("450 B12A",Send(0x350,"A12A"));
        Assert.Equal("451 D0",Send(0x351,"C0"));
        Assert.Equal("Locked",model.View.State.State);
        Assert.Equal("450 E12A",Send(0x350,"A132"));
        Assert.Equal("",Send(0x351,"C0"));
        Assert.Equal("451 D1",Send(0x351,"C1"));
        Assert.Equal("450 B132",Send(0x350,"A132"));
        Assert.Equal("450 E132",Send(0x350,"A165"));
        Assert.Equal("450 B032",Send(0x350,"A0"));
    }
    [Fact] public void IgnoreOtherFrames()
    {
        Assert.Equal("",Send(0x321,"32"));
        Assert.Equal("",Send(0x350,"A1"));
        Assert.Null(model.Can("CAN2",0x350,[0xA1,1],true));
        Assert.Null(model.Can("CAN3",0x350,[0xA1,1]));
        Assert.Equal(20,model.View.State.Value);
        Assert.Throws<FormatException>(()=>model.Can("CAN1",0x800,[]));
        Assert.Throws<FormatException>(()=>model.Can("CAN1",0,new byte[9]));
        model.Load(null);
        Assert.Equal("421 000A",Send(0x321,"0A"));
    }
    [Fact] public void RejectUnknownChannel()
    {
        model.ClassicChannels=["OTHER"];
        Assert.Throws<FormatException>(()=>model.Load(Book));
        Assert.Equal("450 B014",Send(0x350,"A0"));
    }
    [Fact] public void EditAndAppend()
    {
        var book=new TransitionBook(Book){Initial="Locked",Value="5"};
        book.Rows.Single(r=>r.Row==12).Output=Output.Silent;
        book.Rows.Single(r=>r.Row==8).Max="49";
        book.Rows.Add(new(){From="Ready",To="Locked",Event="SetLevel",Update=Update.Input,Min="50",Max="100"});
        book.Save(Target,[]);
        model.Load(Target);
        Assert.Equal("",Send(0x350,"A132"));
        Assert.Equal("450 B005",Send(0x350,"A0"));
        Send(0x351,"C1");
        Assert.Equal("450 B132",Send(0x350,"A132"));
        Assert.Equal("Locked",model.View.State.State);
        Assert.Equal("450 E132",Send(0x350,"A1FF"));
    }
    [Fact] public void OverlapAndDelete()
    {
        var book=new TransitionBook(Book);
        book.Rows.Add(new(){From="Ready",To="Ready",Event="SetLevel",Min="100",Max="120"});
        Assert.Throws<FormatException>(()=>book.Save(Target,[]));
        Assert.False(File.Exists(Target));
        book.Rows.RemoveAt(book.Rows.Count-1);
        book.Rows.Remove(book.Rows.Single(r=>r.Row==13));
        book.Save(Target,[]);
        var saved=ExcelTable.Load(Target);
        Assert.Equal(7,saved.Rules.Count);
        Assert.Contains(saved.Rules,r=>r.Row==14);
        Assert.Equal(8,ExcelTable.Load(Book).Rules.Count);
    }
    [Fact] public void RejectChangedSource()
    {
        var copy=Path.Combine(dir,"source.xlsx");
        File.Copy(Book,copy);
        var book=new TransitionBook(copy);
        File.AppendAllText(copy,"changed");
        Assert.Throws<IOException>(()=>book.Save(Target,[]));
        Assert.False(File.Exists(Target));
    }
    [Fact] public void DuplicateMask()
    {
        var sheet=new ExcelTable.Sheet("CAN通信",new(),[7,8]);
        foreach(int n in sheet.Rows)
        {
            string[] cells=["CAN1","0x350",n==7?"A1 {value}":"A1 0A",n==7?"SetLevel":"Lock","0x450","B1","E1"];
            for(int i=0;i<7;i++) sheet.Cells[((char)('A'+i)).ToString()+n]=cells[i];
        }
        Assert.Contains("重複",Assert.Throws<FormatException>(()=>new CanTable(sheet,ExcelTable.Load(Book))).Message);
    }
    [Theory]
    [InlineData("FF FF FF FF FF FF FF FF FF")]
    [InlineData("0{value}0")]
    [InlineData("{value}{value}")]
    public void InvalidPattern(string hex)=>Assert.Throws<FormatException>(()=>CanTable.Pattern.Parse(hex));
}

