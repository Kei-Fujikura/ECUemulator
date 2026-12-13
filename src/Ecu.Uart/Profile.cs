using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ecu.StateMachine;

namespace Ecu.Uart;

public sealed record Command(string Request, string Event, string Reply, string? Reject = null,
    string? TxHeaderHex = null, string? TxTerminatorHex = null);

public sealed record Settings(string Name, int BaudRate, Command[] Rules, int DataBits = 8,
    Parity Parity = Parity.None, StopBits StopBits = StopBits.One, string Encoding = "ASCII",
    string RxHeaderHex = "", string RxTerminatorHex = "", int? RxBodyBytes = null,
    string TxHeaderHex = "", string TxTerminatorHex = "", int InterByteTimeoutMs = 500,
    int MaxBodyBytes = 4096);

public sealed record Exchange(byte[] Request, byte[]? Response, string Detail);

public sealed class Profile
{
    readonly Encoding encoding;
    readonly List<MatchRule> rules = [];
    readonly Settings config;
    readonly IReadOnlyDictionary<string,BinaryLayout>? layouts;
    public UartWire Wire { get; }
    readonly Func<string,string>? resolver;
    internal byte[] Header { get; }
    internal byte[] Tail { get; }
    internal int? Fixed => config.RxBodyBytes;
    internal int Limit => config.MaxBodyBytes;
    public int TimeoutMs => config.InterByteTimeoutMs;
    public string Name => config.Name;
    public string Summary => $"{Name}    {config.BaudRate} bps   {config.DataBits} / {config.Parity} / {config.StopBits}    {encoding.WebName}";
    public IReadOnlyList<string> Commands => rules.Select(r => r.Command.Request).ToArray();
    public string Framing => $"受信   {Hex(Header)}  +  {(Fixed is int n ? $"{n} byte" : "可変長")}  +  {Hex(Tail)}";
    internal SerialPort CreatePort(string port) => new(port, config.BaudRate, config.Parity, config.DataBits, config.StopBits)
        { ReadTimeout = Math.Min(50, TimeoutMs), WriteTimeout = 1500, Handshake = Handshake.None };

    public static Profile Load(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        void Check(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
                foreach (var child in element.EnumerateArray()) Check(child);
            if (element.ValueKind != JsonValueKind.Object) return;
            var keys = new HashSet<string>();
            foreach (var p in element.EnumerateObject())
            {
                if (!keys.Add(p.Name)) throw new FormatException($"重複した項目 {p.Name}");
                Check(p.Value);
            }
        }
        Check(doc.RootElement);
        var options = new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues:false));
        return new(doc.RootElement.Deserialize<Settings>(options) ?? throw new FormatException("設定が空です。"));
    }

    public Profile(Settings settings, Func<string,string>? resolve = null,UartWire? wire=null,IReadOnlyDictionary<string,BinaryLayout>? structures=null)
    {
        config = settings;
        layouts=structures;
        Wire=wire ?? new();
        resolver=resolve;
        if (Wire.ReplyDelayMs is <0 or >60000 || !Enum.IsDefined(Wire.Length) || !Enum.IsDefined(Wire.Check)
            || Wire.Prefix>0 && Fixed!=null || Wire.Suffix>0 && Wire.Prefix==0 && Fixed==null)
            throw new FormatException("長さ欄と固定長は併用できません。検査値には長さ欄か固定長が必要です。遅延は 0～60000 ms。");
        if (string.IsNullOrWhiteSpace(Name) || settings.BaudRate <= 0 || settings.DataBits is < 5 or > 8 ||
            !Enum.IsDefined(settings.Parity) || !Enum.IsDefined(settings.StopBits) || settings.StopBits == StopBits.None ||
            settings.Rules is not { Length: > 0 } || Limit is < 1 or > 65535 || TimeoutMs is < 10 or > 60000)
            throw new FormatException("通信条件・Rules・最大長 (1～65535)・タイムアウト (10～60000 ms) を確認してください。");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        encoding = Encoding.GetEncoding(settings.Encoding, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (encoding.CodePage is not (20127 or 65001 or 932))
            throw new FormatException("Encoding は ASCII、UTF-8、shift_jis のいずれかです。");
        Header = Bytes(settings.RxHeaderHex);
        Tail = Bytes(settings.RxTerminatorHex);
        if (Header.Length > 128 || Tail.Length > 128 || Fixed is <= 0 || Fixed > Limit || Fixed == null && Wire.Prefix==0 && Tail.Length == 0)
            throw new FormatException("受信は終端または固定本文長が必要です。ヘッダ・終端は最大 128 byte です。");
        foreach (var command in settings.Rules)
        {
            if (command == null || string.IsNullOrWhiteSpace(command.Event) || command.Request == null || command.Reply == null)
                throw new FormatException("Request、Event、Reply は必須です。");
            var request = new Pattern(command.Request,encoding,false,null,layouts);
            if(request.Layout!=null && (Wire.Prefix==0 && Fixed==null ||
                Fixed!=null && request.Max!=request.Min || request.Max>Limit))
                throw new FormatException("構造の受信には長さ欄、または一致する固定長が必要です。");
            if (command.Event == "Write" && !request.Variable || command.Event == "Read" && request.Variable)
                throw new FormatException("Write の要求には {value} が必要です。Read には指定できません。");
            if (Fixed is int length && (request.Min > length || request.Max < length) || request.Min > Limit || Wire.Length==SizeField.U8 && request.Max>255)
                throw new FormatException($"{command.Request} の長さが受信設定と一致しません。");
            var entry = new MatchRule(command, request, new(command.Reply,encoding,true,resolve,layouts),
                command.Reject == null ? null : new(command.Reject,encoding,true,resolve,layouts),
                Bytes(command.TxHeaderHex ?? config.TxHeaderHex), Bytes(command.TxTerminatorHex ?? config.TxTerminatorHex));
            if(Wire.Length==SizeField.U8 && (entry.Reply.Max>255 || entry.Reject?.Max>255))
                throw new FormatException("応答が U8 の長さを超えます。");
            if (rules.Any(r => r.Request.SameAs(request))) throw new FormatException($"要求が重複しています。{command.Request}");
            rules.Add(entry);
        }
    }

    public static string Hex(byte[] bytes) => bytes.Length == 0 ? "なし" : Convert.ToHexString(bytes);
    public static byte[] Bytes(string text) =>
        Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
    public string Display(byte[] bytes)
    {
        string hex = Hex(bytes);
        try
        {
            var text = encoding.GetString(bytes);
            return text.All(c => !char.IsControl(c) || c is '\r' or '\n' or '\t')
                ? $"{hex}   {text.Replace("\r","<CR>").Replace("\n","<LF>")}" : hex;
        }
        catch (DecoderFallbackException) { return hex; }
    }
    public byte[] Example(int index, int value)
    {
        var body = rules[index].Request.Render(value,"");
        return Wire.Frame(Header,body,Tail);
    }

    internal Func<int,string,byte[]> Notification(string spec)
    {
        var pattern=new Pattern(spec,encoding,true,resolver,layouts);
        var header=Bytes(config.TxHeaderHex);
        var tail=Bytes(config.TxTerminatorHex);
        return (value,state)=>Wire.Frame(header,pattern.Render(value,state),tail);
    }

    internal Exchange Handle(byte[] frame, Func<string,int?,Transition> dispatch,Func<string,FieldValues,Transition>? structured)
    {
        var body=frame.AsSpan(Header.Length+Wire.Prefix,frame.Length-Header.Length-Tail.Length-Wire.Prefix-Wire.Suffix);
        if (Wire.Suffix>0 && !frame.AsSpan(frame.Length-Tail.Length-Wire.Suffix,Wire.Suffix).SequenceEqual(Wire.Digest(body)))
            return new(frame,null,"検査値不一致 "+Wire.Check);
        MatchRule? matched = null;
        int? input = null;
        foreach (var r in rules)
        {
            if (!r.Request.Matches(body, out var parsed)) continue;
            if (matched != null) return new(frame,null,"複数の要求定義に一致。未実行");
            matched = r;
            input = parsed;
        }
        if (matched == null) return new(frame,null,"未定義の要求");
        var command = matched.Command;
        if (command.Event == "Write" && input is not (>= 0 and <= 100)) return new(frame,null,"Write は 0～100 のみ");
        var fields = matched.Request.Layout==null ? null : matched.Request.Decode(body);
        var t = fields==null ? dispatch(command.Event,input) :
            (structured??throw new InvalidOperationException("構造データの受信先がありません。"))(
                command.Event,fields);
        var response = t.Output switch { Output.Reply => matched.Reply, Output.Reject => matched.Reject, _ => null };
        string reason = $"{command.Event}   {t.Before.State} → {t.After.State}   {t.Output}" +
            (t.Row is > 0 ? $"   状態遷移!{t.Row}" : "");
        if (fields?.Error is string issue) reason += "   " + issue;
        if (response == null) return new(frame,null,reason);
        try
        {
            byte[] reply = Wire.Frame(matched.Header,response.Render(t.After.Value,t.After.State),matched.Tail);
            return new(frame,reply.Length == 0 ? null : reply,reason);
        }
        catch (Exception ex) when (ex is EncoderFallbackException or OverflowException)
        { return new(frame,null,reason + "  応答変換失敗 " + ex.Message); }
    }

    sealed record MatchRule(Command Command, Pattern Request, Pattern Reply, Pattern? Reject, byte[] Header, byte[] Tail);

    sealed class Pattern
    {
        readonly Encoding enc;
        readonly bool text;
        readonly string template;
        readonly byte[] left, right;
        public bool Variable { get; }
        public BinaryLayout? Layout { get; }
        public FieldValues Decode(ReadOnlySpan<byte> body)=>Layout!.Decode(body[left.Length..]);
        public int Min => left.Length + right.Length + (Layout?.Min ?? (Variable ? 1 : 0));
        public int Max => Layout!=null ? left.Length+Layout.Max : Min + (Variable && text ? 2 : 0);
        readonly Func<string,string>? resolve;
        static readonly System.Text.RegularExpressions.Regex Token = new(@"\{([A-Za-z_][A-Za-z_0-9]*)\}");
        public Pattern(string spec, Encoding encoding, bool response, Func<string,string>? resolver=null,IReadOnlyDictionary<string,BinaryLayout>? structures=null)
        {
            enc = encoding;
            resolve = resolver;
            if(spec.StartsWith("struct:",StringComparison.Ordinal))
            {
                var parts2=spec[7..].Split('/',StringSplitOptions.TrimEntries);
                if(parts2.Length!=2 || structures==null || !structures.TryGetValue(parts2[1],out var layout))
                    throw new FormatException($"未定義の構造または指定不正 {spec}");
                if(!response && !layout.Writable) throw new FormatException($"受信構造に ROM は使用できません。{spec}");
                Layout=layout;
                left=Bytes(parts2[0]);
                if(left.Length==0) throw new FormatException("構造のコマンドコードが必要です。");
                template=spec;
                right=[];
                return;
            }
            text = spec.StartsWith("text:",StringComparison.Ordinal);
            if (!text && !spec.StartsWith("hex:",StringComparison.Ordinal)) throw new FormatException($"text: または hex: が必要です。{spec}");
            template = spec[(text ? 5 : 4)..];
            var parts = template.Split("{value}");
            Variable = parts.Length == 2;
            var remaining = template.Replace("{value}", "");
            if (response && text) remaining = remaining.Replace("{state}", "");
            if (response && text && resolve != null)
                remaining = Token.Replace(remaining, m => { enc.GetBytes(resolve(m.Groups[1].Value)); return ""; });
            if (parts.Length > 2 || remaining.Contains('{') || remaining.Contains('}'))
                throw new FormatException($"置換記号が不正です。{spec}");
            left = text ? enc.GetBytes(parts[0]) : Bytes(parts[0]);
            right = Variable ? text ? enc.GetBytes(parts[1]) : Bytes(parts[1]) : [];
        }

        public bool SameAs(Pattern p) => (Layout!=null && p.left.AsSpan().StartsWith(left)) ||
            (p.Layout!=null && left.AsSpan().StartsWith(p.left)) ||
            Variable == p.Variable && (text == p.text || !Variable) &&
            left.SequenceEqual(p.left) && right.SequenceEqual(p.right);

        public bool Matches(ReadOnlySpan<byte> body, out int? input)
        {
            input = null;
            if (Layout!=null) return body.StartsWith(left);
            if (body.Length < Min || body.Length > Max || !body.StartsWith(left) || !body.EndsWith(right)) return false;
            if (!Variable) return true;
            var middle = body.Slice(left.Length,body.Length-left.Length-right.Length);
            if (!text) { input = middle[0]; return true; }
            foreach (byte digit in middle) if (digit is < 48 or > 57) return false;
            if (!int.TryParse(middle,NumberStyles.None,CultureInfo.InvariantCulture,out int value)) return false;
            input = value;
            return true;
        }

        public byte[] Render(int value, string state) => Layout!=null ? [..left,..Layout.Encode()] : text
            ? enc.GetBytes(Token.Replace(template,m=>m.Groups[1].Value switch
            {
                "value" => value.ToString(CultureInfo.InvariantCulture),
                "state" => state,
                var name => resolve!(name)
            }))
            : Variable ? [..left,checked((byte)value),..right] : left;
    }
}




