namespace VisoLoom.Core;

public static class RenderLayers
{
    public static string Write(string parent, Stream render, Stream source, PixelSize size, PixelSize frame,
        ushort[] ids, double[] depths, IReadOnlyList<string> names, CancellationToken token, Action<int>? progress = null,
        Action<string>? writeDocuments = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Choose an existing folder.");
        if (names.Count is 0 or > 1025 || ids.Any(id => id > names.Count))
            throw new ArgumentException("The visible materials do not match the map.");
        var suffix = Guid.NewGuid().ToString("N");
        string target = Path.Combine(parent, $"VisoLoom-{DateTime.Now:yyyy-MM-dd-HHmmss}-{suffix[..6]}");
        string stage = Path.Combine(parent, ".visoloom-" + suffix);
        Directory.CreateDirectory(stage);
        try
        {
            Copy("Render.png", render);
            Copy("Source.png", source);
            token.ThrowIfCancellationRequested();
            var depth = SurfaceMaps.Depth(size, ids, depths, DepthMode.Automatic, frame);
            File.WriteAllBytes(Path.Combine(stage, "Depth.png"), depth.Export);
            token.ThrowIfCancellationRequested();
            var colors = SurfaceMaps.Materials(size, ids, destination: frame);
            File.WriteAllBytes(Path.Combine(stage, "Material IDs.png"), colors.Export);
            var masks = Directory.CreateDirectory(Path.Combine(stage, "Masks"));
            for (int i = 0; i < names.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(i + 1);
                string label = new string(names[i].Take(60).Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '-').ToArray()).Trim();
                var mask = SurfaceMaps.Materials(size, ids, new HashSet<ushort> { (ushort)(i + 1) }, frame);
                File.WriteAllBytes(Path.Combine(masks.FullName, $"{i + 1:D3} - {label}.png"), mask.Export);
            }
            token.ThrowIfCancellationRequested();
            writeDocuments?.Invoke(stage);
            token.ThrowIfCancellationRequested();
            // Publish only complete sets. A repeated export never overwrites an edited mask.
            Directory.Move(stage, target);
            return target;
        }
        catch
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            throw;
        }

        void Copy(string name, Stream input)
        {
            using var output = File.Create(Path.Combine(stage, name));
            input.CopyTo(output);
        }
    }
}
