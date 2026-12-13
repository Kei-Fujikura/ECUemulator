using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UartHost481
{
    internal static class Program
    {
        private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(2);

        private static int Main(string[] args)
        {
            try
            {
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                    RunAsync(args, limit.Token).GetAwaiter().GetResult();
                Console.WriteLine("Completed.");
                return 0;
            }
            catch (UartSilenceException ex) { Console.Error.WriteLine(ex.Message); return 2; }
            catch (SimulatorRequestException ex) { Console.Error.WriteLine(ex.Message); return 3; }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); return 1; }
        }

        private static async Task RunAsync(string[] args, CancellationToken token)
        {
            ExcelRequest excel=null;
            if (args.Length>=1 && args[0]=="--excel")
            {
                if (args.Length!=2 && args.Length!=3) throw new ArgumentException("--excel file.xlsx [name]");
                foreach (var item in ExcelRequest.Load(args[1]))
                {
                    if (args.Length==2) Console.WriteLine("{0} {1} {2} {3}",item.Name,item.Channel,item.Event,VirtualUartClient481.Hex(item.Data));
                    else if (item.Name==args[2]) excel=item;
                }
                if (args.Length==2) return;
                if (excel==null) throw new ArgumentException("Unknown request: "+args[2]);
            }
            int port = int.Parse(Environment.GetEnvironmentVariable("ECU_PORT") ?? "51000");
            if (args.Length>0 && (args[0]=="--can" || args[0]=="--can-excel"))
            {
                using (var http=new System.Net.Http.HttpClient())
                {
                    var can=new VirtualCanClient481(http,port);
                    async Task Send(string channel,int id,byte[] data)
                    {
                        var reply=await can.ExchangeAsync(channel,id,data,token);
                        Console.WriteLine("{0} 0x{1:X3} {2} -> {3}",channel,id,VirtualUartClient481.Hex(data),reply==null?"No frame":reply.Id+" "+reply.Hex);
                    }
                    if(args[0]=="--can-excel")
                    {
                        if(args.Length<3) throw new ArgumentException("--can-excel file.xlsx event [value | name=value ...]");
                        int id;
                        ExcelRequest item;
                        if(args.Length>4 || args.Length==4 && args[3].Contains("="))
                        {
                            var fields=new System.Collections.Generic.Dictionary<string,int>();
                            for(int i=3;i<args.Length;i++)
                            {
                                var pair=args[i].Split('=');
                                if(pair.Length!=2) throw new FormatException("name=value required");
                                fields.Add(pair[0],int.Parse(pair[1]));
                            }
                            item=ExcelRequest.LoadCanFields(args[1],args[2],fields,out id);
                        }
                        else item=ExcelRequest.LoadCan(args[1],args[2],args.Length==4?byte.Parse(args[3]):(byte?)null,out id);
                        await Send(item.Channel,id,item.Data);
                    }
                    else if(args.Length==3) await Send("CAN1",Convert.ToInt32(args[1],16),VirtualUartClient481.ParseHex(args[2]));
                    else throw new ArgumentException("--can 0x350 A0");
                }
                return;
            }
            using (var uart = new VirtualUartClient481(port))
            {
                await uart.ConnectAsync(token);

                async Task Text(string command, string expected = null)
                {
                    var tx = Encoding.UTF8.GetBytes(command + "\r\n");
                    var rx = await uart.RequestAsync("UART1", tx, ReplyTimeout, token);
                    var line = Encoding.UTF8.GetString(rx);
                    Console.WriteLine("UART1 {0} -> {1}", command, line.TrimEnd());
                    if (expected != null && line != expected + "\r\n")
                        throw new InvalidDataException("Expected " + expected);
                }

                async Task Binary(string channel, string hex, string expected = null)
                {
                    var tx = VirtualUartClient481.ParseHex(hex);
                    var rx = await uart.RequestAsync(channel, tx, ReplyTimeout, token);
                    var actual = VirtualUartClient481.Hex(rx);
                    Console.WriteLine("{0} {1} -> {2}", channel, hex, actual);
                    if (expected != null && actual != expected) throw new InvalidDataException("Expected " + expected);
                }

                if (excel!=null)
                {
                    var frame=await uart.RequestAsync(excel.Channel,excel.Data,TimeSpan.FromMilliseconds(excel.TimeoutMs),token);
                    Console.WriteLine("{0} {1} -> {2}",excel.Channel,VirtualUartClient481.Hex(excel.Data),excel.Decode(frame));
                }
                else if (args.Length == 0)
                {
                    await Text("ID?", "DEMO-CAM-05");
                    await Text("STATE?", "Active");
                    await Text("BRIGHT=42", "OK 42");
                    await Text("MODE=2", "OK 2");
                    await Text("LOCK", "Locked");
                    try
                    {
                        await Text("BRIGHT=75", "ERR");
                        await Text("BRIGHT?", "BRIGHT=42");
                    }
                    finally { await Text("UNLOCK", "Active"); }
                    await Binary("UART2", "AA55010003", "55AA812A03");
                    await Text("MODE?", "MODE=2");
                }
                else if (args.Length == 3 && args[0]=="--can-watch")
                {
                    int count=int.Parse(args[2]);
                    if(count<=0) throw new ArgumentException("Positive count required.");
                    await uart.SubscribeCanAsync(args[1],true,token);
                    for(int i=0;i<count;i++)
                    {
                        var n=await uart.ReadNotificationAsync(token);
                        Console.WriteLine("#{0} {1} {2} {3}",n.Sequence,n.Channel,n.CanId,VirtualUartClient481.Hex(n.Data));
                    }
                    await uart.SubscribeCanAsync(args[1],false,token);
                }
                else if (args.Length == 1 && args[0] == "--packet") await PacketSample.RunAsync(uart, token);
                else if (args.Length == 2 && args[0] == "--text") await Text(args[1]);
                else if (args.Length == 3 && args[0] == "--text-after")
                {
                    int ms=int.Parse(args[1]);
                    if(ms<0 || ms>20000) throw new ArgumentOutOfRangeException("ms");
                    await Task.Delay(ms,token);
                    await Text(args[2]);
                }
                else if (args.Length == 3 && args[0] == "--hex") await Binary(args[1], args[2]);
                else if (args.Length == 1 && args[0] == "--timed")
                {
                    await Text("STOP", "Idle");
                    await Text("START", "Booting");
                    await Text("SCALE=42", "ERR");
                    await Task.Delay(2200, token);
                    await Text("STATE?", "Active");
                    await Text("SCALE=42", "OUT=89");
                    await Task.Delay(900, token);
                    await Text("PING", "PONG");
                    await Task.Delay(1200, token);
                    await Text("STATE?", "Active");
                    await Task.Delay(1100, token);
                    await Text("STATE?", "Lost");
                    await Text("OUT?", "OUT=0");
                }
                else if (args.Length == 1 && args[0] == "--stream")
                {
                    await Text("STOP", "Idle");
                    await uart.SubscribeAsync("UART1", true, token);
                    await uart.SubscribeAsync("UART2", true, token);
                    await Text("START", "Booting");
                    var ready = await NextAsync(uart, "UART1", "Ready", token);
                    if (Encoding.ASCII.GetString(ready.Data) != "READY Active\r\n") throw new InvalidDataException("Ready");
                    // The receiver continues demultiplexing notifications while the ECU delays its reply.
                    Task reply = Text("SCALE=42", "OUT=89");
                    try
                    {
                        var changed = await NextAsync(uart, "UART1", "Scale", token);
                        if (Encoding.ASCII.GetString(changed.Data) != "CHANGED 89\r\n") throw new InvalidDataException("Scale");
                        var tick = await NextAsync(uart, "UART2", "CountTick", token);
                        if (tick.Data.Length != 8 || tick.Data[3] != 0xE0) throw new InvalidDataException("CountTick");
                    }
                    finally { await reply; }
                    await Binary("UART2", "AA550110BE8C03", "55AA029059AD8A03");
                    await uart.SubscribeAsync("UART2", false, token);
                    await Text("PING", "PONG");
                    await Text("STOP", "Idle");
                    await uart.SubscribeAsync("UART1", false, token);
                }
                else throw new ArgumentException("UartHost481 [--packet | --stream | --timed | --text COMMAND | --hex CHANNEL HEX]");
            }
        }

        private static async Task<UartNotification> NextAsync(VirtualUartClient481 uart, string channel,
            string source, CancellationToken token)
        {
            while (true)
            {
                var item = await uart.ReadNotificationAsync(token);
                string body = item.Channel == "UART1" ? Encoding.ASCII.GetString(item.Data).TrimEnd()
                    : VirtualUartClient481.Hex(item.Data);
                Console.WriteLine("#{0} {1} {2} {3}", item.Sequence, item.Channel, item.Source, body);
                if (item.Channel == channel && item.Source == source) return item;
            }
        }
    }
}





