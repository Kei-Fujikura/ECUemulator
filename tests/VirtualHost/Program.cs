using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json.Nodes;

// Standalone host. No reference to simulator assemblies.
var port = args.Length>0 ? int.Parse(args[0]) : 51000;
using var http = new HttpClient { BaseAddress = new($"http://127.0.0.1:{port}/api/v1/"), Timeout=TimeSpan.FromSeconds(5) };
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
var ct = timeout.Token;
static void Check(bool ok,string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("OK  "+name);
}
async Task<JsonNode> Post(object q)
{
    using var r=await http.PostAsJsonAsync("exchange",q,ct);
    var text=await r.Content.ReadAsStringAsync(ct);
    if (!r.IsSuccessStatusCode) throw new Exception(text);
    return JsonNode.Parse(text)!;
}

Console.WriteLine(await http.GetStringAsync("channels",ct));
var ports=await http.GetFromJsonAsync<JsonArray>("ports",ct);
async Task Set(string name,decimal voltage,string state)
{
    using var r=await http.PutAsJsonAsync("ports/"+name,new {voltage},ct);
    var view=await r.Content.ReadFromJsonAsync<JsonNode>(ct);
    Check(view?["state"]?.ToString()==state,state);
}
object ReadCan() => new {requestId="read",channel="CAN1",type="can.tx",id="0x320",data=""};
if (ports!.Count>0)
{
    using var reset=await http.PostAsync("ecu/reset",null,ct);
    reset.EnsureSuccessStatusCode();
    Check((await Post(ReadCan()))["frames"]!.AsArray().Count==0,"Off / Silent");
    await Set("BATT",12.5m,"Standby");
    var rejected=await Post(new {requestId="w",channel="CAN1",type="can.tx",id="0x321",data="2A"});
    Check(rejected["frames"]![0]!["data"]!.ToString().StartsWith("01"),"Standby / Reject");
    await Set("ACC",12,"Active");
}

using var ws=new ClientWebSocket();
await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws/v1"),ct);
async Task<JsonNode> Send(object request)
{
    var data=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(request);
    await ws.SendAsync(data,WebSocketMessageType.Text,true,ct);
    using var stream=new MemoryStream();
    var buf=new byte[1024];
    WebSocketReceiveResult r;
    do
    {
        r=await ws.ReceiveAsync(new ArraySegment<byte>(buf),ct);
        if (r.MessageType!=WebSocketMessageType.Text) throw new IOException("socket closed");
        stream.Write(buf,0,r.Count);
    } while (!r.EndOfMessage);
    return JsonNode.Parse(stream.ToArray())!;
}
var partial=await Send(new {requestId="a",channel="UART1",type="uart.tx",data="53455420"});
Check((bool)partial["pending"]!,"UART partial");
var answer=await Send(new {requestId="b",channel="UART1",type="uart.tx",data="34320D0A4745540D0A"});
Check((string?)answer["frames"]![1]!["data"]=="4C4556454C3D34320D0A","UART SET 42 + GET");
Check((string?)(await Post(ReadCan()))["frames"]![0]!["data"]=="002A","CAN read 42");
var ip=await Send(new {requestId="c",channel="ETH1",type="someip.request",serviceId="0x1234",instanceId="0x0001",methodId="0x0001"});
Check((string?)ip["frames"]![0]!["payload"]=="2A","SOME/IP read 42");
var raw=await Post(new {requestId="d",channel="ETH1",type="someip.raw",data="12340002000000091234000A010100004B"});
Check((string?)raw["frames"]![0]!["data"]=="12340002000000091234000A010180004B","SOME/IP raw 75");
var bad=await Send(new {requestId="e",channel="CAN1",type="can.tx",id="0x321",data="FF"});
Check(bad["error"]!=null,"Invalid value");
var fd=await Send(new {requestId="f",channel="CAN2",type="can.tx",id="0x320",fd=true});
Check((string?)fd["frames"]![0]!["data"]=="004B","CAN FD read 75");
var binary=await Send(new {requestId="g",channel="UART2",type="uart.tx",data="AA55010003"});
Check((string?)binary["frames"]![0]!["data"]=="55AA814B03","UART binary 75");
var fragment = new {requestId="split",channel="UART1",type="uart.tx",data="4745"};
await Send(fragment);
var end = new {requestId="end",channel="UART1",type="uart.tx",data="540D0A"};
Check((await Post(end))["frames"]![0]!["data"]==null,"REST isolated");
Check((string?)(await Send(end))["frames"]![0]!["data"]=="4C4556454C3D37350D0A","WebSocket isolated");
await Send(fragment);
using var resetEnd=await http.PostAsync("ecu/reset",null,ct);
resetEnd.EnsureSuccessStatusCode();
Check((await Send(end))["frames"]![0]!["data"]==null,"Reset discards partial UART");
using var invalid=await http.PostAsJsonAsync("exchange",new {requestId="bad",channel="CAN999",type="can.tx"},ct);
Check((int)invalid.StatusCode==400,"Invalid channel");
await ws.CloseAsync(WebSocketCloseStatus.NormalClosure,"done",ct);

