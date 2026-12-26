using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace VisoLoom.Core.Tests;

public sealed class LayerDocumentTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("visoloom-layers-");
    private readonly PixelSize frame = new(2, 1);
    private readonly RasterLayer[] layers =
    [
        new("Base", [255, 0, 0, 255, 0, 0, 0, 0]),
        new("Glass & métal", [0, 0, 255, 128, 12, 34, 56, 128]),
        new("Depth", [0, 0, 0, 255, 0, 0, 0, 255], false)
    ];

    [Fact]
    public void OpenRasterStoresTransparentLayersTopFirstAndCompositesVisiblePixelsOnly()
    {
        string path = Write("Drawing.ora");
        using var archive = ZipFile.OpenRead(path);
        Assert.Equal("mimetype", archive.Entries[0].FullName);
        using var mime = new StreamReader(archive.Entries[0].Open());
        Assert.Equal("image/openraster", mime.ReadToEnd());
        using var xml = archive.GetEntry("stack.xml")!.Open();
        var stack = XElement.Load(xml).Descendants("layer").ToArray();
        Assert.Equal(layers.Reverse().Select(l => l.Name), stack.Select(e => (string?)e.Attribute("name")));
        Assert.Equal("hidden", (string?)stack[0].Attribute("visibility"));
        using var hidden = archive.GetEntry((string)stack[0].Attribute("src")!)!.Open();
        Assert.Equal(layers[2].Rgba, Row(hidden));
        using var merged = archive.GetEntry("mergedimage.png")!.Open();
        Assert.Equal(new byte[] { 127, 0, 128, 255, 12, 34, 56, 128 }, Row(merged));
    }

    [Fact]
    public void PsdStoresFullCanvasPlanesWithTransparencyAndUnicodeNames()
    {
        var file = File.ReadAllBytes(Write("Drawing.PSD"));
        Assert.True(file.AsSpan().StartsWith("8BPS"u8));
        Assert.Equal(4, BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(12)));
        Assert.Equal(-3, BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(42)));
        Assert.True(file.AsSpan().IndexOf(Encoding.BigEndianUnicode.GetBytes(layers[1].Name)) > 0);
        int merged = 38 + BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(34));
        Assert.Equal(new byte[] { 0, 0, 127, 12, 0, 34, 128, 56, 255, 128 }, file[merged..]);
    }

    [Fact]
    public void PngLayerNamesStayInsideFolderEvenWhenLabelsCollide()
    {
        layers[0] = layers[0] with { Name = "../Steel" };
        layers[1] = layers[1] with { Name = "../Steel" };
        string path = Write("Drawing");
        var files = Directory.GetFiles(path).Order().ToArray();
        Assert.Equal(3, files.Length);
        using var layer = File.OpenRead(files[1]);
        Assert.Equal(layers[1].Rgba, Row(layer));
    }

    [Theory]
    [InlineData("Drawing.ora")]
    [InlineData("Drawing.psd")]
    [InlineData("Drawing")]
    public void PublishingNeverReplacesExistingFilesOrLeavesStagingData(string name)
    {
        string path = Write(name);
        Assert.Throws<IOException>(() => Write(name));
        Assert.Throws<OperationCanceledException>(() => Write("Cancelled" + name, new CancellationToken(true)));
        layers[1] = new("Broken", [0]);
        Assert.Throws<ArgumentException>(() => Write("Broken" + name));
        Assert.Equal(path, Assert.Single(folder.GetFileSystemInfos()).FullName);
    }

    private static byte[] Row(Stream png)
    {
        var header = new byte[41];
        png.ReadExactly(header);
        Assert.Equal(6, header[25]);
        Assert.True(header.AsSpan(37).SequenceEqual("IDAT"u8));
        using var z = new ZLibStream(png, CompressionMode.Decompress);
        Assert.Equal(0, z.ReadByte());
        var bytes = new byte[8];
        z.ReadExactly(bytes);
        return bytes;
    }

    private string Write(string name, CancellationToken token = default)
    {
        string path = Path.Combine(folder.FullName, name);
        LayerDocument.Write(path, frame, layers, token);
        return path;
    }

    public void Dispose() => folder.Delete(recursive: true);
}
