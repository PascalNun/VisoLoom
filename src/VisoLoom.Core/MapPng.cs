using System.IO.Compression;
using System.Buffers.Binary;

namespace VisoLoom.Core;

internal static class MapPng
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(int width, int height, int bits, int channels, byte[] pixels, PixelSize? destination = null,
        CancellationToken token = default)
    {
        if (width <= 0 || height <= 0 || (long)width * height > (channels == 4 ? LayerDocument.MaxLayerPixels : SurfaceMaps.MaxPixels))
            throw new ArgumentOutOfRangeException(nameof(width), "Invalid map dimensions.");

        bool gray = channels == 1 && (bits == 8 || bits == 16);
        bool rgb = channels is 3 or 4 && bits == 8;
        if (!gray && !rgb)
            throw new NotSupportedException("Supported formats are grayscale 8/16-bit and RGB/RGBA 8-bit.");

        int bytesPerPixel = channels * (bits / 8);
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != (long)width * height * bytesPerPixel)
            throw new ArgumentException("Pixel buffer length does not match width, height, bits and channels.", nameof(pixels));

        PixelSize size = destination ?? new(width, height);
        ResolutionPlanner.ValidateSize(size, ResolutionPlanner.ExportPixelLimit);
        using var output = new MemoryStream();
        output.Write(Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, size.Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), size.Height);
        header[8] = (byte)bits;
        header[9] = (byte)(gray ? 0 : channels == 4 ? 6 : 2);
        WriteChunk(output, "IHDR"u8, header);

        // Input samples are big-endian like PNG stores them, so rows copy
        // verbatim; each scanline only gains a filter type byte of 0.
        int stride = width * bytesPerPixel;
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            // Expand one row at a time for large exports. Nearest sampling preserves hard mask edges.
            byte[] row = new byte[size.Width * bytesPerPixel];
            int last = -1;
            for (int y = 0; y < size.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                int source = (2 * y + 1) * height / (2 * size.Height);
                zlib.WriteByte(0);
                if (size.Width == width)
                {
                    zlib.Write(pixels, source * stride, stride);
                    continue;
                }
                if (last != source)
                {
                    for (int x = 0; x < size.Width; x++)
                    {
                        int column = (2 * x + 1) * width / (2 * size.Width);
                        pixels.AsSpan(source * stride + column * bytesPerPixel, bytesPerPixel)
                            .CopyTo(row.AsSpan(x * bytesPerPixel));
                    }
                    last = source;
                }
                zlib.Write(row);
            }
        }
        WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND"u8, Array.Empty<byte>());

        return output.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> data)
    {
        var word = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        output.Write(typeBytes);
        output.Write(data);
        uint crc = UpdateCrc(0xFFFFFFFFu, typeBytes);
        crc = UpdateCrc(crc, data);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        output.Write(word);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> buffer)
    {
        foreach (byte b in buffer)
            crc = CrcTable[(int)((crc ^ b) & 0xFFu)] ^ (crc >> 8);
        return crc;
    }

    // Reflected CRC-32, polynomial 0xEDB88320, as PNG requires.
    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (int i = 0; i < table.Length; i++)
        {
            uint c = (uint)i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
