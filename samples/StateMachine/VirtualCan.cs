using Ecu.StateMachine;

namespace LevelExample;

// Protocol-specific example. No SOME/IP, driver or hardware dependency.
public static class VirtualCan
{
    public static Transition Receive(Machine ecu,uint id,ReadOnlySpan<byte> data)=>Receive(ecu.Apply,id,data);
    public static Transition Receive(Func<string,int?,Transition> apply, uint id, ReadOnlySpan<byte> data) => (id, data.Length) switch
    {
        (0x320, 0) => apply("Read",null),
        (0x321, 1) when data[0] <= 100 => apply("Write", data[0]),
        _ => throw new ArgumentException("模擬 CAN の ID またはデータを確認してください。")
    };

    public static (uint Id, byte[] Data)? Encode(Transition transition) => transition.Output switch
    {
        Output.Silent => null,
        Output.Reject => (0x421u, new byte[] { 1, checked((byte)transition.After.Value) }),
        _ => (0x421u, new byte[] { 0, checked((byte)transition.After.Value) })
    };
}
