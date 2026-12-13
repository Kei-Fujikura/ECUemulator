#nullable enable
using System;

using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UartHost;

public sealed class UartSilenceException(string message) : TimeoutException(message);
public sealed class SimulatorRequestException(string message) : Exception(message);

/// <summary>One client per simulation session. No ECU-specific framing or decoding.</summary>
public sealed class VirtualUartClient : IAsyncDisposable
{
    readonly Uri endpoint;
    readonly SemaphoreSlim gate = new(1,1);
    ClientWebSocket? socket;
    bool disposed;

    public VirtualUartClient(int port=51000) => endpoint = new($"ws://127.0.0.1:{port}/ws/v1");

    /// <summary>Send one whole UART frame. The deadline covers queueing, connection and response.</summary>
    public async Task<byte[]> RequestAsync(string channel,ReadOnlyMemory<byte> frame,
        TimeSpan timeout,CancellationToken cancellationToken=default)
    {
        if (string.IsNullOrWhiteSpace(channel) || frame.IsEmpty || timeout<=TimeSpan.Zero)
            throw new ArgumentException("channel, frame and positive timeout required");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var token=deadline.Token;
        bool entered=false, silent=false, sent=false;
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            entered=true;
            ObjectDisposedException.ThrowIf(disposed,this);
            if (socket?.State!=WebSocketState.Open)
            {
                Clear();
                socket=new ClientWebSocket();
                await socket.ConnectAsync(endpoint,token).ConfigureAwait(false);
            }
            var requestId=Guid.NewGuid().ToString("N");
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new {
                version=1,requestId,channel,type="uart.tx",data=Convert.ToHexString(frame.Span)
            });
            sent=true;
            await socket.SendAsync(bytes.AsMemory(),WebSocketMessageType.Text,true,token).ConfigureAwait(false);
            using var stream=new MemoryStream();
            var buffer=new byte[4096];
            ValueWebSocketReceiveResult chunk;
            do
            {
                chunk=await socket.ReceiveAsync(buffer.AsMemory(),token).ConfigureAwait(false);
                if (chunk.MessageType!=WebSocketMessageType.Text)
                    throw new IOException("WebSocket が切断されたか、応答形式が違います。");
                if (stream.Length+chunk.Count>1048576) throw new InvalidDataException("応答が 1 MiB を超えました。");
                stream.Write(buffer,0,chunk.Count);
            } while(!chunk.EndOfMessage);

            using var doc=JsonDocument.Parse(stream.ToArray());
            var result=doc.RootElement;
            if (result.TryGetProperty("error",out var e)) throw new SimulatorRequestException(e.GetString()!);
            if (result.GetProperty("requestId").GetString()!=requestId ||
                result.GetProperty("channel").GetString()!=channel || result.GetProperty("version").GetInt32()!=1)
                throw new InvalidDataException("要求と応答が一致しません。");
            var frames=result.GetProperty("frames");
            if (result.GetProperty("pending").GetBoolean() || frames.GetArrayLength()>1)
                throw new InvalidDataException("1 回につきヘッダと終端を含む完全な 1 フレームを指定してください。");
            if (frames.GetArrayLength()==1)
            {
                if (frames[0].GetProperty("type").GetString()!="uart.rx") throw new InvalidDataException("uart.rx が必要です。");
                if (frames[0].GetProperty("data").GetString() is string hex)
                    return Convert.FromHexString(hex);
            }
            // A simulator receipt is not a UART response. Preserve host timeout semantics.
            silent=true;
            await Task.Delay(Timeout.Infinite,token).ConfigureAwait(false);
            throw new InvalidOperationException();
        }
        catch (Exception ex) when (token.IsCancellationRequested)
        {
            if (entered && !silent) Clear();
            cancellationToken.ThrowIfCancellationRequested();
            if (silent) throw new UartSilenceException("ECU からの受信バイトなし");
            throw new TimeoutException(sent ? "通信期限超過。要求の処理結果は不明です。" : "接続または送信待ちの期限超過。",ex);
        }
        catch
        {
            if (entered) Clear();
            throw;
        }
        finally { if (entered) gate.Release(); }
    }

    void Clear() { socket?.Dispose(); socket=null; }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            disposed=true;
            if (socket?.State==WebSocketState.Open)
            {
                using var limit=new CancellationTokenSource(1000);
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure,"done",limit.Token).ConfigureAwait(false); }
                catch (Exception e) when (e is OperationCanceledException or WebSocketException) { }
            }
        }
        finally { Clear(); gate.Release(); }
    }
}

