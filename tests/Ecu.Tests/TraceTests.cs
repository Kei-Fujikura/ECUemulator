using Ecu.Simulator;

public class TraceTests
{
    readonly UartTrace trace=new();
    void Add(byte[] data)=>trace.Add("UART1","HTTP","id","要求",data,"test");
    [Fact] public void PauseClearAndResume()
    {
        Add([1]);
        trace.Recording=false;
        Add([2]);
        Assert.Equal("01",Assert.Single(trace.Snapshot().Rows).Hex);
        trace.Clear();
        Assert.Empty(trace.Snapshot().Rows);
        trace.Recording=true;
        Add([3]);
        Assert.Equal(2,Assert.Single(trace.Snapshot().Rows).Number);
    }
    [Fact] public void RetainNewest()
    {
        Parallel.For(0,2000,i=>Add([(byte)i]));
        var s=trace.Snapshot();
        Assert.Equal(1000,s.Dropped);
        Assert.Equal(Enumerable.Range(1001,1000).Select(i=>(long)i),s.Rows.Select(r=>r.Number));
    }
    [Fact] public void LimitPayload()
    {
        for(int i=0;i<21;i++) Add(new byte[100000]);
        Assert.Equal(20,trace.Snapshot().Rows.Length);
        Assert.Equal(1,trace.Snapshot().Dropped);
    }
    [Fact] public void CopyAndEscape()
    {
        byte[] data="試験\r\n\0"u8.ToArray();
        Add(data);
        data[0]=0;
        Assert.Equal(@"試験\r\n\0",Assert.Single(trace.Snapshot().Rows).Text);
    }
}
