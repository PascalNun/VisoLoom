using System.Buffers.Binary;
using System.IO.Compression;
using Xunit;

namespace VisoLoom.Core.Tests;

public sealed class SurfaceMapTests
{
    [Fact]
    public void DepthReservesZeroAndWritesBigEndianSixteenBitSamples()
    {
        var map = SurfaceMaps.Depth(new(2, 2), [0, 1, 2, 1], [0, 10, 15, 20], DepthMode.Full);
        Assert.Equal(16, map.Export[24]);
        Assert.Equal(0, map.Export[25]);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255, 0, 128, 0, 0, 1 }, Rows(map.Export));
        Assert.Equal(8, map.Preview[24]);
        var plane = SurfaceMaps.Depth(new(1, 1), [1], [20], DepthMode.Automatic);
        Assert.Equal(new byte[] { 0, 255, 255 }, Rows(plane.Export));
    }

    [Fact]
    public void AutomaticRangeKeepsBuildingContrastWithoutLosingFullScene()
    {
        ushort[] ids = Enumerable.Repeat((ushort)1, 140).ToArray();
        double[] depths = Enumerable.Range(100, 100).Concat(Enumerable.Range(5000, 40)).Select(i => (double)i).ToArray();
        var auto = SurfaceMaps.Depth(new(14, 10), ids, depths, DepthMode.Automatic);
        Assert.InRange(auto.Far, 199, 210);
        Assert.Equal(40, auto.Clipped);
        var full = SurfaceMaps.Depth(new(14, 10), ids, depths, DepthMode.Full);
        Assert.Equal(5039, full.Far);
        Assert.Equal(0, full.Clipped);
    }

    [Fact]
    public void MaskCombinesOnlySelectedIdsAndNeverIncludesBackground()
    {
        ushort[] ids = [0, 1, 257, 2];
        var mask = SurfaceMaps.Materials(new(4, 1), ids, new HashSet<ushort> { 0, 1, 257 });
        Assert.Equal(new byte[] { 0, 0, 255, 255, 0 }, Rows(mask.Export));
        var colors = Rows(SurfaceMaps.Materials(new(4, 1), ids).Export);
        Assert.NotEqual(colors[4..7], colors[7..10]);
        Assert.Throws<ArgumentException>(() => SurfaceMaps.Depth(new(4, 1), ids, [1], DepthMode.Full));
    }

    private static byte[] Rows(byte[] png)
    {
        int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        using var stream = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }
}
