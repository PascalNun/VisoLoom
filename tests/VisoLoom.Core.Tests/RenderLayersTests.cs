using System.Buffers.Binary;
using System.IO.Compression;
using Xunit;

namespace VisoLoom.Core.Tests;

public sealed class RenderLayersTests : IDisposable
{
    private readonly DirectoryInfo parent = Directory.CreateTempSubdirectory("visoloom-layers-");
    private static readonly PixelSize frame = new(4, 2);
    private readonly SurfaceSnapshot maps = new(new(2, 1), [1, 2], [5, 10], ["Steel/Frame", "Steel/Frame"]);
    private readonly RasterLayer[] layers =
    [
        new("Rhino view", new byte[frame.Pixels * 4]),
        new("Render", new byte[frame.Pixels * 4])
    ];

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
    public void FolderWithoutMapsContainsOnlyRenderAndSource()
    {
        using var render = new MemoryStream([1, 2]);
        using var source = new MemoryStream([3, 4]);
        string folder = RenderLayers.WriteFolder(parent.FullName, render, source, frame, null, default);
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(folder, "Render.png")));
        Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(Path.Combine(folder, "Source.png")));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        Assert.Empty(Directory.GetDirectories(folder));
        Assert.Equal(folder, Assert.Single(parent.GetFileSystemInfos()).FullName);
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
    public void MapsThatDoNotMatchTheirMaterialsDoNotPublishAPartialFolder()
    {
        using var render = new MemoryStream([1, 2]);
        using var source = new MemoryStream([3, 4]);
        Assert.Throws<ArgumentException>(() => RenderLayers.WriteFolder(parent.FullName, render, source, frame,
            maps with { Ids = [1, 3] }, default));
        Assert.Empty(parent.GetFileSystemInfos());
    }

    [Theory]
    [InlineData("Result.psd")]
    [InlineData("Result.ora")]
    public void DocumentExportWritesOnlyTheChosenFile(string name)
    {
        string path = Path.Combine(parent.FullName, name);
        RenderLayers.WriteDocument(path, frame, layers, null, default);
        Assert.True(File.Exists(path));
        Assert.Equal(name, Assert.Single(parent.GetFileSystemInfos()).Name);
    }

    [Fact]
    public void DocumentExportCanAddA16BitDepthSidecarAlongside()
    {
        string path = Path.Combine(parent.FullName, "Result.psd");
        byte[] depth = RenderLayers.DepthPng(maps, frame);
        RenderLayers.WriteDocument(path, frame, layers, depth, default);
        string sidecar = Path.Combine(parent.FullName, "Result-depth.png");
        Assert.Equal(depth, File.ReadAllBytes(sidecar));
        Assert.Equal(18, Pixels(sidecar, 16).Length);
        Assert.True(File.Exists(path));
        Assert.Equal(2, parent.GetFileSystemInfos().Length);
    }

    [Fact]
    public void ExistingDepthSidecarBlocksTheDocumentExport()
    {
        string path = Path.Combine(parent.FullName, "Result.ora");
        string sidecar = Path.Combine(parent.FullName, "Result-depth.png");
        File.WriteAllBytes(sidecar, [9, 9]);
        Assert.Throws<IOException>(() => RenderLayers.WriteDocument(path, frame, layers,
            RenderLayers.DepthPng(maps, frame), default));
        Assert.Equal(new byte[] { 9, 9 }, File.ReadAllBytes(sidecar));
        Assert.False(File.Exists(path));
        Assert.Equal(sidecar, Assert.Single(parent.GetFileSystemInfos()).FullName);
    }

    private string Export(CancellationToken token = default, Action<int>? progress = null)
    {
        using var render = new MemoryStream([1, 2]);
        using var source = new MemoryStream([3, 4]);
        return RenderLayers.WriteFolder(parent.FullName, render, source, frame, maps, token, progress);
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
