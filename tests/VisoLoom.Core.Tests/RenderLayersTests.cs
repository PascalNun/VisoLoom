using System.Buffers.Binary;
using System.IO.Compression;
using Xunit;

namespace VisoLoom.Core.Tests;

public sealed class RenderLayersTests : IDisposable
{
    private readonly DirectoryInfo parent = Directory.CreateTempSubdirectory("visoloom-layers-");
    private readonly PixelSize frame = new(4, 2);

    [Fact]
    public void ExportsSeparateAssignmentsAtRenderSizeAndKeepsExistingExports()
    {
        string first = Export();
        string second = Export();
        Assert.NotEqual(first, second);
        Assert.Equal(2, parent.GetDirectories().Length);
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(first, "Render.png")));
        Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(Path.Combine(first, "Source.png")));
        string[] masks = Directory.GetFiles(Path.Combine(first, "Masks")).Order().ToArray();
        Assert.Equal(2, masks.Length);
        Assert.Equal("001 - Steel-Frame.png", Path.GetFileName(masks[0]));
        Assert.Equal("002 - Steel-Frame.png", Path.GetFileName(masks[1]));
        Assert.Equal(new byte[] { 0, 255, 255, 0, 0, 0, 255, 255, 0, 0 }, Pixels(masks[0], 8));
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255, 0, 0, 0, 255, 255 }, Pixels(masks[1], 8));
        Assert.Equal(18, Pixels(Path.Combine(first, "Depth.png"), 16).Length);
        Assert.Equal(26, Pixels(Path.Combine(first, "Material IDs.png"), 8).Length);
    }

    [Fact]
    public void CancellationRemovesOnlyTheUnfinishedSet()
    {
        var complete = Export();
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => Export(cancel.Token, _ => cancel.Cancel()));
        Assert.Equal(complete, Assert.Single(parent.GetFileSystemInfos()).FullName);
    }

    [Fact]
    public void DocumentFailureDoesNotPublishAPartialFolder()
    {
        using var render = new MemoryStream([1, 2]);
        using var source = new MemoryStream([3, 4]);
        Assert.Throws<IOException>(() => RenderLayers.Write(parent.FullName, render, source, new(2, 1),
            frame, [1, 2], [1, 2], ["Steel", "Concrete"], default, writeDocuments: stage =>
            {
                Assert.True(File.Exists(Path.Combine(stage, "Depth.png")));
                File.WriteAllBytes(Path.Combine(stage, "Layers.psd"), [0]);
                throw new IOException("Disk full");
            }));
        Assert.Empty(parent.GetFileSystemInfos());
    }

    private string Export(CancellationToken token = default, Action<int>? progress = null)
    {
        using var render = new MemoryStream([1, 2]);
        using var source = new MemoryStream([3, 4]);
        return RenderLayers.Write(parent.FullName, render, source, new(2, 1), frame,
            [1, 2], [5, 10], ["Steel/Frame", "Steel/Frame"], token, progress);
    }

    private byte[] Pixels(string path, int bits)
    {
        var png = File.ReadAllBytes(path);
        Assert.Equal(frame.Width, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(frame.Height, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Equal(bits, png[24]);
        using var stream = new ZLibStream(new MemoryStream(png, 41, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33))), CompressionMode.Decompress);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    public void Dispose() => parent.Delete(recursive: true);
}
