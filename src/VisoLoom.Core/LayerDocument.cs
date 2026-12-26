using System.IO.Compression;
using System.Xml.Linq;

namespace VisoLoom.Core;

// Full canvas, straight RGBA8. The first layer is the bottom of the stack.
public sealed record RasterLayer(string Name, byte[] Rgba, bool Visible = true);

public static class LayerDocument
{
    public const int MaxLayerPixels = 16_777_216;
    public const int MaxTotalPixels = 67_108_864;
    public const int MaxLayers = 128;

    public static void Write(string path, PixelSize size, IReadOnlyList<RasterLayer> layers, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ResolutionPlanner.ValidateSize(size, MaxLayerPixels);
        if (layers.Count is 0 or > MaxLayers || layers.Count * size.Pixels > MaxTotalPixels)
            throw new ArgumentException("Choose fewer layers or reduce the image size.");
        foreach (var layer in layers)
        {
            if (layer.Rgba.LongLength != size.Pixels * 4)
                throw new ArgumentException("All layers must match the document size.");
            if (string.IsNullOrWhiteSpace(layer.Name) || layer.Name.Length > 255)
                throw new ArgumentException("Choose layer names between 1 and 255 characters.");
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        string stage = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ".visoloom-" + Guid.NewGuid().ToString("N"));
        if (extension is ".psd" or ".ora")
        {
            var composite = Composite(layers, token);
            var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (stream)
                {
                    if (extension == ".psd")
                        PsdWriter.Write(stream, size, layers, composite, token);
                    else
                        WriteOpenRaster(stream, size, layers, composite, token);
                }
                token.ThrowIfCancellationRequested();
                File.Move(stage, path);
            }
            catch
            {
                File.Delete(stage);
                throw;
            }
            return;
        }

        Directory.CreateDirectory(stage);
        try
        {
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                string label = new string(layer.Name.Take(60).Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '-').ToArray()).Trim();
                File.WriteAllBytes(Path.Combine(stage, $"{i + 1:D3} - {label}.png"),
                    MapPng.Encode(size.Width, size.Height, 8, 4, layer.Rgba, token: token));
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, path);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static void WriteOpenRaster(Stream stream, PixelSize size, IReadOnlyList<RasterLayer> layers,
        byte[] composite, CancellationToken token)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        using (var mime = Entry("mimetype")) mime.Write("image/openraster"u8);
        var stack = new XElement("stack");
        var image = new XElement("image", new XAttribute("version", "0.0.3"),
            new XAttribute("w", size.Width), new XAttribute("h", size.Height), stack);
        // OpenRaster lists the topmost layer first.
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            var layer = layers[i];
            string src = $"data/{i}.png";
            stack.Add(new XElement("layer", new XAttribute("src", src), new XAttribute("name", layer.Name),
                new XAttribute("visibility", layer.Visible ? "visible" : "hidden")));
            using var file = Entry(src);
            file.Write(MapPng.Encode(size.Width, size.Height, 8, 4, layer.Rgba, token: token));
        }
        using (var xml = Entry("stack.xml")) image.Save(xml);
        using (var merged = Entry("mergedimage.png"))
            merged.Write(MapPng.Encode(size.Width, size.Height, 8, 4, composite, token: token));
        double scale = Math.Min(1, 256d / Math.Max(size.Width, size.Height));
        var small = new PixelSize(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale)));
        using var thumb = Entry("Thumbnails/thumbnail.png");
        thumb.Write(MapPng.Encode(size.Width, size.Height, 8, 4, composite, small, token));

        Stream Entry(string name) => archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
    }

    private static byte[] Composite(IReadOnlyList<RasterLayer> layers, CancellationToken token)
    {
        var result = new byte[layers[0].Rgba.Length];
        foreach (var layer in layers)
        {
            if (!layer.Visible) continue;
            var top = layer.Rgba;
            for (int i = 0; i < top.Length; i += 4)
            {
                if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
                int opacity = top[i + 3];
                if (opacity == 0) continue;
                int under = result[i + 3] * (255 - opacity);
                int alpha = opacity * 255 + under;
                for (int j = i; j < i + 3; j++)
                    result[j] = (byte)((top[j] * opacity * 255 + result[j] * under + alpha / 2) / alpha);
                result[i + 3] = (byte)((alpha + 127) / 255);
            }
        }
        return result;
    }
}
