using System.IO.Ports;
using Ecu.StateMachine;

namespace Ecu.Uart;

/// <summary>All COM I/O is owned by a single worker, including close on cancellation.</summary>
public static class SerialSession
{
    public static string[] Ports() => SerialPort.GetPortNames().Order().ToArray();

    public static Task RunAsync(string name, Profile profile, Func<string,int?,Transition> dispatch,
        Action<string> log, Action opened, CancellationToken stop) => Task.Run(() =>
    {
        using var port = profile.CreatePort(name);
        var rx = new Receiver(profile,dispatch);
        var bytes = new byte[1024];
        stop.ThrowIfCancellationRequested();
        port.Open();
        opened();
        while (!stop.IsCancellationRequested)
        {
            int n;
            try { n = port.Read(bytes,0,bytes.Length); }
            catch (TimeoutException)
            {
                if (rx.Expire(Environment.TickCount64)) log("受信途中でタイムアウト。破棄");
                continue;
            }
            if (stop.IsCancellationRequested) break;
            if (n == 0) throw new IOException("ポートが切断されました。");
            foreach (var exchange in rx.Feed(bytes.AsSpan(0,n),Environment.TickCount64))
            {
                log($"RX   {profile.Display(exchange.Request)}   {exchange.Detail}");
                if (exchange.Response is not { } reply) { log("TX   無応答"); continue; }
                port.Write(reply,0,reply.Length);
                log($"TX   {profile.Display(reply)}");
            }
        }
    },stop);
}
