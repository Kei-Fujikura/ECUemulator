using System.Runtime.InteropServices;
using Ecu.StateMachine;

namespace Ecu.Uart;

/// <summary>One ordered byte stream. Inter-byte gaps are measured at the receive loop.</summary>
public sealed class Receiver(Profile profile, Func<string,int?,Transition> dispatch,Func<string,FieldValues,Transition>? structured=null)
{
    readonly List<byte> buffer = [];
    bool dropping;
    long last;
    public bool Pending => buffer.Count > 0 || dropping;
    public void Clear() { buffer.Clear(); dropping = false; }

    public bool Expire(long now)
    {
        if (!Pending || now - last < profile.TimeoutMs) return false;
        Clear();
        return true;
    }

    public List<Exchange> Feed(ReadOnlySpan<byte> chunk, long now)
    {
        var result = new List<Exchange>();
        if (Expire(now)) result.Add(new([],null,"受信途中でタイムアウト。破棄"));
        if (chunk.IsEmpty) return result;
        last = now;
        var header = profile.Header;
        var tail = profile.Tail;
        foreach (byte b in chunk)
        {
            buffer.Add(b);
            if (dropping)
            {
                if (Span.EndsWith(tail)) Clear();
                else if (buffer.Count >= tail.Length) buffer.RemoveAt(0);
                continue;
            }
            if (buffer.Count <= header.Length)
            {
                Sync();
                continue;
            }
            int bodyAndTail = buffer.Count - header.Length;
            int? expected=profile.Fixed;
            if (profile.Wire.Prefix>0)
            {
                if (bodyAndTail<profile.Wire.Prefix) continue;
                expected=profile.Wire.ReadLength(Span[header.Length..]);
                if (expected>profile.Limit)
                {
                    result.Add(new(buffer.ToArray(),null,"本文長の上限超過。破棄"));
                    Resync();
                    continue;
                }
            }
            if (expected is int fixedLength)
            {
                if (bodyAndTail < profile.Wire.Prefix+fixedLength+profile.Wire.Suffix+tail.Length) continue;
                if (!Span.EndsWith(tail))
                {
                    result.Add(new(buffer.ToArray(),null,"フレームの終端が不正"));
                    Resync();
                    continue;
                }
            }
            else if (!Span.EndsWith(tail) || bodyAndTail < tail.Length)
            {
                if (bodyAndTail >= profile.Limit + tail.Length)
                {
                    result.Add(new([],null,"本文長の上限超過。破棄"));
                    if (header.Length > 0) Resync();
                    else
                    {
                        dropping = true;
                        buffer.RemoveRange(0,buffer.Count - tail.Length + 1);
                    }
                }
                continue;
            }
            var frame = buffer.ToArray();
            Clear();
            result.Add(profile.Handle(frame,dispatch,structured));
        }
        return result;
    }

    ReadOnlySpan<byte> Span => CollectionsMarshal.AsSpan(buffer);
    void Sync()
    {
        while (buffer.Count > 0 && !Span[..Math.Min(buffer.Count,profile.Header.Length)]
            .SequenceEqual(profile.Header.AsSpan(0,Math.Min(buffer.Count,profile.Header.Length))))
            buffer.RemoveAt(0);
    }
    void Resync()
    {
        if (profile.Header.Length == 0) { Clear(); return; }
        int next = Span[1..].IndexOf(profile.Header);
        if (next >= 0) buffer.RemoveRange(0,next+1);
        else
        {
            buffer.RemoveRange(0,Math.Max(1,buffer.Count-profile.Header.Length+1));
            Sync();
        }
    }
}


