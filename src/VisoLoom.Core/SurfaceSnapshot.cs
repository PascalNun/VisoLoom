using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace VisoLoom.Core;

// Store the measured depths before contrast adjustment. The ID table is local to this frame.
public sealed record SurfaceSnapshot(PixelSize Size, ushort[] Ids, double[] Depths, string[] Names)
{
    public const int MaximumBytes = 84 * 1024 * 1024;

    public byte[] Encode(Guid scene, PixelSize frame)
    {
        Validate();
        using var buffer = new MemoryStream();
        using (var zip = new ZLibStream(buffer, CompressionLevel.Fastest, true))
        using (var writer = new BinaryWriter(zip))
        {
            writer.Write("VLM1"u8);
            writer.Write(scene.ToByteArray());
            writer.Write(frame.Width);
            writer.Write(frame.Height);
            writer.Write(Size.Width);
            writer.Write(Size.Height);
            writer.Write(Names.Length);
            foreach (string name in Names)
            {
                var bytes = Encoding.UTF8.GetBytes(name);
                if (bytes.Length > 4096) throw new InvalidDataException("A material name is too long to save.");
                writer.Write((ushort)bytes.Length);
                writer.Write(bytes);
            }
            writer.Write(MemoryMarshal.AsBytes(Ids.AsSpan()));
            writer.Write(MemoryMarshal.AsBytes(Depths.AsSpan()));
        }
        if (buffer.Length > MaximumBytes) throw new InvalidDataException("Surface data exceeds the storage limit.");
        return buffer.ToArray();
    }

    public static SurfaceSnapshot Decode(byte[] bytes, Guid scene, PixelSize frame)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Surface data exceeds the storage limit.");
        using var source = new MemoryStream(bytes, false);
        using var zip = new ZLibStream(source, CompressionMode.Decompress);
        using var reader = new BinaryReader(zip);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("VLM1"u8) ||
            !reader.ReadBytes(16).AsSpan().SequenceEqual(scene.ToByteArray()) ||
            reader.ReadInt32() != frame.Width || reader.ReadInt32() != frame.Height)
            throw new InvalidDataException("The saved maps do not belong to this render.");
        var size = new PixelSize(reader.ReadInt32(), reader.ReadInt32());
        ResolutionPlanner.ValidateSize(size, SurfaceMaps.MaxPixels);
        int count = reader.ReadInt32();
        if (count is < 1 or > 1025) throw new InvalidDataException("Invalid material table.");
        var names = new string[count];
        for (int i = 0; i < count; i++)
        {
            int length = reader.ReadUInt16();
            if (length > 4096) throw new InvalidDataException("Invalid material name.");
            names[i] = Encoding.UTF8.GetString(reader.ReadBytes(length));
        }
        var result = new SurfaceSnapshot(size, new ushort[size.Pixels], new double[size.Pixels], names);
        zip.ReadExactly(MemoryMarshal.AsBytes(result.Ids.AsSpan()));
        zip.ReadExactly(MemoryMarshal.AsBytes(result.Depths.AsSpan()));
        if (zip.ReadByte() != -1) throw new InvalidDataException("Unexpected data after the saved maps.");
        result.Validate();
        return result;
    }

    private void Validate()
    {
        ResolutionPlanner.ValidateSize(Size, SurfaceMaps.MaxPixels);
        if (!BitConverter.IsLittleEndian || Ids.Length != Size.Pixels || Depths.Length != Size.Pixels ||
            Names.Length is < 1 or > 1025)
            throw new InvalidDataException("Invalid surface data.");
        for (int i = 0; i < Ids.Length; i++)
            if (Ids[i] > Names.Length || !double.IsFinite(Depths[i]))
                throw new InvalidDataException("Invalid surface sample.");
    }
}
