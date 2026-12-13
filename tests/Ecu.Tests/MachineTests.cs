using Ecu.StateMachine;
using LevelExample;

public class MachineTests
{
    static Definition Sample() => ExcelTable.Load(Path.Combine(AppContext.BaseDirectory, "Level.xlsx"));

    [Theory]
    [InlineData(0, "Ready", 8)]
    [InlineData(89, "Ready", 8)]
    [InlineData(90, "Hold", 9)]
    [InlineData(100, "Hold", 9)]
    public void ExcelBoundsAndRows(int input, string expected, int row)
    {
        var ecu = new Machine(Sample());
        Assert.Equal(new Snapshot("Ready", 20), ecu.Current);
        var result = ecu.Apply("Write", input);
        Assert.Equal(expected, result.After.State);
        Assert.Equal(row, result.Row);
        Assert.Equal(input, ecu.Apply("Read").After.Value);
    }

    [Fact]
    public void OneDefinitionCanServeIndependentDevices()
    {
        var table = Sample();
        var a = new Machine(table);
        var b = new Machine(table);
        a.Apply("Write", 100);
        var reject = VirtualCan.Receive(a, 0x321, [25]);
        Assert.Equal(Output.Reject, reject.Output);
        Assert.Equal(new byte[] {1, 100}, VirtualCan.Encode(reject)!.Value.Data);
        Assert.Equal(20, b.Current.Value);
        VirtualCan.Receive(a, 0x321, [0]);
        Assert.Equal(new Snapshot("Ready", 0), a.Apply("Read").After);
    }

    [Fact]
    public void UnknownInputDoesNotChangeState()
    {
        var ecu = new Machine(Sample());
        Assert.Null(ecu.Apply("Read", 0).Row);
        Assert.Null(ecu.Apply("Write").Row);
        Assert.Equal(Output.Reject, ecu.Apply("missing").Output);
        Assert.Equal(new Snapshot("Ready", 20), ecu.Current);
    }

    [Fact]
    public void OverlapIsRejectedRegardlessOfOrder()
    {
        var table = Sample();
        var error = Assert.Throws<FormatException>(() => new Definition(table.Initial,
            table.Rules.Reverse().Select(r => r.Row == 8 ? r with { Max = 90 } : r)));
        Assert.Contains("8 行目と 9 行目", error.Message);
    }

    [Fact]
    public void MissingTargetAndInvalidInputAreRejected()
    {
        var table = Sample();
        Assert.Throws<FormatException>(() => new Definition(table.Initial, table.Rules.Where(r => r.From != "Hold")));
        Assert.Throws<FormatException>(() => new Definition(table.Initial, table.Rules.Select(r => r with { Update = Update.Input })));
    }

    [Fact]
    public void CustomEventsAndSilentOutput()
    {
        var ecu = new Machine(new Definition(new("Idle", 0), [
            new("Idle","Wake",null,null,"Running",Update.Keep,Output.Silent),
            new("Running","TimerExpired",null,null,"Idle",Update.Keep,Output.Silent)]));
        Assert.Null(VirtualCan.Encode(ecu.Apply("Wake")));
        Assert.Equal("Running", ecu.Current.State);
        Assert.Equal("Idle", ecu.Apply("TimerExpired").After.State);
    }
}
