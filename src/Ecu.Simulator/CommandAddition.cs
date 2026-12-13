using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Ecu.Uart;
using Ecu.StateMachine;

namespace Ecu.Simulator;

internal record CommandAddition(string Name,string Channel,string State,bool Flag,int Initial,int Maximum,
    int Sample,string Read,string Answer,string Write,string Ack,string Reject,bool Host)
{
    internal string[] Events => ["Get"+Name,"Set"+Name];

    public string Save(string source,string destination,string[] reserved)
    {
        if(!Path.GetExtension(destination).Equals(".xlsx",StringComparison.OrdinalIgnoreCase))
            throw new FormatException("保存先には .xlsx を指定してください。");
        if(File.Exists(destination)) throw new IOException("既存のファイルは変更できません。新しい名前を指定してください。");
        if(!System.Text.RegularExpressions.Regex.IsMatch(Name,@"\A[A-Za-z_][A-Za-z_0-9]{0,59}\z"))
            throw new FormatException("変数名は半角英字または _ で始まる英数字と _ の60文字以内です。");
        if(Maximum is <1 or >255 || Flag && Maximum!=1 || Initial<0 || Initial>Maximum || Sample<0 || Sample>Maximum)
            throw new FormatException("初期値・試行値は 0～上限、上限は UInt8 が 1～255、Bool が 1 です。");
        if(Read.Contains("{value}") || Write.Split("{value}").Length!=2 || !Answer.Contains("{value}"))
            throw new FormatException("読出要求に {value} は不要です。読出応答と書込要求には {value} を入れてください。");
        string temp=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!,Guid.NewGuid()+".xlsx");
        using(var input=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
        {
            try { input.CopyTo(output); }
            catch { output.Dispose(); File.Delete(temp); throw; }
        }
        try
        {
            var def=ExcelProduct.Load(temp,out var old);
            if(old==null || !old.Profiles.ContainsKey(Channel)) throw new FormatException("UART設定のチャンネルを確認してください。");
            if(!def.Configuration.Ancestors(State).Any()) throw new FormatException("対象の状態が見つかりません。");
            if(old.Variables.Any(v=>v.Name==Name) || def.Rules.Any(r=>Events.Contains(r.Event)))
                throw new FormatException("変数名またはイベント名が既存の定義と重複しています。");
            var changes=new List<string>();
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Update))
            {
                void Add(string sheet,params object?[][] data)
                {
                    int first=WorkbookXml.Append(zip,sheet,data);
                    changes.Add(sheet+"   "+first+(data.Length>1?"～"+(first+data.Length-1):"")+" 行");
                }
                Add("内部変数", [Name,Flag?"Bool":"UInt8",Initial,0,Maximum,"RAM",null]);
                Add("状態遷移",[State,Events[0],null,null,State,"Keep","Reply"],
                    [State,Events[1],0,Maximum,State,"Keep","Reply"]);
                Add("UART通信",[Channel,Read,Events[0],Name,"Keep",null,Answer,Reject],
                    [Channel,Write,Events[1],Name,"Input",null,Ack,Reject]);
                if(Host)
                    Add("ホスト通信",[Events[0],Channel,Events[0],null,Format(Answer),2000],
                        [Events[1],Channel,Events[1],Sample,Format(Ack),2000]);
            }
            var review=new WorkbookReview(temp,reserved);
            if(review.Issues.Count!=0) throw new FormatException(string.Join("\n",review.Issues.Take(5)));
            var updated=ExcelProduct.Load(temp,out var product);
            var p=product!.Profiles[Channel];
            // Exercise every allowed value through the actual receiver to catch delimiter collisions
            // and overlaps with earlier commands, even without an optional host sheet.
            var machine=new Machine(updated);
            int index=p.Commands.Count-2;
            void Probe(int offset,int value)
            {
                string? seen=null;
                var rx=new Receiver(p,(trigger,n)=>{
                    seen=trigger;
                    return new(machine.Current,machine.Current with {Value=value},Output.Reply,null);
                });
                var frames=rx.Feed(p.Example(index+offset,value),0);
                if(rx.Pending || frames.Count!=1 || seen!=Events[offset] || frames[0].Response==null)
                    throw new FormatException($"{Events[offset]} 値 {value} で送受信できません。重複、本文長、終端を確認してください。");
            }
            Probe(0,Initial);
            for(int i=0;i<=Maximum;i++) Probe(1,i);
            File.Move(temp,destination);
            return string.Join("    ",changes);
        }
        finally { File.Delete(temp); }
    }

    static string Format(string pattern)=>pattern.StartsWith("text:",StringComparison.Ordinal)?"Text":"Hex";

}
