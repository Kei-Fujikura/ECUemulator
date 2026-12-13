namespace Ecu.Simulator;

internal record TraceEntry(long Number, DateTimeOffset Time, string Channel, string Source,
    string RequestId, string Kind, string Hex, string Detail)
{
    public string Preview => Hex.Length > 40 ? Hex[..40] + "…" : Hex;
    public string Clock => Time.ToString("HH:mm:ss.fff");
    public string Text => System.Text.Encoding.UTF8.GetString(Convert.FromHexString(Hex))
        .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0");
}

// The ECU thread never waits for the UI to render or write a file.
internal sealed class UartTrace
{
    readonly Queue<TraceEntry> entries = new();
    long next, dropped;
    int chars;
    public volatile bool Recording = true;
    public void Add(string channel, string source, string id, string kind, ReadOnlySpan<byte> data, string detail)
    {
        if (!Recording) return;
        var hex = Convert.ToHexString(data);
        lock (entries)
        {
            if (!Recording) return;
            entries.Enqueue(new(++next, DateTimeOffset.Now, channel, source, id, kind, hex, detail));
            chars += hex.Length;
            while (entries.Count > 1000 || chars > 4_000_000)
            {
                chars -= entries.Dequeue().Hex.Length;
                dropped++;
            }
        }
    }
    public (TraceEntry[] Rows,long Dropped) Snapshot()
    {
        lock (entries) return (entries.ToArray(),dropped);
    }
    public void Clear()
    {
        lock (entries) { entries.Clear(); chars=0; dropped=0; }
    }
}
