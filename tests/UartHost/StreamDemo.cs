using System.Diagnostics;
using System.Text;

namespace UartHost;

internal static class StreamDemo
{
    public static async Task Run(int port,bool variant=false)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token=limit.Token;
        await using var host=new StreamingUartClient();
        await host.ConnectAsync(port,token);
        async Task Line(string text,string expected)
        {
            var watch=Stopwatch.StartNew();
            var response=await host.RequestAsync("UART1",Encoding.ASCII.GetBytes(text+"\r\n"),token);
            Console.WriteLine($"{text} -> {Encoding.ASCII.GetString(response??[]).Trim()} ({watch.ElapsedMilliseconds} ms)");
            if (watch.ElapsedMilliseconds<320 || response==null || Encoding.ASCII.GetString(response)!=expected+"\r\n")
                throw new InvalidDataException("Reply delay or body mismatch");
        }
        async Task<UartMessage> Until(string channel,string source)
        {
            while (true)
            {
                var msg=await host.Notifications.ReadAsync(token);
                if(variant && msg.Channel=="UART1" && msg.Source=="CountTick")
                    throw new InvalidDataException("Unexpected UART1 periodic message");
                var body=msg.Channel=="UART1"?Encoding.ASCII.GetString(msg.Data).Trim():Convert.ToHexString(msg.Data);
                Console.WriteLine($"#{msg.Sequence} {msg.Channel} {msg.Source}  {body}");
                if (msg.Channel==channel && msg.Source==source) return msg;
            }
        }

        await Line("STOP","Idle");
        await host.SubscribeAsync("UART1",true,token);
        await host.SubscribeAsync("UART2",true,token);
        await Line("START","Booting");
        var ready=await Until("UART1","Ready");
        if (Encoding.ASCII.GetString(ready.Data)!="READY Active\r\n") throw new InvalidDataException("Ready");
        var pending=Line("SCALE=42","OUT=89");
        var changed=await Until("UART1","Scale");
        if (Encoding.ASCII.GetString(changed.Data)!="CHANGED 89\r\n") throw new InvalidDataException("Changed");
        var tick=await Until("UART2","CountTick");
        if (Convert.ToHexString(tick.Data)!="55AA02E00189B003") throw new InvalidDataException("Binary notice");
        await pending;
        var bad=await host.RequestAsync("UART2",Convert.FromHexString("AA55022001000003"),token);
        if (bad!=null) throw new InvalidDataException("Bad CRC accepted");
        var raw=await host.RequestAsync("UART2",Convert.FromHexString("AA550110BE8C03"),token);
        Console.WriteLine("UART2 ReadOut -> "+Convert.ToHexString(raw??[]));
        if (raw==null || Convert.ToHexString(raw)!="55AA029059AD8A03") throw new InvalidDataException("CRC readback");
        await host.SubscribeAsync("UART2",false,token);
        while (host.Notifications.TryRead(out var queued))
            if(variant && queued.Channel=="UART1" && queued.Source=="CountTick")
                throw new InvalidDataException("Unexpected queued UART1 periodic message");
        await Line("PING",variant?"ACK":"PONG");
        await Line("STOP","Idle");
        bool textTick=false;
        while (host.Notifications.TryRead(out var item))
        {
            if (item.Channel=="UART2") throw new InvalidDataException("Unsubscribe");
            if (item.Source=="CountTick") textTick=true;
        }
        if (textTick==variant) throw new InvalidDataException("Unexpected UART1 periodic setting");
        await host.SubscribeAsync("UART1",false,token);
        Console.WriteLine(variant?"Variant demo completed.":"Stream demo completed.");
    }
}
