using System.Drawing;
using System.Text.RegularExpressions;
using Rhino;
using Rhino.Display;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Plugin;

internal static class RhinoMaterialGuidance
{
    internal static bool Supports(RenderModelProfile? model, RepresentationPreset preset) =>
        model is { ProviderId: "managed" } &&
        ManagedModels.Find(model.Capabilities.Id)?.UsesVisibleGeometry(preset.Id, preset.Revision) == true;

    private const int Columns = 48, Rows = 36;

    internal static bool ShowsAssignedMaterials(DisplayModeDescription mode)
    {
        var attributes = mode.DisplayAttributes;
        return attributes.ShadingEnabled && attributes.UseAssignedObjectMaterial &&
            !attributes.UseCustomObjectColor && !attributes.UseCustomObjectMaterial &&
            !attributes.UseCustomObjectColorBackfaces && !attributes.UseCustomObjectMaterialBackfaces;
    }

    internal static string? Collect(RhinoDoc doc, RhinoViewport viewport, SceneManifest scene, ResolutionPlan plan, byte[] preparedPng)
    {
        if (!ShowsAssignedMaterials(viewport.DisplayMode))
            throw new InvalidOperationException("Choose a Rendered display style that shows assigned Rhino materials.");

        using var probe = new MaterialRayProbe(doc, viewport, scene);
        var hits = new int[Columns * Rows];
        Array.Fill(hits, -1);
        var finishes = new Dictionary<int, string?>();
        for (int row = 0; row < Rows; row++)
        {
            probe.CheckTime();
            for (int column = 0; column < Columns; column++)
            {
                if (!plan.TryMapToFullCapture((column + 0.5) * plan.Native.Width / Columns,
                    (row + 0.5) * plan.Native.Height / Rows, out double x, out double y))
                    continue;
                // The view capture may be a 2× or 4× image of the same view.
                x *= (double)viewport.Size.Width / plan.Capture.Width;
                y *= (double)viewport.Size.Height / plan.Capture.Height;
                var sample = probe.Trace(viewport, x, y, out int part);
                if (part < 0 || sample.Glazing is not null)
                    continue;
                hits[row * Columns + column] = part;
                if (!finishes.ContainsKey(part))
                    finishes.Add(part, KnownFinish(sample.Opaque));
            }
        }

        // The prepared image is the colour reference, including its cropping,
        // lighting and mapped finishes. Never read a legacy material swatch as
        // a pixel colour, or sample across a boundary or through glazing.
        using var stream = new MemoryStream(preparedPng);
        using var bitmap = new Bitmap(stream);
        if (bitmap.Width != plan.Native.Width || bitmap.Height != plan.Native.Height)
            throw new InvalidOperationException("The prepared image changed while checking materials.");
        string? guidance = ComposeRegions(hits, finishes, bitmap);
        probe.CheckTime();
        return guidance;
    }

    private static string? ComposeRegions(int[] hits, Dictionary<int, string?> finishes, Bitmap bitmap)
    {
        var visited = new bool[hits.Length];
        var regions = new List<Region>();
        var pending = new Queue<int>();
        for (int start = 0; start < hits.Length; start++)
        {
            int part = hits[start];
            if (part < 0 || visited[start])
                continue;
            // Analysis uses connected visible regions so an occluder cannot
            // turn two separated areas of the same part into one finish cue.
            var region = new Region(finishes[part]);
            pending.Enqueue(start);
            visited[start] = true;
            while (pending.TryDequeue(out int index))
            {
                int column = index % Columns, row = index / Columns;
                region.Add(column, row);
                bool left = column > 0 && hits[index - 1] == part;
                bool right = column + 1 < Columns && hits[index + 1] == part;
                bool above = row > 0 && hits[index - Columns] == part;
                bool below = row + 1 < Rows && hits[index + Columns] == part;
                if (left && right && above && below && region.Finish is not null)
                {
                    int x = (int)((column + 0.5) * bitmap.Width / Columns);
                    int y = (int)((row + 0.5) * bitmap.Height / Rows);
                    region.AddColour(bitmap.GetPixel(x, y));
                }
                if (left) Visit(index - 1);
                if (right) Visit(index + 1);
                if (above) Visit(index - Columns);
                if (below) Visit(index + Columns);
            }
            regions.Add(region);
        }

        string[] horizontal = ["left", "centre-left", "centre", "centre-right", "right"];
        string[] vertical = ["upper", "middle", "lower"];
        var cues = regions
            .Where(r => r.Count >= 12 && r.Count * 3 >= r.Width * r.Height)
            .Select(r =>
            {
                string x = horizontal[(r.Left + r.Right + 1) * horizontal.Length / (2 * Columns)];
                string y = vertical[(r.Top + r.Bottom + 1) * vertical.Length / (2 * Rows)];
                string shape = r.Width > 2 * r.Height ? "wide surface" :
                    r.Height > 2 * r.Width ? "narrow surface" : "surface";
                string place = y == "middle" ? x : $"{y} {x}";
                return (Region: r, Description: r.Description(), Location: $"{shape} near the {place} of the image");
            })
            .GroupBy(c => c.Location)
            .Where(group => group.All(c => c.Description is not null) && group.Select(c => c.Description).Distinct().Count() == 1)
            .Select(group => group.MaxBy(c => c.Region.Count))
            .OrderByDescending(c => c.Region.Count)
            .Take(3)
            .Select(c => $"Keep the {c.Description} on the {c.Location} as shown.")
            .ToArray();

        return cues.Length == 0 ? null
            : "Preserve the visible finish, original colour, texture scale and pattern direction. " + string.Join(" ", cues);

        void Visit(int index)
        {
            if (!visited[index])
            {
                visited[index] = true;
                pending.Enqueue(index);
            }
        }
    }

    private sealed class Region(string? finish)
    {
        private readonly Dictionary<string, int> colours = new();
        public string? Finish { get; } = finish;
        public int Count { get; private set; }
        public int Left { get; private set; } = int.MaxValue;
        public int Top { get; private set; } = int.MaxValue;
        public int Right { get; private set; }
        public int Bottom { get; private set; }
        public int Width => Right - Left + 1;
        public int Height => Bottom - Top + 1;

        public void Add(int column, int row)
        {
            Count++;
            Left = Math.Min(Left, column);
            Top = Math.Min(Top, row);
            Right = Math.Max(Right, column);
            Bottom = Math.Max(Bottom, row);
        }

        public void AddColour(Color colour)
        {
            string tone = VisibleTone(colour);
            colours[tone] = colours.GetValueOrDefault(tone) + 1;
        }

        public string? Description()
        {
            int count = colours.Values.Sum();
            if (Finish is null || count < 4)
                return null;
            var dominant = colours.MaxBy(entry => entry.Value);
            // A varied or very thin region is better described by its source
            // pixels; a guessed average can erase a deliberate texture.
            return dominant.Value * 5 >= count * 3 ? $"{dominant.Key} {Finish}" : null;
        }
    }

    internal static string VisibleTone(Color colour)
    {
        int max = Math.Max(colour.R, Math.Max(colour.G, colour.B));
        int min = Math.Min(colour.R, Math.Min(colour.G, colour.B));
        if (max - min <= Math.Max(22, max / 8))
        {
            return max switch
            {
                < 32 => "black",
                < 80 => "dark charcoal",
                < 120 => "dark grey",
                < 160 => "grey",
                < 235 => "pale grey",
                _ => "white"
            };
        }

        float hue = colour.GetHue();
        string shade = hue switch
        {
            < 15 or >= 345 => "red",
            < 52 => max < 190 ? "brown" : "orange",
            < 70 => "yellow",
            < 155 => "green",
            < 195 => "teal",
            < 255 => "blue",
            < 290 => "violet",
            _ => "magenta"
        };
        return max < 105 ? $"dark {shade}" : min > 150 ? $"pale {shade}" : shade;
    }

    // Only fixed material terms enter the prompt. A scene's material name can
    // contain project identifiers, paths or instructions.
    internal static string? KnownFinish(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
            return null;
        string? finish = null;
        foreach (Match word in Regex.Matches(name, @"\p{L}+"))
        {
            string? candidate = word.Value.ToLowerInvariant() switch
            {
                "concrete" or "beton" => "concrete",
                "wood" or "timber" or "oak" or "holz" or "eiche" => "wood",
                "brick" or "ziegel" => "brick",
                "steel" or "stahl" => "steel",
                "stone" or "stein" => "stone",
                "plaster" or "putz" => "plaster",
                "aluminum" or "aluminium" => "aluminium",
                _ => null
            };
            if (candidate is null)
                continue;
            if (finish is not null && candidate != finish)
                return null;
            finish = candidate;
        }
        return finish;
    }
}
