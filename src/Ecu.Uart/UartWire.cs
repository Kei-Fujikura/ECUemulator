using static System.Buffers.Binary.BinaryPrimitives;

namespace Ecu.Uart;

public enum SizeField { None, U8, U16BE, U16LE }
public enum CheckField { None, Sum8, Xor8, Crc16Modbus }

/// <summary>Lengths count body bytes only. Integrity checks cover exactly those bytes.</summary>
public sealed record UartWire(SizeField Length=SizeField.None,CheckField Check=CheckField.None,int ReplyDelayMs=0)
{
    public int Prefix => Length switch { SizeField.None=>0, SizeField.U8=>1, _=>2 };
    public int Suffix => Check switch { CheckField.None=>0, CheckField.Crc16Modbus=>2, _=>1 };

    public int ReadLength(ReadOnlySpan<byte> bytes)=>Length switch
    {
        SizeField.U8=>bytes[0],
        SizeField.U16BE=>ReadUInt16BigEndian(bytes),
        SizeField.U16LE=>ReadUInt16LittleEndian(bytes),
        _=>throw new InvalidOperationException()
    };

    public byte[] Digest(ReadOnlySpan<byte> body)
    {
        if (Check==CheckField.None) return [];
        if (Check==CheckField.Crc16Modbus)
        {
            int crc=0xffff;
            foreach (byte b in body)
            {
                crc^=b;
                for (int i=0;i<8;i++) crc=(crc&1)==1 ? (crc>>1)^0xa001 : crc>>1;
            }
            return [(byte)(crc&255),(byte)(crc>>8)];
        }
        int acc=0;
        foreach (byte b in body) acc=Check==CheckField.Sum8 ? (acc+b)&255 : acc^b;
        return [(byte)acc];
    }

    public byte[] Frame(byte[] header,byte[] body,byte[] tail)
    {
        byte[] prefix=new byte[Prefix];
        switch (Length)
        {
            case SizeField.U8: prefix[0]=checked((byte)body.Length); break;
            case SizeField.U16BE: WriteUInt16BigEndian(prefix,checked((ushort)body.Length)); break;
            case SizeField.U16LE: WriteUInt16LittleEndian(prefix,checked((ushort)body.Length)); break;
        }
        return [..header,..prefix,..body,..Digest(body),..tail];
    }
}
