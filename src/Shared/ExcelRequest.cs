using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace UartHost481
{
    // Shared by the .NET 4.8.1 client and the offline editor. No Excel automation.
    public sealed class ExcelRequest
    {
        public string Name { get; private set; } = "";
        public string Channel { get; private set; } = "";
        public string Event { get; private set; } = "";
        public int TimeoutMs { get; private set; }
        public byte[] Data { get; private set; } = new byte[0];
        public string Format { get; private set; } = "";
        private byte[] header = new byte[0], tail = new byte[0];
        private Encoding encoding = Encoding.ASCII;

        public string Decode(byte[] frame)
        {
            if (frame.Length < header.Length + tail.Length ||
                !frame.Take(header.Length).SequenceEqual(header) ||
                !frame.Skip(frame.Length-tail.Length).SequenceEqual(tail))
                throw new InvalidDataException(Name + " 応答のヘッダまたは終端が不正です。");
            int count=frame.Length-header.Length-tail.Length;
            return Format=="Text" ? encoding.GetString(frame,header.Length,count) :
                count==0 ? "" : BitConverter.ToString(frame,header.Length,count).Replace("-","");
        }

        private static byte[] Hex(string value)
        {
            string s=string.Concat(value.Where(c=>!char.IsWhiteSpace(c)));
            if (s.Length%2!=0) throw new FormatException("HEX の桁数は偶数にしてください。");
            return Enumerable.Range(0,s.Length/2).Select(i=>byte.Parse(s.Substring(2*i,2),
                NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture)).ToArray();
        }

        public static List<ExcelRequest> Load(string path)
        {
            var issues=new List<string>();
            var result=Inspect(path,issues);
            if (issues.Count!=0) throw new FormatException(string.Join(Environment.NewLine,issues));
            if (result.Count==0) throw new FormatException("ホスト通信 シートの定義がありません。");
            return result;
        }

        // Load just one classic CAN request from the same master as the simulator.
        public static ExcelRequest LoadCan(string path,string eventName,byte? value,out int id)
        {
            return LoadCanCore(path,eventName,value,out id,new Dictionary<string,int>());
        }

        public static ExcelRequest LoadCanFields(string path,string eventName,IDictionary<string,int> fields,out int id)
        {
            return LoadCanCore(path,eventName,null,out id,fields);
        }

        private static ExcelRequest LoadCanCore(string path,string eventName,byte? value,out int id,IDictionary<string,int> fields)
        {
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            using(var zip=new ZipArchive(file,ZipArchiveMode.Read))
            {
                var book=new Workbook(zip);
                var rows=book.Rows("CAN通信","チャンネル 受信ID 要求 イベント 送信ID 正常応答 拒否応答")
                    .Where(r=>r[3]==eventName).ToArray();
                if(rows.Length!=1 || eventName=="") throw new FormatException("CAN通信のイベント名は一意に指定してください。");
                var row=rows[0];
                if(row[0]=="" || !row[1].StartsWith("0x",StringComparison.OrdinalIgnoreCase) || row[1].Length>5 ||
                    !int.TryParse(row[1].Substring(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out id) || id>0x7ff)
                    throw new FormatException("CAN通信!"+row.Number+" チャンネルと標準 ID を確認してください。");
                if(row[2].StartsWith("struct:",StringComparison.Ordinal))
                {
                    if(value.HasValue) throw new FormatException("構造体は変数名と値を指定してください。");
                    var encoded=PackCan(book,row[2].Substring(7),fields);
                    return new ExcelRequest { Channel=row[0], Event=eventName, Name=eventName, Data=encoded, Format="Hex" };
                }
                if(fields.Count!=0) throw new FormatException("構造体の要求を指定してください。");
                var parts=row[2].Split(new[]{"{value}"},StringSplitOptions.None);
                if(parts.Length!=(value.HasValue?2:1) || row[2]=="")
                    throw new FormatException("CAN通信!"+row.Number+" 入力値の有無を確認してください。");
                byte[] data=row[2]=="-"?new byte[0]:Hex(parts[0]);
                if(value.HasValue) data=data.Concat(new[]{value.Value}).Concat(Hex(parts[1])).ToArray();
                if(data.Length>8) throw new FormatException("CAN通信は 8 バイトまでです。");
                return new ExcelRequest { Channel=row[0], Event=eventName, Name=eventName, Data=data, Format="Hex" };
            }
        }

        // Integer signal subset for the Framework host. Reject unsupported layouts before sending.
        private static byte[] PackCan(Workbook book,string pattern,IDictionary<string,int> input)
        {
            var parts=pattern.Split('/');
            if(parts.Length!=2) throw new FormatException("struct:HEX/構造名 を指定してください。");
            var prefix=Hex(parts[0]);
            var variables=book.Rows("内部変数","変数名 型 初期値 最小 最大 属性").ToDictionary(v=>v[0]);
            var layout=book.Rows("データ構造","構造名 変数名 バイト順 長さ方式 最大バイト 位置 ビット")
                .Where(f=>f[0]==parts[1]).ToArray();
            if(layout.Length==0 || input.Count!=layout.Length) throw new FormatException("構造名と指定項目数を確認してください。");
            var data=new byte[8];
            var used=new int[8];
            int pos=0;
            foreach(var f in layout)
            {
                string name=f[1];

                int n;
                if(!variables.TryGetValue(name,out var v) || v[5]!="RAM" || !input.TryGetValue(name,out n) ||
                   f[3]!="Fixed" || f[4]!="" || (f[2]!="LE" && f[2]!="BE"))
                    throw new FormatException("データ構造!"+f.Number+" "+name+" 入力または定義が不正です。");
                int max;
                switch(v[1])
                {
                    case "Bool": max=1; break;
                    case "UInt8": max=255; break;
                    case "UInt16": max=65535; break;
                    case "Int16": max=32767; break;
                    default: throw new FormatException("ホスト未対応の信号型 "+v[1]);
                }
                if(n<(v[1]=="Int16"?-32768:0) || n>max ||
                   (v[3]!="" && n<int.Parse(v[3],CultureInfo.InvariantCulture)) ||
                   (v[4]!="" && n>int.Parse(v[4],CultureInfo.InvariantCulture)))
                    throw new FormatException(name+" の範囲外です。");
                int start=f[5]==""?pos:int.Parse(f[5],CultureInfo.InvariantCulture);
                int size=max>255?2:1;
                if(start<0 || start>8-prefix.Length-size) throw new FormatException("CAN の最大長を超えます。");
                pos=Math.Max(pos,start+size);
                int mask=255;
                if(f[6]!="")
                {
                    var bits=f[6].Split(new[]{".."},StringSplitOptions.None);
                    int lo=int.Parse(bits[0]),hi=int.Parse(bits[bits.Length-1]);
                    if(bits.Length>2 || lo<0 || hi<lo || hi>7 || size!=1 || f[5]=="" ||
                        (v[1]=="Bool" && hi!=lo) || n>=(1<<(hi-lo+1)))
                        throw new FormatException(name+" のビット範囲が不正です。");
                    mask=((1<<(hi-lo+1))-1)<<lo;
                    n<<=lo;
                }
                for(int j=0;j<size;j++)
                {
                    if((used[start+j]&mask)!=0) throw new FormatException(name+" の位置が重複しています。");
                    used[start+j]|=mask;
                    int shift=8*(f[2]=="LE"?j:size-1-j);
                    data[start+j]|=(byte)((n>>shift)&mask);
                }
            }
            return prefix.Concat(data.Take(pos)).ToArray();
        }

        internal static List<ExcelRequest> Inspect(string path,List<string> issues)
        {
            var result=new List<ExcelRequest>();
            using (var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            using (var zip=new ZipArchive(file,ZipArchiveMode.Read))
            {
                var book=new Workbook(zip);
                if (!book.Has("ホスト通信")) return result;
                var jobs=book.Rows("ホスト通信","実行名 チャンネル イベント 入力値 受信形式 待ち時間ms");
                var channels=book.Rows("UART設定","チャンネル 文字コード 受信ヘッダ 受信終端 本文長 送信ヘッダ 送信終端");
                var commands=book.Rows("UART通信","チャンネル 要求 イベント");
                var extra=book.Has("フレーム拡張") ? book.Rows("フレーム拡張","チャンネル 長さ欄 検査値") : new List<Row>();
                var names=new HashSet<string>();
                if (jobs.Count==0) issues.Add("ホスト通信!A7 実行名を入力してください。");
                foreach (var row in jobs)
                {
                    try
                    {
                        var req=new ExcelRequest { Name=row[0], Channel=row[1], Event=row[2], Format=row[4] };
                        if (row[0]=="" || !names.Add(row[0])) throw new FormatException("A列 実行名が空または重複しています。");
                        var ports=channels.Where(c=>c[0]==req.Channel).ToArray();
                        if (req.Channel=="" || ports.Length!=1) throw new FormatException("B列 UART設定に一致するチャンネルを1件指定してください。");
                        var port=ports[0];
                        var matches=commands.Where(c=>c[0]==req.Channel && c[2]==req.Event).ToArray();
                        if (req.Event=="" || matches.Length!=1) throw new FormatException("C列 UART通信のチャンネルとイベントが一意に決まりません。");
                        if (extra.Any(c=>c[0]==req.Channel && (c[1]!="None" || c[2]!="None")))
                            throw new FormatException("このホスト例は長さ欄・検査値付きの電文に未対応です。");
                        if (req.Format!="Text" && req.Format!="Hex") throw new FormatException("E列 Text または Hex が必要です。");
                        int timeout;
                        if (!int.TryParse(row[5],out timeout) || timeout<1 || timeout>20000)
                            throw new FormatException("F列 1～20000 ms の整数が必要です。");
                        req.TimeoutMs=timeout;
                        req.encoding=Encoding.GetEncoding(port[1],EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                        if (!new[]{20127,65001,932}.Contains(req.encoding.CodePage)) throw new FormatException("文字コードが未対応です。");
                        string pattern=matches[0][1];
                        bool text=pattern.StartsWith("text:",StringComparison.Ordinal);
                        if (!text && !pattern.StartsWith("hex:",StringComparison.Ordinal))
                            throw new FormatException("このホスト例では text: と hex: を使えます。");
                        var pieces=pattern.Substring(text?5:4).Split(new[]{"{value}"},StringSplitOptions.None);
                        if (pieces.Length>2 || pieces.Any(p=>p.Contains("{") || p.Contains("}")) ||
                            (pieces.Length==2)!=(row[3]!="")) throw new FormatException("D列 入力値の有無と {value} の個数を確認してください。");
                        string value="";
                        if (pieces.Length==2)
                        {
                            int n;
                            if (!int.TryParse(row[3],NumberStyles.None,CultureInfo.InvariantCulture,out n) || n>(text?999:255))
                                throw new FormatException("D列 入力値は文字列で 0～999、HEX で 0～255 の整数です。");
                            value=n.ToString(text?"D":"X2",CultureInfo.InvariantCulture);
                        }
                        string content=string.Join(value,pieces);
                        byte[] body=text ? req.encoding.GetBytes(content) : Hex(content);
                        var end=Hex(port[3]);
                        if (body.Length==0 || body.Length>4096 ||
                            (port[4]!="" ? int.Parse(port[4],CultureInfo.InvariantCulture)!=body.Length : end.Length==0))
                            throw new FormatException("UART設定の本文長または受信終端を確認してください。");
                        req.Data=Hex(port[2]).Concat(body).Concat(end).ToArray();
                        req.header=Hex(port[5]);
                        req.tail=Hex(port[6]);
                        result.Add(req);
                    }
                    catch(Exception e) when(e is FormatException || e is ArgumentException || e is OverflowException)
                    { issues.Add("ホスト通信!"+row.Number+" "+e.Message); }
                }
            }
            return result;
        }

        private sealed class Row
        {
            public readonly int Number;
            readonly string[] values;
            public Row(int number,int width) { Number=number; values=new string[width]; }
            public string this[int i] { get { return values[i]??""; } set { values[i]=value; } }
        }

        private sealed class Workbook
        {
            static readonly XNamespace X="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            readonly ZipArchive archive;
            readonly XElement[] sheets;
            readonly XElement[] links;
            readonly string[] strings;
            static string Text(XElement c) { return string.Concat(c.Descendants(X+"t").Where(t=>t.Parent?.Name!=X+"rPh").Select(t=>t.Value)); }
            XDocument Read(string path)
            {
                var part=archive.GetEntry(path);
                if(part==null || part.Length>8388608) throw new InvalidDataException("Excel 部品が不足または過大です。"+path);
                using(var stream=part.Open())
                using(var xml=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=8388608}))
                    return XDocument.Load(xml);
            }
            public Workbook(ZipArchive zip)
            {
                archive=zip;
                sheets=Read("xl/workbook.xml").Descendants(X+"sheet").ToArray();
                links=Read("xl/_rels/workbook.xml.rels").Descendants().Where(x=>x.Name.LocalName=="Relationship").ToArray();
                strings=zip.GetEntry("xl/sharedStrings.xml")==null ? new string[0] :
                    Read("xl/sharedStrings.xml").Descendants(X+"si").Select(Text).ToArray();
            }
            public bool Has(string name) { return sheets.Any(s=>s.Attribute("name")?.Value==name); }
            public List<Row> Rows(string name,string columns)
            {
                if (!Has(name)) throw new FormatException(name+" シートがありません。");
                var sheet=sheets.Single(s=>s.Attribute("name")?.Value==name);
                string id=sheet.Attributes().Single(a=>a.Name.LocalName=="id").Value;
                string target=links.Single(e=>e.Attribute("Id")?.Value==id).Attribute("Target")?.Value??"";
                string path=target.StartsWith("/",StringComparison.Ordinal)?target.Substring(1):"xl/"+target;
                if (!path.StartsWith("xl/worksheets/",StringComparison.Ordinal) || path.Contains("..")) throw new InvalidDataException(name);
                var headers=columns.Split(' ');
                var rows=new SortedDictionary<int,Row>();
                foreach(var cell in Read(path).Descendants(X+"sheetData").Elements(X+"row").Elements(X+"c"))
                {
                    string address=cell.Attribute("r")?.Value??"";
                    int n;
                    if(address.Length<2 || !int.TryParse(address.Substring(1),out n) || n<6) continue;
                    int col=address[0]-'A';
                    if(col<0 || col>=headers.Length) continue;
                    string type=cell.Attribute("t")?.Value??"n";
                    if(cell.Element(X+"f")!=null || !new[]{"s","inlineStr","n","str"}.Contains(type))
                        throw new FormatException(name+"!"+address+" 固定値が必要です。");
                    string raw=cell.Element(X+"v")?.Value??"";
                    int i;
                    if(type=="s")
                    {
                        if(!int.TryParse(raw,out i) || i<0 || i>=strings.Length) throw new FormatException(name+"!"+address);
                        raw=strings[i];
                    }
                    if(type=="inlineStr") raw=Text(cell);
                    if(string.IsNullOrWhiteSpace(raw)) continue;
                    if(!rows.ContainsKey(n)) rows.Add(n,new Row(n,headers.Length));
                    if(rows[n][col]!="") throw new FormatException(name+"!"+address+" 重複セル");
                    rows[n][col]=raw.Trim();
                }
                for(int i=0;i<headers.Length;i++)
                    if(!rows.ContainsKey(6) || rows[6][i]!=headers[i]) throw new FormatException(name+"!"+(char)('A'+i)+"6 "+headers[i]+" が必要です。");
                return rows.Values.Skip(1).ToList();
            }
        }
    }
}


