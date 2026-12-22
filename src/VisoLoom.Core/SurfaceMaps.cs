using System.Buffers.Binary;

namespace VisoLoom.Core;

public enum DepthMode { Automatic, Full, Centre }

public sealed record SurfaceMap(byte[] Preview, byte[] Export, double Near = 0, double Far = 0, int Clipped = 0);

public static class SurfaceMaps
{
    public const int MaxPixels = 8_388_608;

    public static SurfaceMap Depth(PixelSize size, ushort[] ids, double[] z, DepthMode mode, PixelSize? destination = null)
    {
        Validate(size, ids);
        if (z.Length != ids.Length) throw new ArgumentException("Depth and ID dimensions differ.");
        double near = double.PositiveInfinity, far = double.NegativeInfinity;
        int stride = (ids.Length + 99999) / 100000;
        var samples = new List<double>();
        for (int i = 0; i < ids.Length; i++)
        {
            if (ids[i] == 0) continue;
            if (!double.IsFinite(z[i])) throw new ArgumentException("Invalid surface depth.");
            near = Math.Min(near, z[i]);
            far = Math.Max(far, z[i]);
            if (mode == DepthMode.Automatic && i % stride == 0) samples.Add(z[i]);
            if (mode != DepthMode.Centre) continue;
            int x = i % size.Width, y = i / size.Width;
            if (x >= size.Width / 4 && x < size.Width * 3 / 4 && (x - size.Width / 4) % stride == 0 &&
                y >= size.Height / 4 && y < size.Height * 3 / 4)
                samples.Add(z[i]);
        }
        if (near > far) throw new ArgumentException("No measured surfaces.");
        (near, far) = Range(samples, near, far, mode);
        var preview = new byte[ids.Length];
        var pixels = new byte[ids.Length * 2];
        int clipped = 0;
        for (int i = 0; i < ids.Length; i++)
        {
            if (ids[i] == 0) continue;
            if (z[i] < near || z[i] > far) clipped++;
            double value = near == far ? 1 : Math.Clamp((far - z[i]) / (far - near), 0, 1);
            // Reserve zero for background. Lift shadows only in the on-screen preview.
            ushort code = (ushort)(1 + Math.Round(value * 65534));
            BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(2 * i), code);
            preview[i] = (byte)(40 + Math.Round(code * 215.0 / 65535));
        }
        return new(MapPng.Encode(size.Width, size.Height, 8, 1, preview),
            MapPng.Encode(size.Width, size.Height, 16, 1, pixels, destination), near, far, clipped);
    }

    private static (double, double) Range(List<double> samples, double near, double far, DepthMode mode)
    {
        if (samples.Count < 50 || near == far) return (near, far);
        samples.Sort();
        int trim = samples.Count / 50;
        double low = samples[trim], high = samples[^(trim + 1)];
        double margin = (high - low) * .05;
        if (margin <= 0) return (near, far);
        low = Math.Max(near, low - margin);
        high = Math.Min(far, high + margin);
        if (mode == DepthMode.Centre) return (low, high);

        // Separate remote scenery only across a large gap behind most visible samples.
        int split = (int)Math.Ceiling(samples.Count * .6);
        for (int i = split + 1; i < samples.Count; i++)
            if (samples[i] - samples[i - 1] > samples[split] - samples[split - 1]) split = i;
        double front = samples[split - 1];
        if (samples[split] - front > .25 * (far - near) && front > low)
            high = Math.Min(high, front + .05 * (front - low));
        return far - near <= 1.5 * (high - low) ? (near, far) : (low, high);
    }

    public static SurfaceMap Materials(PixelSize size, ushort[] ids, IReadOnlySet<ushort>? selection = null, PixelSize? destination = null)
    {
        Validate(size, ids);
        int channels = selection is null ? 3 : 1;
        var pixels = new byte[ids.Length * channels];
        for (int i = 0; i < ids.Length; i++)
        {
            if (selection is not null)
            {
                if (ids[i] != 0 && selection.Contains(ids[i])) pixels[i] = 255;
                continue;
            }
            // Odd multiplier gives each ID a unique colour in the low 24 bits.
            uint rgb = unchecked(ids[i] * 0x9E3779u + 0x172131u);
            pixels[i * 3] = (byte)(rgb >> 16);
            pixels[i * 3 + 1] = (byte)(rgb >> 8);
            pixels[i * 3 + 2] = (byte)rgb;
        }
        var png = MapPng.Encode(size.Width, size.Height, 8, channels, pixels, destination);
        return new(png, png);
    }

    private static void Validate(PixelSize size, ushort[] ids)
    {
        if (size.Width <= 0 || size.Height <= 0 || size.Pixels > MaxPixels || ids.Length != size.Pixels)
            throw new ArgumentException("Invalid map dimensions.");
    }
}
