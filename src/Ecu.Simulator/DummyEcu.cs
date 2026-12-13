using System.Net;
using System.Net.Sockets;
using static System.Buffers.Binary.BinaryPrimitives;
using Ecu.StateMachine;

namespace Ecu.Simulator;

internal enum Behavior { Normal, Silence, Reject }

internal sealed class DummyEcu : IAsyncDisposable
{
    readonly UdpClient udp = new(AddressFamily.InterNetwork);
    readonly CancellationTokenSource cancel = new();
    Task worker = Task.CompletedTask;
    public volatile Behavior Mode;
    public readonly LevelModel Model = new();
    public volatile int Received;
    public volatile string LastHeartbeat = "—";
    public volatile string LastRequest = "要求待ち";
    public volatile string? Fault;

    readonly Task clock;
    public DummyEcu() => clock=Task.Run(async () =>
    {
        using var pulse=new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        try
        {
            while(await pulse.WaitForNextTickAsync(cancel.Token)) Model.Tick();
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
        catch(Exception ex) { Fault=ex.Message; }
    });

    public void Start()
    {
        udp.ExclusiveAddressUse = true;
        udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 36102));
        udp.Connect(IPAddress.Loopback, 36101);
        worker = Task.Run(Receive);
    }

    async Task Receive()
    {
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                UdpReceiveResult datagram;
                try { datagram = await udp.ReceiveAsync(cancel.Token); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                var reply = Process(datagram.Buffer);
                if (reply != null) await udp.SendAsync(reply, cancel.Token);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) { Fault = ex.Message; }
    }

    public byte[]? Process(byte[] frame)
    {
        if (frame.Length < 16 || ReadUInt32BigEndian(frame.AsSpan(4)) != frame.Length - 8 ||
            ReadUInt16BigEndian(frame) != 0x1234 || frame[12] != 1 || frame[13] != 1 || frame[15] != 0) return null;
        ushort method = ReadUInt16BigEndian(frame.AsSpan(2));
        if (frame[14] == 1 && method == 3 && frame.Length == 17)
        {
            LastHeartbeat = frame[16].ToString("X2");
            Interlocked.Increment(ref Received);
            return null;
        }
        if (frame[14] != 0) return null;
        var mode = Mode;
        var prefix = $"1234 / {method:X4}   Session {ReadUInt16BigEndian(frame.AsSpan(10))}   受信 {Hex(frame[16..])}";
        if (mode == Behavior.Silence)
        {
            LastRequest = prefix + "   →   応答なし";
            return null;
        }
        byte code = mode == Behavior.Reject ? (byte)1 : (byte)(method switch
        {
            1 when frame.Length == 16 => 0,
            2 when frame.Length == 17 && frame[16] <= 100 => 0,
            1 or 2 => 9,
            _ => 3
        });
        byte level = 0;
        if (code == 0)
        {
            var t = Model.SomeIp(method == 2 ? frame[16] : null);
            if (t.Output == Output.Silent)
            {
                LastRequest = prefix + "   →   表で無応答";
                return null;
            }
            if (t.Output == Output.Reject) code = 1;
            level = checked((byte)t.After.Value);
        }
        // Echo the request IDs. Build the reply independently of the gateway implementation.
        var reply = new byte[code == 0 ? 17 : 16];
        Array.Copy(frame, reply, 16);
        WriteUInt32BigEndian(reply.AsSpan(4), (uint)reply.Length - 8);
        reply[14] = code == 0 ? (byte)0x80 : (byte)0x81;
        reply[15] = code;
        if (code == 0) reply[16] = level;

        LastRequest = prefix + (code == 0 ? $"   →   返信 {level:X2}" : $"   →   Error 0x{code:X2}");
        return reply;
    }

    static string Hex(byte[] data) => data.Length == 0 ? "なし" : Convert.ToHexString(data);

    public async ValueTask DisposeAsync()
    {
        cancel.Cancel();
        await Task.WhenAll(worker,clock);
        udp.Dispose();
        cancel.Dispose();
    }
}





