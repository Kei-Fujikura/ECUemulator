using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UartHost481
{
    // Host-side codec for Packet.xlsx only. No reference to the simulator or Excel.
    internal static class PacketSample
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private static void WriteBigEndian(BinaryWriter writer, int value)
        {
            writer.Write((byte)((value >> 8) & 255));
            writer.Write((byte)(value & 255));
        }

        private static int ReadBigEndian(BinaryReader reader)
        {
            return reader.ReadByte() * 256 + reader.ReadByte();
        }

        private static byte[] Fields()
        {
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write(4000000000u);           // Sequence, UInt32 LE
                WriteBigEndian(writer, -125);        // Temperature, Int16 BE
                writer.Write(13.25f);                // Voltage, Float32 LE
                WriteBigEndian(writer, 3210);        // Speed, UInt16 BE
                writer.Write(-123456);               // Position, Int32 LE
                writer.Write((byte)0x08);            // Enabled=0, Fault=1
                var label = Utf8.GetBytes("試験A");
                writer.Write(checked((byte)label.Length));
                writer.Write(label);
                var blob = new byte[] { 0, 3, 255, 85 };
                writer.Write(checked((ushort)blob.Length));
                writer.Write(blob);
                return buffer.ToArray();
            }
        }

        private static byte[] Frame(byte opcode, byte[] fields, bool reply)
        {
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                WriteBigEndian(writer, reply ? 0x55AA : 0xAA55);
                WriteBigEndian(writer, checked((ushort)(fields.Length + 1)));
                writer.Write(opcode);
                writer.Write(fields);
                byte xor = opcode;
                foreach (var b in fields) xor ^= b;
                writer.Write(xor);
                writer.Write((byte)3);
                return buffer.ToArray();
            }
        }

        private static byte[] Exact(BinaryReader reader, int count)
        {
            var bytes = reader.ReadBytes(count);
            if (bytes.Length != count) throw new EndOfStreamException();
            return bytes;
        }

        private static void Show(byte[] response)
        {
            using (var reader = new BinaryReader(new MemoryStream(response)))
            {
                if (ReadBigEndian(reader) != 0x55AA || ReadBigEndian(reader) != response.Length - 6)
                    throw new InvalidDataException("Header or length");
                byte xor = 0;
                for (int i = 4; i < response.Length - 2; i++) xor ^= response[i];
                if (xor != response[response.Length - 2] || response[response.Length - 1] != 3 ||
                    reader.ReadByte() != 0x90) throw new InvalidDataException("XOR, terminator or opcode");
                uint sequence = reader.ReadUInt32();
                short temperature = unchecked((short)ReadBigEndian(reader));
                float voltage = reader.ReadSingle();
                int speed = ReadBigEndian(reader);
                int position = reader.ReadInt32();
                byte flags = reader.ReadByte();
                string label = Utf8.GetString(Exact(reader, reader.ReadByte()));
                var blob = Exact(reader, reader.ReadUInt16());
                if (reader.BaseStream.Position != response.Length - 2) throw new InvalidDataException("Extra data");
                Console.WriteLine("Seq={0} Temp={1:F1} C Voltage={2} V Speed={3} rpm Position={4}",
                    sequence, temperature / 10.0, voltage, speed, position);
                Console.WriteLine("Enabled={0} Fault={1} Label={2} Blob={3}",
                    (flags & 1) != 0, (flags & 8) != 0, label, VirtualUartClient481.Hex(blob));
            }
        }

        public static async Task RunAsync(VirtualUartClient481 uart, CancellationToken token)
        {
            var timeout = TimeSpan.FromSeconds(2);
            async Task<byte[]> Send(byte code, byte[] data)
            {
                byte[] tx = Frame(code, data, false);
                Console.WriteLine("TX " + VirtualUartClient481.Hex(tx));
                byte[] rx = await uart.RequestAsync("UART2", tx, timeout, token);
                Console.WriteLine("RX " + VirtualUartClient481.Hex(rx));
                return rx;
            }
            async Task Expect(byte code, byte[] data, byte[] expected)
            {
                byte[] actual = await Send(code, data);
                if (VirtualUartClient481.Hex(actual) != VirtualUartClient481.Hex(expected))
                    throw new InvalidDataException("Unexpected response. Check Packet.xlsx and Active state.");
            }
            var empty = new byte[0];
            Show(await Send(0x10, empty));
            var fields = Fields();
            await Expect(0x20, fields, Frame(0xA0, fields, true));
            var bad = (byte[])fields.Clone();
            bad[0] ^= 1;                         // Change the first field.
            bad[bad.Length - 6] = 5;             // Declare 5 bytes but supply 4. Outer XOR remains valid.
            await Expect(0x20, bad, Frame(0xFF, new byte[] { 2 }, true));
            byte[] readback = await Send(0x10, empty);
            Show(readback);
            if (VirtualUartClient481.Hex(readback) != VirtualUartClient481.Hex(Frame(0x90, fields, true)))
                throw new InvalidDataException("Partial write after invalid packet");
            var text = await uart.RequestAsync("UART1", Utf8.GetBytes("INFO?\r\n"), timeout, token);
            Console.WriteLine("UART1 " + Utf8.GetString(text).TrimEnd());
            if (Utf8.GetString(text) != "試験A,4000000000,13.25,0003FF55\r\n") throw new InvalidDataException("INFO?");
            Console.WriteLine("Packet round trip and rollback OK");
        }
    }
}
