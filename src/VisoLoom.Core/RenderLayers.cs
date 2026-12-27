namespace VisoLoom.Core;

public static class RenderLayers
{
    public static string WriteFolder(string parent, Stream render, Stream source, PixelSize frame,
        SurfaceSnapshot? maps, CancellationToken token, Action<int>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Choose an existing folder.");
        var suffix = Guid.NewGuid().ToString("N");
        string target = Path.Combine(parent, $"VisoLoom-{DateTime.Now:yyyy-MM-dd-HHmmss}-{suffix[..6]}");
        string stage = Path.Combine(parent, ".visoloom-" + suffix);
        Directory.CreateDirectory(stage);
        try
        {
            Copy("Render.png", render);
            Copy("Source.png", source);
            if (maps is not null)
            {
                token.ThrowIfCancellationRequested();
                File.WriteAllBytes(Path.Combine(stage, "Depth.png"), DepthPng(maps, frame));
                foreach (var (layer, png) in Materials(maps, frame, token, progress))
                {
                    if (layer == "Material IDs")
                        File.WriteAllBytes(Path.Combine(stage, "Material IDs.png"), png);
                    else
                    {
                        var masks = Directory.CreateDirectory(Path.Combine(stage, "Masks"));
                        File.WriteAllBytes(Path.Combine(masks.FullName, layer + ".png"), png);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            // Publish only complete sets so a repeated export preserves edited files.
            Directory.Move(stage, target);
            return target;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }

        void Copy(string name, Stream input)
        {
            token.ThrowIfCancellationRequested();
            using var output = File.Create(Path.Combine(stage, name));
            input.CopyTo(output);
        }
    }

    public static byte[] DepthPng(SurfaceSnapshot maps, PixelSize frame) =>
        SurfaceMaps.Depth(maps.Size, maps.Ids, maps.Depths, DepthMode.Automatic, frame).Export;

    public static IEnumerable<(string Name, byte[] Png)> Materials(SurfaceSnapshot maps, PixelSize frame,
        CancellationToken token, Action<int>? progress = null)
    {
        if (maps.Names.Length is 0 or > 1025 || maps.Ids.Any(id => id > maps.Names.Length))
            throw new ArgumentException("The visible materials do not match the map.");
        token.ThrowIfCancellationRequested();
        yield return ("Material IDs", SurfaceMaps.Materials(maps.Size, maps.Ids, destination: frame).Export);
        for (int i = 0; i < maps.Names.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(i + 1);
            string label = new string(maps.Names[i].Take(60).Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '-').ToArray()).Trim();
            var mask = SurfaceMaps.Materials(maps.Size, maps.Ids, new HashSet<ushort> { (ushort)(i + 1) }, frame);
            yield return ($"{i + 1:D3} - {label}", mask.Export);
        }
    }

    public static void WriteDocument(string path, PixelSize frame, IReadOnlyList<RasterLayer> layers, byte[]? depthPng,
        CancellationToken token)
    {
        if (!Path.GetExtension(path).Equals(".psd", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(path).Equals(".ora", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a Photoshop or OpenRaster filename.");
        token.ThrowIfCancellationRequested();
        string parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string? depthPath = depthPng is null ? null : Path.Combine(parent, Path.GetFileNameWithoutExtension(path) + "-depth.png");
        if (depthPath is not null && File.Exists(depthPath))
            throw new IOException("A depth PNG with this name already exists. Choose a different filename.");
        string stage = Path.Combine(parent, ".visoloom-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        bool depthPublished = false;
        try
        {
            string document = Path.Combine(stage, Path.GetFileName(path));
            LayerDocument.Write(document, frame, layers, token);
            if (depthPath is not null)
            {
                string stagedDepth = Path.Combine(stage, "depth.png");
                File.WriteAllBytes(stagedDepth, depthPng!);
                token.ThrowIfCancellationRequested();
                File.Move(stagedDepth, depthPath);
                depthPublished = true;
            }
            token.ThrowIfCancellationRequested();
            File.Move(document, path, overwrite: true);
        }
        catch
        {
            if (depthPublished) File.Delete(depthPath!);
            throw;
        }
        finally
        {
            Directory.Delete(stage, recursive: true);
        }
    }
}
