#nullable enable
using System;
using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace UartHost;

public sealed record UartMessage(string Channel,string Source,long Sequence,byte[] Data);

/// <summary>One receive loop per WebSocket. Recreate and subscribe again after transport loss.</summary>
public sealed class StreamingUartClient : IAsyncDisposable
{
    readonly ClientWebSocket socket=new();
    readonly CancellationTokenSource stop=new();
    readonly SemaphoreSlim gate=new(1,1);
    readonly Channel<UartMessage> notices=Channel.CreateBounded<UartMessage>(256);
    readonly Channel<JsonElement> replies=Channel.CreateBounded<JsonElement>(1);
    Task reader=Task.CompletedTask;

    public ChannelReader<UartMessage> Notifications=>notices.Reader;

    public async Task ConnectAsync(int port=51000,CancellationToken token=default)
    {
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws/v1"),token).ConfigureAwait(false);
        reader=ReadLoop();
    }

    async Task ReadLoop()
    {
        Exception? failure=null;
        try
        {
            var buffer=new byte[4096];
            long last=0;
            while (!stop.IsCancellationRequested)
            {
                using var stream=new MemoryStream();
                ValueWebSocketReceiveResult r;
                do
                {
                    r=await socket.ReceiveAsync(buffer.AsMemory(),stop.Token).ConfigureAwait(false);
                    if (r.MessageType!=WebSocketMessageType.Text) throw new IOException("WebSocket closed");
                    if (stream.Length+r.Count>1048576) throw new InvalidDataException("Message too large");
                    stream.Write(buffer,0,r.Count);
                } while(!r.EndOfMessage);
                using var doc=JsonDocument.Parse(stream.ToArray());
                var item=doc.RootElement;
                if (item.TryGetProperty("type",out var type) && type.GetString()=="uart.notify")
                {
                    var message=new UartMessage(item.GetProperty("channel").GetString()!,
                        item.GetProperty("source").GetString()!,item.GetProperty("sequence").GetInt64(),
                        Convert.FromHexString(item.GetProperty("data").GetString()!));
                    if (message.Sequence!=++last || !notices.Writer.TryWrite(message))
                        throw new IOException("UART notification lost or receiver too slow");
                }
                else if (!replies.Writer.TryWrite(item.Clone())) throw new InvalidDataException("Unexpected reply");
            }
        }
        catch(Exception e) { if (!stop.IsCancellationRequested) failure=e; }
        finally
        {
            replies.Writer.TryComplete(failure);
            notices.Writer.TryComplete(failure);
            if (failure!=null) socket.Abort();
        }
    }

    async Task<JsonElement> Call(string type,string channel,string? data,CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string requestId=Guid.NewGuid().ToString("N");
            var packet=JsonSerializer.SerializeToUtf8Bytes(new {version=1,type,channel,requestId,data});
            await socket.SendAsync(packet.AsMemory(),WebSocketMessageType.Text,true,token).ConfigureAwait(false);
            var result=await replies.Reader.ReadAsync(token).ConfigureAwait(false);
            if (result.TryGetProperty("error",out var error)) throw new InvalidDataException(error.GetString());
            if (result.GetProperty("requestId").GetString()!=requestId ||
                result.GetProperty("channel").GetString()!=channel || result.GetProperty("version").GetInt32()!=1)
                throw new InvalidDataException("Response mismatch");
            return result;
        }
        catch { socket.Abort(); throw; }
        finally { gate.Release(); }
    }

    public async Task SubscribeAsync(string channel,bool enabled,CancellationToken token)
    {
        var result=await Call(enabled?"uart.subscribe":"uart.unsubscribe",channel,null,token).ConfigureAwait(false);
        if (result.GetProperty("subscribed").GetBoolean()!=enabled) throw new InvalidDataException("Subscription failed");
    }

    // One complete request per call. Null means no bytes, not an empty UART reply.
    public async Task<byte[]?> RequestAsync(string channel,byte[] data,CancellationToken token)
    {
        var result=await Call("uart.tx",channel,Convert.ToHexString(data),token).ConfigureAwait(false);
        var frames=result.GetProperty("frames");
        if (result.GetProperty("pending").GetBoolean() || frames.GetArrayLength()>1)
            throw new InvalidDataException("Expected one whole frame");
        if (frames.GetArrayLength()==0 || frames[0].GetProperty("data").GetString() is not string hex) return null;
        return Convert.FromHexString(hex);
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        socket.Abort();
        await reader.ConfigureAwait(false);
        socket.Dispose();
        stop.Dispose();
    }
}
