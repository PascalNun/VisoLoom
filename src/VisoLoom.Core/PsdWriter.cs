using System.Buffers.Binary;
using System.Text;

namespace VisoLoom.Core;

// PSD v1 stores each colour plane separately. Stream the uncompressed rows to
// avoid keeping another copy of the full layer stack in memory.
internal static class PsdWriter
{
    public static void Write(Stream stream, PixelSize size, IReadOnlyList<RasterLayer> layers,
        byte[] composite, CancellationToken token)
    {
        stream.Write("8BPS"u8);
        Short(1);
        stream.Write(new byte[6]);
        Short(4);
        Int(size.Height);
        Int(size.Width);
        Short(8);
        Short(3); // RGB
        Int(0); // Colour mode data
        Int(0); // Image resources

        var row = new byte[size.Width];
        Block(() =>
        {
            Block(() =>
            {
                Short(-layers.Count); // The fourth merged channel contains transparency.
                foreach (var layer in layers) Record(layer);
                foreach (var layer in layers) Pixels(layer.Rgba, merged: false);
            });
            Int(0); // Global mask
        });
        Pixels(composite, merged: true);

        void Record(RasterLayer layer)
        {
            Int(0);
            Int(0);
            Int(size.Height);
            Int(size.Width);
            Short(4);
            for (int c = 0; c < 4; c++)
            {
                Short(c == 3 ? -1 : c);
                Int((int)size.Pixels + 2);
            }
            stream.Write("8BIMnorm"u8);
            stream.WriteByte(255);
            stream.WriteByte(0);
            stream.WriteByte(layer.Visible ? (byte)0 : (byte)2);
            stream.WriteByte(0);
            Block(() =>
            {
                Int(0); // Mask
                Int(0); // Blending ranges
                byte[] legacy = Encoding.ASCII.GetBytes(layer.Name);
                stream.WriteByte((byte)legacy.Length);
                stream.Write(legacy);
                stream.Write(new byte[3 - legacy.Length % 4]);
                stream.Write("8BIMluni"u8);
                Block(() =>
                {
                    Int(layer.Name.Length);
                    stream.Write(Encoding.BigEndianUnicode.GetBytes(layer.Name));
                    if (layer.Name.Length % 2 != 0) Short(0);
                });
            });
        }

        void Pixels(byte[] rgba, bool merged)
        {
            for (int c = 0; c < 4; c++)
            {
                if (!merged || c == 0) Short(0); // Raw compression
                for (int y = 0; y < size.Height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    int start = y * size.Width * 4 + c;
                    for (int x = 0; x < row.Length; x++)
                        row[x] = rgba[start + x * 4];
                    stream.Write(row);
                }
            }
        }

        void Block(Action write)
        {
            long lengthAt = stream.Position;
            Int(0);
            write();
            long end = stream.Position;
            stream.Position = lengthAt;
            Int(checked((int)(end - lengthAt - 4)));
            stream.Position = end;
        }

        void Short(int value)
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(bytes, checked((short)value));
            stream.Write(bytes);
        }

        void Int(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            stream.Write(bytes);
        }
    }
}
