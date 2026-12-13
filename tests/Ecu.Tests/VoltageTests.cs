using Ecu.StateMachine;
using LevelExample;

public sealed class VoltageTests
{
    static Machine Sample() => new(ExcelTable.Load(Path.Combine(AppContext.BaseDirectory,"Power.xlsx")));
    static readonly AnalogPort Ign = new("IGN",0,16,0,9,7);
    static readonly Rule[] States = new[] {"A","B","C"}.Select(n =>
        new Rule(n, "Read", null, null, n, Update.Keep, Output.Reply)).ToArray();

    [Fact]
    public void HysteresisAndCommunication()
    {
        var m = Sample();
        Assert.Equal(Output.Silent, m.Apply("Read").Output);
        Assert.Equal("Off", m.SetVoltage("BATT",9.99m).After.State);
        Assert.Equal("Standby",m.SetVoltage("BATT",10m).After.State);
        Assert.Equal("Standby",m.SetVoltage("BATT",9.99m).After.State);
        Assert.Equal(Output.Reject,m.Apply("Write",56).Output);
        Assert.Equal(20,m.Current.Value);
        Assert.Equal("Active",m.SetVoltage("ACC",8).After.State);
        Assert.Equal(56,VirtualCan.Receive(m,0x321,[56]).After.Value);
        Assert.Equal("Active",m.SetVoltage("ACC",6.01m).After.State);
        Assert.Equal("Standby",m.SetVoltage("ACC",6).After.State);
        Assert.Equal("Off",m.SetVoltage("BATT",8).After.State);
        Assert.Equal(56,m.Current.Value);
    }

    [Fact]
    public void AccFirstAndSupplyLoss()
    {
        var m = Sample();
        Assert.Equal("Off",m.SetVoltage("ACC",12).After.State);
        Assert.Equal("Active",m.SetVoltage("BATT",12).After.State);
        var drop = m.SetVoltage("BATT",0);
        Assert.Equal("Off",drop.After.State);
        Assert.Equal(12,Assert.Single(drop.Rows));
        Assert.Equal("Active",m.SetVoltage("BATT",11).After.State);
    }

    [Fact]
    public void InvalidValuesDoNotChangeInputs()
    {
        var m = Sample();
        Assert.Throws<ArgumentOutOfRangeException>(() => m.SetVoltage("ACC",17));
        Assert.Throws<ArgumentException>(() => m.SetVoltage("IGN",12));
        Assert.All(m.Inputs,p => Assert.False(p.IsOn));
    }

    [Fact]
    public void GenericPortUsesInitialVoltageAndCascades()
    {
        var definition = new Definition(new("A",0),States,[Ign with {Initial=12}],
            [new("A","IGN","","B"),new("B","IGN","","C")]);
        Assert.Equal("C",new Machine(definition).Current.State);
    }

    [Fact]
    public void LoopRollsBackValueAndLatch()
    {
        var m = new Machine(new Definition(new("A",0),States,[Ign],
            [new("A","IGN","","B"),new("B","IGN","","A")]));
        Assert.Throws<FormatException>(() => m.SetVoltage("IGN",12));
        Assert.Equal("A",m.Current.State);
        Assert.False(Assert.Single(m.Inputs).IsOn);
        Assert.Equal(0,Assert.Single(m.Inputs).Volts);
    }

    [Fact]
    public void RejectsAmbiguousOrUnknownDefinitions()
    {
        Assert.Throws<FormatException>(() => new Definition(new("A",0),States,[Ign,Ign]));
        Assert.Throws<FormatException>(() => new Definition(new("A",0),States,[Ign with {On=7}]));
        Assert.Throws<FormatException>(() => new Definition(new("A",0),States,[Ign],[new("A","ACC","","B")]));
        Assert.Throws<FormatException>(() => new Definition(new("A",0),States,[Ign],[new("A","IGN","IGN","B")]));
        Assert.Throws<FormatException>(() => new Definition(new("A",0),States,[Ign],
            [new("A","IGN","","B"),new("A","IGN","","C")]));
    }

    [Fact]
    public void ThreePortInterlock()
    {
        var d = ExcelTable.Load(Path.Combine(AppContext.BaseDirectory,"Power.xlsx"));
        var m = new Machine(new Definition(d.Initial,d.Rules,[.. d.Ports, Ign],
        [
            new("Off","BATT","ACC","Standby"),new("Off","BATT,ACC,IGN","","Active"),
            new("Standby","BATT,ACC,IGN","","Active"),new("Standby","","BATT","Off"),
            new("Active","BATT","ACC","Standby"),new("Active","","BATT","Off"),
            new("Off","BATT,ACC","IGN","Standby"),new("Active","BATT,ACC","IGN","Standby")
        ]));
        m.SetVoltage("ACC",12);
        Assert.Equal("Standby",m.SetVoltage("BATT",12).After.State);
        Assert.Equal("Active",m.SetVoltage("IGN",12).After.State);
        Assert.Equal("Standby",m.SetVoltage("IGN",0).After.State);
        Assert.Equal("Off",m.SetVoltage("BATT",0).After.State);
    }

    [Fact]
    public void OldTableStillWorksWithoutPorts()
    {
        var m = new Machine(ExcelTable.Load(Path.Combine(AppContext.BaseDirectory,"Level.xlsx")));
        Assert.Empty(m.Inputs);
        Assert.Equal("Hold",m.Apply("Write",90).After.State);
    }
}

