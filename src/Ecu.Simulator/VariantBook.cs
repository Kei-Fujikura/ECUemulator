using Ecu.StateMachine;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Sheet = Ecu.StateMachine.ExcelTable.Sheet;

namespace Ecu.Simulator;

internal sealed partial class VariantBook
{
    internal const string Parts="品番一覧", Patterns="動作一覧", Standard="標準";
    internal const string Diff="動作差分", Catalog="設定項目";
    internal static bool IsManagementSheet(string? name)=>name is Parts or Patterns or Catalog or Diff;
    readonly Dictionary<Field,string> labels=new();
    internal record Part(string Number,string Pattern);
    internal enum FieldKind { Integer, Notification, Reply }
    internal record Field(string Key,string Sheet,string Address,string Common,double Min=0,double Max=0,
        FieldKind Kind=FieldKind.Integer,int[]? NotificationRows=null);
    internal IEnumerable<Field> Fields => fields.Values;
    readonly Dictionary<string,Field> fields=new();
    readonly Dictionary<string,Dictionary<Field,string>> patterns=new() { [Standard]=new() };
    internal List<Part> Items {get;}=[];
    internal string Path {get;}
    readonly byte[] hash;

    internal static bool IsSeries(string path)
    {
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        using var zip=new ZipArchive(stream);
        return WorkbookXml.Read(zip,"xl/workbook.xml").Descendants(X+"sheet")
            .Any(s=>IsManagementSheet((string?)s.Attribute("name")));
    }

    static string Column(int i) => i<=0 ? "" : Column((i-1)/26)+(char)('A'+(i-1)%26);

    internal VariantBook(string path)
    {
        Path=System.IO.Path.GetFullPath(path);
        using var input=File.OpenRead(Path);
        hash=SHA256.HashData(input);
        ExcelTable.Load(Path,(names,read)=>{
            if(names.Contains("タイマー"))
            {
                var timers=read("タイマー",["現在状態","タイマー名","時間ms"]);
                foreach(int n in timers.Rows)
                    Add(new($"Timer.{timers.Get("B"+n)}.ms",timers.Name,"C"+n,timers.Get("C"+n),10,86400000));
            }
            if(names.Contains("内部変数"))
            {
                var vars=read("内部変数",["変数名","型","初期値","最小","最大"]);
                foreach(int n in vars.Rows)
                {
                    (double lo,double hi)=vars.Get("B"+n) switch {
                        "UInt8"=>(0,255),"UInt16"=>(0,65535),"Int16"=>(-32768,32767),
                        "UInt32"=>(0,(double)uint.MaxValue),"Int32"=>(int.MinValue,int.MaxValue),"Bool"=>(0,1),
                        _=>(1,0)};
                    if(lo>hi) continue;
                    double Bound(string col,double fallback)=>vars.Cells.TryGetValue(col+n,out var v)
                        ? double.Parse(v,NumberStyles.Float,CultureInfo.InvariantCulture):fallback;
                    Add(new($"Variable.{vars.Get("A"+n)}.initial",vars.Name,"C"+n,vars.Get("C"+n),Bound("D",lo),Bound("E",hi)));
                }
            }
            if(names.Contains("自発送信"))
                AddNotices(read("自発送信",["現在状態","イベント","チャンネル","対象変数","送信本文"]),false);
            if(names.Contains("CAN自発送信"))
                AddNotices(read("CAN自発送信",["現在状態","イベント","チャンネル","送信ID","送信本文"]),true);
            if(names.Contains("UART通信"))
                AddReplies(read("UART通信",["チャンネル","要求","イベント","対象変数","操作","定数","正常応答","拒否応答"]),false);
            if(names.Contains("CAN通信"))
                AddReplies(read("CAN通信",["チャンネル","受信ID","要求","イベント","送信ID","正常応答","拒否応答"]),true);
            if(!names.Any(IsManagementSheet)) return;
            var missing=new[]{Parts,Patterns,Catalog,Diff}.Except(names).ToArray();
            if(missing.Length!=0)
                throw new FormatException("シリーズ原本に必要なシートが不足しています。「"+string.Join("」「",missing)+"」を確認してください。");
            ReadPatterns(read(Patterns,["動作"]),read(Catalog,["設定項目","対象キー"]),read(Diff,["動作","設定項目","設定値"]));
            ReadParts(read(Parts,["品番","動作"]));
        });
    }
    void AddNotices(Sheet sheet,bool can)
    {
        // Matching publications are one switch. Row numbers only address the hashed snapshot.
        foreach(var group in sheet.Rows.GroupBy(n=>(Channel:sheet.Get("C"+n),State:sheet.Get("A"+n),
            Event:sheet.Get("B"+n),Id:can?sheet.Get("D"+n):"")))
        {
            var (channel,state,trigger,id)=group.Key;
            string key=$"{(can?"CAN":"UART")}通知.{channel}.{state}.{trigger}"+(can?"."+id:"");
            Add(new(key,sheet.Name,"A"+group.First(),"あり",Kind:FieldKind.Notification,NotificationRows:group.ToArray()));
        }
    }

    void AddReplies(Sheet sheet,bool can)
    {
        string bus=can?"CAN":"UART";
        foreach(var group in sheet.Rows.GroupBy(n=>(Channel:sheet.Get("A"+n),Event:sheet.Get((can?"D":"C")+n))))
        {
            // Multiple commands may share an event. Don't guess which request should change.
            if(group.Count()!=1) continue;
            var n=group.Single();
            void Reply(string label,string col)
            {
                if(sheet.Cells.TryGetValue(col+n,out var common))
                    Add(new($"{bus}{label}.{group.Key.Channel}.{group.Key.Event}",sheet.Name,col+n,common,Kind:FieldKind.Reply));
            }
            Reply("正常",can?"F":"G");
            Reply("拒否",can?"G":"H");
        }
    }
    void Add(Field f)
    {
        if(!fields.TryAdd(f.Key,f)) throw new FormatException($"{f.Sheet}!{f.Address} 対象名が重複しています。");
    }

    void SetChange(string pattern,Field f,string value,string address)
    {
        if(f.Kind==FieldKind.Integer)
        {
            if(!long.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var v)||v<f.Min||v>f.Max)
                throw new FormatException($"{address} {f.Key} は {f.Min}～{f.Max} の整数です。");
            value=v.ToString(CultureInfo.InvariantCulture);
        }
        else if(f.Kind==FieldKind.Notification && value is not ("あり" or "なし"))
            throw new FormatException($"{address} {f.Key} は あり / なし / 空欄 で指定してください。");
        patterns[pattern].Add(f,value);
    }

    void ReadPatterns(Sheet options,Sheet catalog,Sheet diff)
    {
        var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(int n in options.Rows)
        {
            string name=options.Get("A"+n);
            if(!known.Add(name)) throw new FormatException($"動作一覧!A{n} 動作名が重複しています。{name}");
            if(name!=Standard) patterns.Add(name,new());
        }
        if(!known.Contains(Standard)) throw new FormatException("動作一覧に「標準」が必要です。");
        var byName=new Dictionary<string,Field>(StringComparer.OrdinalIgnoreCase);
        foreach(int n in catalog.Rows)
        {
            string name=catalog.Get("A"+n), key=catalog.Get("B"+n);
            if(!fields.TryGetValue(key,out var f)||!labels.TryAdd(f,name))
                throw new FormatException($"設定項目!B{n} 対象が存在しないか重複しています。{key}");
            if(!byName.TryAdd(name,f)) throw new FormatException($"設定項目!A{n} 名称が重複しています。{name}");
        }
        var seen=new HashSet<(string,Field)>();
        foreach(int n in diff.Rows)
        {
            string name=diff.Get("A"+n),label=diff.Get("B"+n);
            if(name==Standard||!patterns.ContainsKey(name))
                throw new FormatException($"動作差分!A{n} 標準以外の登録済み動作を指定してください。{name}");
            if(!byName.TryGetValue(label,out var f)) throw new FormatException($"動作差分!B{n} 未登録の設定項目です。{label}");
            if(!seen.Add((name,f))) throw new FormatException($"動作差分!B{n} 同じ動作と設定項目が重複しています。{name} / {label}");
            if(diff.Cells.TryGetValue("C"+n,out var value)) SetChange(name,f,value,$"動作差分!C{n}");
        }
    }

    void ReadParts(Sheet parts)
    {
        var numbers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(int n in parts.Rows)
        {
            var item=new Part(parts.Get("A"+n),parts.Get("B"+n));
            if(!numbers.Add(item.Number)) throw new FormatException($"品番一覧!A{n} 品番が重複しています。{item.Number}");
            if(!patterns.ContainsKey(item.Pattern)) throw new FormatException($"品番一覧!B{n} 未登録の動作です。{item.Pattern}");
            Items.Add(item);
        }
        if(Items.Count==0) throw new FormatException("品番一覧!A7 から品番と動作を入力してください。");
    }

    internal Part Find(string number)=>Items.SingleOrDefault(i=>i.Number==number)
        ??throw new FormatException($"未登録の品番です。{number}");
    internal string Preview(Part item)
    {
        var changes=patterns[item.Pattern];
        var shared=Items.Where(p=>p.Pattern==item.Pattern).Select(p=>p.Number);
        return "同じ動作の品番　"+string.Join("、",shared)+"\n"+
            (changes.Count==0?"全項目が共通値です。":string.Join("\n",changes.Select(p=>$"{labels.GetValueOrDefault(p.Key,p.Key.Key)}　{p.Key.Common} → {p.Value}")));
    }

    internal void Write(string destination,string? number,bool demo=false)
    {
        var temp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.Copy(Path,temp);
            using(var input=File.OpenRead(temp))
                if(!SHA256.HashData(input).SequenceEqual(hash)) throw new IOException("原本が更新されました。開き直してください。");
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Update))
            {
                if(number==null)
                {
                    if(Items.Count>0) throw new InvalidOperationException("既にシリーズ原本です。単品の Excel を選択してください。");
                    AddSheets(zip,demo);
                }
                else
                {
                    Apply(zip,patterns[Find(number).Pattern]);
                    RemoveSheets(zip);
                }
            }
            if(number==null) _=new VariantBook(temp);
            else new LevelModel().Load(temp);
            File.Move(temp,destination,false);
        }
        finally { File.Delete(temp); }
    }

    internal void Load(LevelModel model,string number)
    {
        var temp=System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
        try { Write(temp,number); model.Load(temp); }
        finally { File.Delete(temp); }
    }
}

