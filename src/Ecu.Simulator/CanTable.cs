using Ecu.StateMachine;
using Ecu.Uart;
using System.Globalization;

namespace Ecu.Simulator;

internal record CanNotice(string Channel,uint Id,string Event,byte[] Data);

// Standard-ID CAN data frames. The extracted byte is passed to the common state machine.
internal sealed class CanTable
{
    internal sealed record Pattern(byte[] Bytes,int Index,BinaryLayout? Layout=null)
    {
        int FixedEnd=>Bytes.Length-(Layout?.Max??0);
        public FieldValues? Decode(byte[] data)=>Layout?.Decode(data.AsSpan(FixedEnd));
        public byte[] Render(int value)
        {
            var data=(byte[])Bytes.Clone();
            Layout?.Encode().CopyTo(data,FixedEnd);
            if(Index>=0) data[Index]=checked((byte)value);
            return data;
        }
        public bool Matches(byte[] data,Pattern? other=null)
        {
            if(data.Length!=Bytes.Length) return false;
            for(int i=0;i<Math.Min(FixedEnd,other?.FixedEnd??data.Length);i++)
                if(i!=Index && i!=other?.Index && data[i]!=Bytes[i]) return false;
            return true;
        }
        public static Pattern Parse(string spec,ExcelProduct? product=null,bool input=false)
        {
            if(spec.StartsWith("struct:",StringComparison.Ordinal))
            {
                var pair=spec[7..].Split('/');
                if(pair.Length!=2 || product==null || !product.Layouts.TryGetValue(pair[1],out var layout))
                    throw new FormatException("構造名を確認してください。例 struct:A1/Drive");
                byte[] prefix=Profile.Bytes(pair[0]);
                if(layout.Min!=layout.Max || prefix.Length+layout.Max>8 || input && !layout.Writable)
                    throw new FormatException("構造は先頭データ込みで固定 8 バイト以内、要求は RAM のみです。");
                return new([..prefix,..new byte[layout.Max]],-1,layout);
            }
            if(spec=="-") return new([], -1);
            var parts=spec.Split("{value}");
            if(parts.Length>2) throw new FormatException("{value} は 1 個までです。");
            var data=Profile.Bytes(string.Join("00",parts));
            if(data.Length is <1 or >8) throw new FormatException("データは 1～8 バイト、空データは - です。");
            return new(data,parts.Length==2?Profile.Bytes(parts[0]).Length:-1);
        }
    }
    internal record Entry(string Channel,uint Id,Pattern Request,string Event,uint ResponseId,Pattern Reply,Pattern Reject,int Row)
    {
        public string Label=>$"{Channel}   0x{Id:X3}   {Event}";
    }
    public List<Entry> Entries {get;}=[];
    internal record Push(string State,string Event,string Channel,uint Id,Pattern Data,int Row);
    public List<Push> Pushes {get;}=[];
    public static uint ParseId(string s)
    {
        if(!s.StartsWith("0x",StringComparison.OrdinalIgnoreCase) || s.Length is <3 or >5 ||
           !uint.TryParse(s.AsSpan(2),NumberStyles.AllowHexSpecifier,null,out uint id) || id>0x7ff)
            throw new FormatException("標準 ID は 0x000～0x7FF で指定します。");
        return id;
    }
    public CanTable(ExcelTable.Sheet sheet,Definition definition,ExcelProduct? product=null,ExcelTable.Sheet? push=null)
    {
        if(sheet.Rows.Count==0) throw new FormatException("CAN通信 に行がありません。");
        foreach(int n in sheet.Rows)
        {
            string Cell(string c)=>sheet.Get(c+n);
            try
            {
                var e=new Entry(Cell("A"),ParseId(Cell("B")),Pattern.Parse(Cell("C"),product,true),Cell("D"),
                    ParseId(Cell("E")),Pattern.Parse(Cell("F"),product),Pattern.Parse(Cell("G"),product),n);
                var rules=definition.Rules.Where(r=>r.Event==e.Event).ToArray();
                if(rules.Length==0 || rules.Any(r=>(r.Min!=null)!=(e.Request.Index>=0) || r.Min<0 || r.Max>255))
                    throw new FormatException("イベント名、入力の有無、範囲 0～255 を状態遷移と合わせてください。");
                var overlap=Entries.FirstOrDefault(p=>p.Channel==e.Channel && p.Id==e.Id &&
                    p.Request.Matches(e.Request.Bytes,e.Request));
                if(overlap!=null) throw new FormatException($"{overlap.Row} 行目と要求が重複します。");
                Entries.Add(e);
            }
            catch(FormatException ex) { throw new FormatException($"CAN通信!{n}   {ex.Message}",ex); }
        }
        if(push==null) return;
        if(product==null) throw new FormatException("CAN自発送信には内部変数を含む製品定義が必要です。");
        foreach(int n in push.Rows)
        {
            string Cell(string c)=>push.Get(c+n);
            try
            {
                var item=new Push(Cell("A"),Cell("B"),Cell("C"),ParseId(Cell("D")),Pattern.Parse(Cell("E"),product),n);
                if(!definition.Rules.Any(r=>r.From==item.State && r.Event==item.Event && r.Output==Output.Reply))
                    throw new FormatException("状態遷移に対応する Reply 行が必要です。");
                Pushes.Add(item);
            }
            catch(FormatException ex) { throw new FormatException($"CAN自発送信!{n}   {ex.Message}",ex); }
        }
    }
    public void ValidateChannels(string[]? channels)
    {
        if(channels!=null)
            foreach(var p in Pushes)
                if(!channels.Contains(p.Channel)) throw new FormatException($"CAN自発送信!C{p.Row} 未定義の CAN チャンネルです。");
        if(channels!=null)
            foreach(var e in Entries)
                if(!channels.Contains(e.Channel)) throw new FormatException($"CAN通信!A{e.Row}   {e.Channel} は channels.json の CAN にありません。");
    }
}
