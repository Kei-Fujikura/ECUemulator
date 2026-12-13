using System.Globalization;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;
using static Ecu.Uart.ExcelProduct;
using Sheet = Ecu.StateMachine.ExcelTable.Sheet;

namespace Ecu.Uart;

public sealed class FieldValues
{
    internal FieldValues(Dictionary<string,string> values,string? error=null)
    {
        Values=values.AsReadOnly();
        Error=error;
    }
    public IReadOnlyDictionary<string,string> Values { get; }
    public string? Error { get; }
}

/// <summary>Excel row order defines field order. Positions are relative to the end of the opcode.</summary>
public sealed class BinaryLayout
{
    enum Order { BE, LE }
    enum Width { Fixed, U8, U16 }
    record Field(Variable Variable,Order Endian,Width Width,int Size,int? Offset,int? Bit,int Mask,int Row)
    {
        public int Prefix => Width switch { Width.U8=>1,Width.U16=>2,_=>0 };
    }

    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    static readonly UTF8Encoding Utf8=new(false,true);
    readonly List<Field> fields=[];
    public int Min { get; private set; }
    public int Max { get; private set; }
    public bool Writable => fields.All(f=>f.Variable.Access==Access.RAM);

    internal static Dictionary<string,BinaryLayout> Read(Sheet? sheet,Dictionary<string,Variable> vars)
    {
        Dictionary<string,BinaryLayout> result=new();
        if (sheet==null) return result;
        var constraints=new Dictionary<string,(int size,bool fixedSize)>();
        foreach (var n in sheet.Rows)
        {
            string name=sheet.Get($"A{n}");
            if (!result.TryGetValue(name,out var layout)) result[name]=layout=new();
            if (!vars.TryGetValue(sheet.Get($"B{n}"),out var v) || layout.fields.Any(f=>f.Variable==v))
                throw new FormatException($"データ構造!B{n} 変数が未定義または重複しています。");
            var order=sheet.Choice<Order>($"C{n}");
            var width=sheet.Choice<Width>($"D{n}");
            int? limit=sheet.OptionalInt($"E{n}"),offset=sheet.OptionalInt($"F{n}"),bit=null;
            int mask=255;
            if(sheet.Cells.TryGetValue($"G{n}",out var bits))
            {
                var range=bits.Split("..");
                if(range.Length>2 || !int.TryParse(range[0],out int lo) || !int.TryParse(range[^1],out int hi)
                    || lo<0 || hi>7 || hi<lo || offset==null || !v.Scalar || v.Type==Kind.Bool && lo!=hi)
                    throw new FormatException($"データ構造!G{n} 位置を指定し、Bool は 0～7、UInt8 は 0..3 などで指定します。");
                bit=lo;
                mask=(1<<(hi-lo+1))-1;
                if(v.Max>mask) throw new FormatException($"データ構造!G{n} {v.Name} の最大値は {mask} 以下にしてください。");
            }
            int size=v.Type switch {
                Kind.UInt8 or Kind.Bool=>1, Kind.Int16 or Kind.UInt16=>2,
                Kind.UInt32 or Kind.Int32 or Kind.Float32=>4, _=>limit??0
            };
            if (size is <1 or >4096 || width==Width.U8 && size>255 ||
                v.Numeric && (limit!=null || width!=Width.Fixed))
                throw new FormatException($"データ構造!D{n}:G{n} 長さ・位置・ビットを確認してください。");
            if (!v.Numeric && !constraints.TryAdd(v.Name,(size,width==Width.Fixed)) &&
                constraints[v.Name]!=(size,width==Width.Fixed))
                throw new FormatException($"データ構造!E{n} 同じ可変データは上限と固定・可変の区別を統一してください。");
            var field=new Field(v,order,width,size,offset,bit,mask,n);
            bool shared=bit!=null && layout.fields.LastOrDefault() is { Bit:not null } prev && prev.Offset==offset;
            if (offset is <0 or >4095 || offset!=null && (layout.Min!=layout.Max ||
                offset<layout.Max && !shared || shared && layout.fields.Any(f=>f.Offset==offset &&
                    ((f.Mask<<(f.Bit??0)) & (mask<<(bit??0)))!=0)))
                throw new FormatException($"データ構造!F{n}:G{n} 位置が重複、逆順、または可変項目の後に指定されています。");
            if (!shared)
            {
                layout.Min=(offset??layout.Min)+field.Prefix+(width==Width.Fixed?size:0);
                layout.Max=(offset??layout.Max)+field.Prefix+size;
            }
            if (layout.Max>4096) throw new FormatException($"データ構造!{n} 最大長が 4096 を超えます。");
            layout.fields.Add(field);
        }
        foreach (var layout in result.Values) _=layout.Encode();
        return result;
    }

    static int ReadSize(ReadOnlySpan<byte> span,bool little) =>
        little ? ReadUInt16LittleEndian(span) : ReadUInt16BigEndian(span);
    static void PutSize(Span<byte> span,int n,bool little)
    {
        if (little) WriteUInt16LittleEndian(span,checked((ushort)n));
        else WriteUInt16BigEndian(span,checked((ushort)n));
    }

    public byte[] Encode()
    {
        var bytes=new byte[Max];
        int pos=0;
        foreach(var f in fields)
        {
            var v=f.Variable;
            bool le=f.Endian==Order.LE;
            int start=f.Offset??pos;
            var span=bytes.AsSpan(start);
            if (!v.Numeric)
            {
                var data=v.Type==Kind.Bytes?Convert.FromHexString(v.Value):Utf8.GetBytes(v.Value);
                if (data.Length>f.Size || f.Width==Width.Fixed &&
                    (v.Type==Kind.Bytes && data.Length!=f.Size || v.Type==Kind.String && v.Value.Contains('\0')))
                    throw new FormatException($"データ構造!E{f.Row} {v.Name} の初期値とバイト長が一致しません。");
                if (f.Prefix==1) span[0]=checked((byte)data.Length);
                if (f.Prefix==2) PutSize(span,data.Length,le);
                data.CopyTo(span[f.Prefix..]);
                pos=start+f.Prefix+(f.Prefix==0?f.Size:data.Length);
                continue;
            }
            pos=start+f.Size;
            if (f.Size==1) span[0]|=(byte)(byte.Parse(v.Value,Inv)<<(f.Bit??0));
            else if (f.Size==2) PutSize(span,unchecked((ushort)int.Parse(v.Value,Inv)),le);
            else
            {
                uint bits=v.Type==Kind.Float32 ? BitConverter.SingleToUInt32Bits(float.Parse(v.Value,Inv))
                    : unchecked((uint)long.Parse(v.Value,Inv));
                if (le) WriteUInt32LittleEndian(span,bits); else WriteUInt32BigEndian(span,bits);
            }
        }
        return bytes[..pos];
    }

    public FieldValues Decode(ReadOnlySpan<byte> bytes)
    {
        Dictionary<string,string> values=new();
        FieldValues Error(string issue)=>new(new Dictionary<string,string>(),issue);
        int pos=0;
        foreach (var f in fields)
        {
            var v=f.Variable;
            string issue=$"データ構造!{f.Row} {v.Name}";
            int start=f.Offset??pos;
            bool le=f.Endian==Order.LE;
            if(start+f.Prefix>bytes.Length) return Error(issue+" 長さ欄不足");
            int size=f.Prefix switch { 1=>bytes[start],2=>ReadSize(bytes[start..],le),_=>f.Size };
            pos=start+f.Prefix+size;
            if (size>f.Size || pos>bytes.Length) return Error(issue+" 長さ不正");
            var data=bytes.Slice(start+f.Prefix,size);
            if (!v.Numeric)
            {
                if (v.Type==Kind.Bytes) values.Add(v.Name,Convert.ToHexString(data));
                else
                {
                    if(f.Prefix==0) data=data.TrimEnd((byte)0);
                    if(f.Prefix==0 && data.Contains((byte)0)) return Error(issue+" 文字列途中の NUL");
                    try { values.Add(v.Name,Utf8.GetString(data)); }
                    catch(DecoderFallbackException) { return Error(issue+" UTF-8 不正"); }
                }
                continue;
            }
            string value;
            if (f.Size==1) value=((data[0]>>(f.Bit??0))&f.Mask).ToString(Inv);
            else if (f.Size==2)
            {
                int raw=ReadSize(data,le);
                value=(v.Type==Kind.Int16 ? unchecked((short)raw) : raw).ToString(Inv);
            }
            else
            {
                uint raw=le?ReadUInt32LittleEndian(data):ReadUInt32BigEndian(data);
                value=v.Type switch {
                    Kind.Float32=>BitConverter.UInt32BitsToSingle(raw).ToString("R",Inv),
                    Kind.Int32=>unchecked((int)raw).ToString(Inv),
                    _=>raw.ToString(Inv)
                };
            }
            if (!v.Accepts(value)) return Error(issue+" 範囲外");
            values.Add(v.Name,value);
        }
        return pos==bytes.Length ? new(values) : Error("末尾に余分なデータがあります。");
    }
}

