using System.IO;
using System.Threading.Channels;
using Ecu.Uart;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ecu.Simulator;

internal sealed class VirtualServer : IAsyncDisposable
{
    const int Limit = 262144;
    readonly WebApplication app;
    readonly DummyEcu ecu;
    readonly VirtualBus bus;
    internal UartTrace? Trace { set => bus.Trace=value; }
    int clients;
    public string Url { get; }
    public int Clients => Volatile.Read(ref clients);
    public volatile string Last = "要求待ち";

    public VirtualServer(DummyEcu ecu, BusSettings settings)
    {
        this.ecu = ecu;
        ecu.Model.ClassicChannels=settings.Channels.Where(c=>c.Type=="CAN").Select(c=>c.Name).ToArray();
        ecu.Model.CanRules?.ValidateChannels(ecu.Model.ClassicChannels);
        ecu.Model.NonUartChannels=settings.Channels.Where(c=>c.Type!="UART").Select(c=>c.Name).ToArray();
        if (ecu.Model.Product?.Profiles.Keys.Intersect(ecu.Model.NonUartChannels).Any()==true)
            throw new FormatException("チャンネル名が重複しています。");
        bus = new(ecu,settings);
        ecu.Model.Published+=TraceNotice;
        Url = $"http://127.0.0.1:{settings.Port}";
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath=AppContext.BaseDirectory });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o=>{
            o.Listen(IPAddress.Loopback,settings.Port);
            o.Limits.MaxRequestBodySize=Limit;
        });
        builder.Services.ConfigureHttpJsonOptions(o=>o.SerializerOptions.UnmappedMemberHandling =
            System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow);
        app = builder.Build();
        app.Use(async (ctx,next)=>{
            var host = ctx.Request.Host;
            if (host.Port!=settings.Port || host.Host is not ("localhost" or "127.0.0.1") ||
                (ctx.Request.Headers.TryGetValue("Origin",out var origin) && origin.ToString()!="http://"+host))
            { ctx.Response.StatusCode=403; return; }
            try { await next(); }
            catch (Exception e) when (Invalid(e))
            {
                ctx.Response.StatusCode=400;
                await ctx.Response.WriteAsJsonAsync(new { error=e.Message });
            }
        });
        app.UseWebSockets();
        app.MapGet("/",()=>Results.File(Path.Combine(AppContext.BaseDirectory,"Virtual","Console.html"),"text/html; charset=utf-8"));
        var api=app.MapGroup("/api/v1");
        api.MapGet("/channels",()=>new {bus.Channels});
        api.MapGet("/status",()=>new {version=1,clients=Clients,last=Last});
        api.MapGet("/ecu",()=>ecu.Model.View.State);
        api.MapGet("/machines",()=>ecu.Model.Machines);
        api.MapGet("/actions",()=>ecu.Model.ActionStatus);
        api.MapGet("/uart/examples",()=>{
            lock (ecu.Model.Sync)
            {
                if (ecu.Model.Product==null) return Results.Json(Array.Empty<object>());
                return Results.Json(ecu.Model.Product.Profiles.SelectMany(p=>p.Value.Commands.Select((request,i)=>
                    new {channel=p.Key,request,data=Convert.ToHexString(p.Value.Example(i,1))})).ToArray());
            }
        });
        api.MapGet("/timers",()=>new { timers=ecu.Model.Timers, issue=ecu.Model.Issue });
        api.MapGet("/variables",()=>ecu.Model.Variables);
        api.MapGet("/ports",()=>ecu.Model.Ports);
        api.MapPost("/ecu/reset",()=>{
            lock (ecu.Model.Sync) { ecu.Model.Reset(); return ecu.Model.View.State; }
        });
        api.MapPut("/ports/{name}",(string name,Voltage input)=>{
            lock (ecu.Model.Sync)
            {
                ecu.Model.Voltage(name,input.VoltageValue ?? throw new FormatException("voltage が必要です。"));
                return ecu.Model.View.State;
            }
        });
        api.MapPost("/exchange",(Request q,CancellationToken token)=>Dispatch(q,null,token));
        app.MapGet("/ws/v1",Socket);
    }

    record Voltage([property:System.Text.Json.Serialization.JsonPropertyName("voltage")]decimal? VoltageValue);
    static bool Invalid(Exception e) => e is FormatException or ArgumentException or InvalidOperationException or JsonException;
    async Task<object> Dispatch(Request q,VirtualBus.Session? session,CancellationToken token)
    {
        object result;
        int delay;
        lock (ecu.Model.Sync)
        {
            result=bus.Exchange(q,session,out delay);
            Last=$"{q.Channel}   {q.Type}   {q.RequestId}";
        }
        if (delay>0) await Task.Delay(delay,token);
        return result;
    }
    async Task Socket(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode=400; return; }
        using var socket=await context.WebSockets.AcceptWebSocketAsync();
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted,app.Lifetime.ApplicationStopping);
        var token=stop.Token;
        var session=new VirtualBus.Session();
        var buffer=new byte[Limit];
        // Only the writer calls SendAsync. Never wait for a slow client on the ECU clock thread.
        var output=Channel.CreateBounded<object>(new BoundedChannelOptions(128){SingleReader=true});
        async Task WriteLoop()
        {
            try
            {
                await foreach (var item in output.Reader.ReadAllAsync(token))
                    await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(item,VirtualBus.Json),
                        WebSocketMessageType.Text,true,token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException)
            { await stop.CancelAsync(); }
        }
        long sequence=0;
        void Notify(UartNotice n)
        {
            if (session.Subscriptions.Contains(n.Channel) && !output.Writer.TryWrite(new {
                version=1,type="uart.notify",channel=n.Channel,source=n.Event,
                sequence=++sequence,data=Convert.ToHexString(n.Data) }))
                _=stop.CancelAsync();
        }
        void NotifyCan(CanNotice n)
        {
            if(session.Subscriptions.Contains(n.Channel) && !output.Writer.TryWrite(new {
                version=1,type="can.notify",channel=n.Channel,source=n.Event,id=$"0x{n.Id:X3}",
                sequence=++sequence,data=Convert.ToHexString(n.Data),fd=false,extended=false }))
                _=stop.CancelAsync();
        }
        var writer=WriteLoop();
        lock (ecu.Model.Sync) { ecu.Model.Published+=Notify; ecu.Model.CanPublished+=NotifyCan; }
        var close=WebSocketCloseStatus.NormalClosure;
        Interlocked.Increment(ref clients);
        try
        {
            while (!token.IsCancellationRequested)
            {
                int length=0;
                ValueWebSocketReceiveResult r;
                do
                {
                    if (length==Limit) { close=WebSocketCloseStatus.MessageTooBig; return; }
                    r=await socket.ReceiveAsync(buffer.AsMemory(length),token);
                    if (r.MessageType!=WebSocketMessageType.Text)
                    {
                        if(r.MessageType!=WebSocketMessageType.Close) close=WebSocketCloseStatus.InvalidMessageType;
                        return;
                    }
                    length+=r.Count;
                } while (!r.EndOfMessage);
                object response;
                Request? q=null;
                try
                {
                    q=JsonSerializer.Deserialize<Request>(buffer.AsSpan(0,length),VirtualBus.Json)
                        ?? throw new FormatException("JSON object が必要です。");
                    response=await Dispatch(q,session,token);
                }
                catch (Exception e) when (Invalid(e))
                { response=new {requestId=q?.RequestId,error=e.Message}; }
                await output.Writer.WriteAsync(response,token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException) { }
        finally
        {
            lock (ecu.Model.Sync) { ecu.Model.Published-=Notify; ecu.Model.CanPublished-=NotifyCan; }
            Interlocked.Decrement(ref clients);
            output.Writer.TryComplete();
            stop.CancelAfter(1500);
            await writer;
            if (!token.IsCancellationRequested && socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try { await socket.CloseOutputAsync(close,"",token); }
                catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException) { }
            }
        }
    }
    void TraceNotice(UartNotice notice) =>
        bus.Trace?.Add(notice.Channel,"ECU","","通知",notice.Data,notice.Event);
    public Task StartAsync() => app.StartAsync();
    public async ValueTask DisposeAsync()
    {
        ecu.Model.Published-=TraceNotice;
        try { await app.StopAsync(); }
        finally { await app.DisposeAsync(); }
    }
}





