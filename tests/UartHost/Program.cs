using System.Text;
using UartHost;

try
{
    int port=int.Parse(Environment.GetEnvironmentVariable("ECU_PORT")??"51000");
    await using var client=new VirtualUartClient(port);
    var timeout=TimeSpan.FromSeconds(2);
    async Task<byte[]> Exchange(string channel,byte[] bytes)
    {
        Console.WriteLine($"{channel} TX  {Convert.ToHexString(bytes)}");
        var response=await client.RequestAsync(channel,bytes,timeout);
        Console.WriteLine($"{channel} RX  {Convert.ToHexString(response)}");
        return response;
    }
    async Task Text(string command,string? expected=null)
    {
        var response=await Exchange("UART1",Encoding.ASCII.GetBytes(command+"\r\n"));
        string line=Encoding.ASCII.GetString(response);
        Console.WriteLine(line.TrimEnd());
        if (expected!=null && line!=expected+"\r\n") throw new InvalidDataException("Expected "+expected);
    }
    if (args is ["--stream"]) await StreamDemo.Run(port);
    else if (args is ["--stream-variant"]) await StreamDemo.Run(port,true);
    else if (args is ["--hex",var channel,var hex])
        await Exchange(channel,Convert.FromHexString(hex.Replace(" ","")));
    else if (args is ["--text",var command]) await Text(command);
    else if (args is ["--timed"])
    {
        // Use only UART bytes for the sequence, without consulting the simulator management API.
        await Text("STOP","Idle");
        await Text("START","Booting");
        await Text("SCALE=42","ERR");
        await Task.Delay(2200);
        await Text("STATE?","Active");
        await Text("SCALE=42","OUT=89");
        await Text("SCALE=101","ERR");
        await Text("OUT?","OUT=89");
        await Task.Delay(900);
        await Text("PING","PONG");
        await Task.Delay(1200);
        await Text("STATE?","Active");
        await Text("COUNT?");
        await Task.Delay(1100);
        await Text("STATE?","Lost");
        await Text("OUT?","OUT=0");
        Console.WriteLine("Timed demo completed.");
    }
    else if (args.Length==0)
    {
        await Text("ID?","DEMO-CAM-05");
        await Text("STATE?","Active");
        await Text("BRIGHT=42","OK 42");
        await Text("MODE=2","OK 2");
        await Text("LOCK","Locked");
        try
        {
            await Text("BRIGHT=75","ERR");
            await Text("BRIGHT?","BRIGHT=42");
        }
        finally { await Text("UNLOCK","Active"); }
        var reply=await Exchange("UART2",Convert.FromHexString("AA55010003"));
        if (!reply.SequenceEqual(Convert.FromHexString("55AA812A03"))) throw new InvalidDataException("UART2");
        await Text("MODE?","MODE=2");
        Console.WriteLine("UART demo completed.");
    }
    else throw new ArgumentException("UartHost [--stream | --timed | --text COMMAND | --hex CHANNEL HEX]");
    return 0;
}
catch (UartSilenceException ex) { Console.Error.WriteLine(ex.Message); return 2; }
catch (SimulatorRequestException ex) { Console.Error.WriteLine(ex.Message); return 3; }
catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }


