using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ecu.Uart;
using LevelExample;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Ecu.Simulator;

internal record LogicalChannel(string Name, string Type, string? Profile);
internal record BusSettings(int Port, bool Udp, LogicalChannel[] Channels);
internal record Request(string RequestId, string Channel, string Type, string? Data,
    string? Id, string? ServiceId, string? InstanceId, string? MethodId, string? Payload,
    bool Extended = false, bool Fd = false, int Version = 1);

internal sealed class VirtualBus(DummyEcu ecu, BusSettings settings)
{
    internal volatile UartTrace? Trace;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict
    };
    public static BusSettings Load()
    {
        var file = Path.Combine(AppContext.BaseDirectory,"channels.json");
        var s = JsonSerializer.Deserialize<BusSettings>(File.ReadAllText(file),Json);
        if (s is not { Port: > 0 and <= 65535, Channels.Length: > 0 })
            throw new FormatException("channels.json の port または channels が不正です。");
        var names = new HashSet<string>();
        foreach (var c in s.Channels)
            if (c == null || string.IsNullOrWhiteSpace(c.Name) || !names.Add(c.Name) ||
                c.Type is not ("UART" or "SOMEIP" or "CAN" or "CANFD") ||
                (c.Type == "UART") != !string.IsNullOrWhiteSpace(c.Profile))
                throw new FormatException("channels.json の名前・種類・UART 設定を確認してください。");
        return s;
    }

    readonly Dictionary<string, Profile> profiles = settings.Channels.Where(c=>c.Type=="UART")
        .ToDictionary(c=>c.Name,c=>Profile.Load(Path.Combine(AppContext.BaseDirectory,c.Profile!)));

    public LogicalChannel[] Channels
    {
        get
        {
            lock (ecu.Model.Sync)
                return ecu.Model.Product is { } p
                    ? settings.Channels.Where(c=>c.Type!="UART").Concat(p.Profiles.Keys.Select(n=>new LogicalChannel(n,"UART","Excel"))).ToArray()
                    : settings.Channels;
        }
    }

    static ushort Id(string? value)
    {
        if (value == null || !value.StartsWith("0x") || value.Length is < 3 or > 6 ||
            !ushort.TryParse(value.AsSpan(2),System.Globalization.NumberStyles.AllowHexSpecifier,null,out var id))
            throw new FormatException("ID は 0x 付きの16進数で指定してください。");
        return id;
    }

    public sealed class Session
    {
        internal readonly Dictionary<string,Receiver> Streams = new();
        internal int Generation;
        internal readonly HashSet<string> Subscriptions=new();
    }

    public object Exchange(Request q, Session? session,out int delay)
    {
        var trace = q.Type == "uart.tx" ? Trace : null;
        try { return Process(q,session,out delay,trace); }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            trace?.Add(q.Channel is {Length:<=128} ? q.Channel : "",session==null?"HTTP":"WS",q.RequestId is {Length:<=128} ? q.RequestId : "",
                "入力エラー",[],ex.Message);
            throw;
        }
    }

    object Process(Request q, Session? session,out int delay,UartTrace? trace)
    {
        delay=0;
        if (q.Version != 1 || string.IsNullOrWhiteSpace(q.RequestId) || q.RequestId.Length > 128)
            throw new FormatException("version 1、requestId は1～128文字です。");
        var c = Channels.FirstOrDefault(c=>c.Name==q.Channel)
            ?? throw new FormatException("未定義のチャンネルです。");
        List<object> frames = [];
        bool pending = false;
        var bytes = Profile.Bytes(q.Data ?? "");
        switch (c.Type,q.Type)
        {
            case ("CAN","can.subscribe" or "can.unsubscribe"):
            case ("UART","uart.subscribe" or "uart.unsubscribe"):
                if (session==null) throw new FormatException("購読には WebSocket が必要です。");
                if (q.Type is "uart.subscribe" or "can.subscribe") session.Subscriptions.Add(c.Name);
                else session.Subscriptions.Remove(c.Name);
                return new { version=1,q.RequestId,q.Channel,type=q.Type,subscribed=session.Subscriptions.Contains(c.Name) };
            case ("UART","uart.tx"):
                if (bytes.Length == 0) throw new FormatException("UART data が空です。");
                if (session != null && session.Generation != ecu.Model.Generation)
                {
                    session.Streams.Clear();
                    session.Generation = ecu.Model.Generation;
                }
                var streams = session?.Streams ?? new();
                if (!streams.TryGetValue(c.Name,out var rx))
                    streams[c.Name] = rx = new Receiver(ecu.Model.Product?.Profiles[c.Name] ?? profiles[c.Name],
                        (trigger,input)=>ecu.Model.VirtualUart(c.Name,trigger,input),
                        (trigger,fields)=>ecu.Model.VirtualUart(c.Name,trigger,null,fields));
                var source=session==null?"HTTP":"WS";
                trace?.Add(c.Name,source,q.RequestId,"要求",bytes,"ホスト → ECU");
                foreach (var r in rx.Feed(bytes,Environment.TickCount64))
                {
                    if (r.Response!=null) delay=ecu.Model.Product?.Profiles[c.Name].Wire.ReplyDelayMs ?? 0;
                    trace?.Add(c.Name,source,q.RequestId,r.Response==null?"無応答":"応答",r.Response??[],r.Detail);
                    frames.Add(new { type="uart.rx", data=r.Response == null ? null : Convert.ToHexString(r.Response), detail=r.Detail });
                }
                pending = rx.Pending;
                if(pending || frames.Count==0)
                    trace?.Add(c.Name,source,q.RequestId,pending?"未完":"破棄",[],
                        !pending ? "ヘッダ不一致。受信可能なフレームなし" :
                        session==null ? "HTTP では分割不可。終端・長さを確認" : "続きの受信待ち。終端・長さを確認");
                break;
            case ("CAN" or "CANFD","can.tx"):
                if (q.Extended || q.Fd != (c.Type=="CANFD"))
                    throw new FormatException("標準IDのみ。fd はチャンネル種別に合わせてください。");
                var result = ecu.Model.Can(c.Name,Id(q.Id),bytes,q.Fd);
                if (result is { } f)
                    frames.Add(new { type="can.rx", id=$"0x{f.Id:X3}", q.Fd, q.Extended, data=Convert.ToHexString(f.Data) });
                break;
            case ("SOMEIP","someip.raw"):
                if (bytes.Length < 16 || ReadUInt32BigEndian(bytes.AsSpan(4)) != bytes.Length-8)
                    throw new FormatException("SOME/IP ヘッダまたは Length を確認してください。");
                if (ecu.Process(bytes) is { } raw)
                    frames.Add(new { type="someip.raw.rx", data=Convert.ToHexString(raw) });
                break;
            case ("SOMEIP","someip.request"):
                if (Id(q.ServiceId)!=0x1234 || Id(q.InstanceId)!=1)
                    throw new FormatException("Service 0x1234 / Instance 0x0001 のみ対応します。");
                var method = Id(q.MethodId);
                var body = Profile.Bytes(q.Payload ?? "");
                if (method==3 && body.Length!=1) throw new FormatException("Heartbeat は1バイトです。");
                byte[] request = [..Convert.FromHexString("12340000000000080001000101010000"),..body];
                WriteUInt16BigEndian(request.AsSpan(2),method);
                WriteUInt32BigEndian(request.AsSpan(4),(uint)body.Length+8);
                if (method==3) request[14]=1;
                if (ecu.Process(request) is { } reply)
                    frames.Add(new { type="someip.response", q.ServiceId,q.InstanceId,q.MethodId,
                        returnCode=$"0x{reply[15]:X2}", payload=Convert.ToHexString(reply[16..]) });
                break;
            default: throw new FormatException("type とチャンネルの組み合わせが不正です。");
        }
        return new { version=1,q.RequestId,q.Channel,pending,frames };
    }
}




