using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using VisoLoom.Core;
using VisoLoom.Providers;

namespace VisoLoom.Plugin;

internal static class LayerFiles
{
    // Seedream returns crops in base-image coordinates. Google returns full canvases.
    public static string Separate(string parent, byte[] original, IReadOnlyList<LayerImage> images, CancellationToken token)
    {
        var layers = new List<RasterLayer>();
        PixelSize size = default;
        foreach (var image in images)
        {
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(image.Data, false);
            using var bitmap = new Bitmap(stream);
            if (layers.Count == 0)
            {
                size = new(bitmap.Width, bitmap.Height);
                ResolutionPlanner.ValidateSize(size, SurfaceMaps.MaxPixels);
            }
            var rect = image.Width == 0 ? new Rectangle(0, 0, bitmap.Width, bitmap.Height)
                : new Rectangle(image.X, image.Y, image.Width, image.Height);
            if (rect.X < 0 || rect.Y < 0 || rect.Width <= 0 || rect.Height <= 0 ||
                rect.Width > size.Width - rect.X || rect.Height > size.Height - rect.Y ||
                image.Width == 0 && (bitmap.Width != size.Width || bitmap.Height != size.Height))
                throw new InvalidDataException("A returned layer does not fit the background image.");
            var pixels = Pixels(bitmap, size, rect);
            layers.Add(new(image.Name, pixels));
        }

        // Seedream can include an opaque paper plate above the background.
        if (!layers.Skip(1).Any(layer => HasCutout(layer.Rgba)))
            throw new InvalidDataException("The provider did not return any transparent cutouts.");

        string suffix = Guid.NewGuid().ToString("N");
        string target = Path.Combine(parent, $"VisoLoom layers {DateTime.Now:yyyy-MM-dd HH-mm-ss} {suffix[..6]}");
        string stage = Path.Combine(parent, ".visoloom-" + suffix);
        Directory.CreateDirectory(stage);
        try
        {
            File.WriteAllBytes(Path.Combine(stage, "Original.png"), original);
            LayerDocument.Write(Path.Combine(stage, "Layers"), size, layers, token);
            Documents(stage, size, layers, token);
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
            return target;
        }
        catch
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            throw;
        }
    }

    private static bool HasCutout(byte[] rgba)
    {
        bool clear = false, painted = false;
        for (int i = 3; i < rgba.Length; i += 4)
        {
            clear |= rgba[i] == 0;
            painted |= rgba[i] != 0;
            if (clear && painted) return true;
        }
        return false;
    }

    public static void RenderDocument(string path, ComparisonSnapshot pair, SurfaceSnapshot? maps,
        bool includeMaps, bool saveDepth, CancellationToken token, Action<int>? progress = null)
    {
        if ((includeMaps || saveDepth) && maps is null)
            throw new InvalidOperationException("The Rhino maps for this render are unavailable.");
        var size = pair.Frame;
        int count = 2 + (includeMaps ? maps!.Names.Length + 2 : 0);
        if (count > LayerDocument.MaxLayers || size.Pixels > LayerDocument.MaxLayerPixels ||
            count * size.Pixels > LayerDocument.MaxTotalPixels)
            throw new ArgumentException(includeMaps
                ? "This document exceeds the layer or pixel limit. Turn off Include Rhino maps, or choose PNG folder."
                : "This render exceeds the layered document size limit. Choose PNG or PNG folder.");

        var layers = new List<RasterLayer>(count);
        using var source = pair.OpenSource();
        Add(source, "Rhino view");
        byte[]? depth = includeMaps || saveDepth ? RenderLayers.DepthPng(maps!, size) : null;
        if (includeMaps)
        {
            using var image = new MemoryStream(depth!, writable: false);
            Add(image, "Depth");
            foreach (var (name, png) in RenderLayers.Materials(maps!, size, token, progress))
            {
                using var material = new MemoryStream(png, writable: false);
                Add(material, name);
            }
        }
        using var render = pair.OpenResult();
        Add(render, "Render", visible: true);
        RenderLayers.WriteDocument(path, size, layers, saveDepth ? depth : null, token);

        void Add(Stream stream, string name, bool visible = false)
        {
            token.ThrowIfCancellationRequested();
            using var image = new Bitmap(stream);
            layers.Add(new(name, Pixels(image, size, new Rectangle(0, 0, size.Width, size.Height)), visible));
        }
    }

    private static void Documents(string directory, PixelSize size, List<RasterLayer> layers, CancellationToken token)
    {
        LayerDocument.Write(Path.Combine(directory, "Layers.psd"), size, layers, token);
        LayerDocument.Write(Path.Combine(directory, "Layers.ora"), size, layers, token);
    }

    private static byte[] Pixels(Bitmap image, PixelSize size, Rectangle destination)
    {
        using var canvas = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(canvas))
        {
            graphics.Clear(Color.Transparent);
            graphics.DrawImage(image, destination, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
        }
        var rgba = new byte[size.Pixels * 4];
        var bits = canvas.LockBits(new Rectangle(0, 0, size.Width, size.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < size.Height; y++)
                Marshal.Copy(bits.Scan0 + y * bits.Stride, rgba, y * size.Width * 4, size.Width * 4);
        }
        finally { canvas.UnlockBits(bits); }
        for (int i = 0; i < rgba.Length; i += 4)
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        return rgba;
    }
}
