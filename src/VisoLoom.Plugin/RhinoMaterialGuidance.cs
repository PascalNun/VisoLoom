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

    internal static string? Collect(RhinoDoc doc, RhinoViewport viewport, SceneManifest scene, ResolutionPlan plan)
    {
        if (viewport.DisplayMode.Id != DisplayModeDescription.RenderedId)
            throw new InvalidOperationException("Set the source viewport to Rendered to use Rhino material guidance.");

        using var probe = new MaterialRayProbe(doc, viewport, scene);
        const int columns = 48, rows = 36;
        var regions = new Dictionary<int, Region>();
        for (int row = 0; row < rows; row++)
        {
            probe.CheckTime();
            for (int column = 0; column < columns; column++)
            {
                if (!plan.TryMapToFullCapture((column + 0.5) * plan.Native.Width / columns,
                    (row + 0.5) * plan.Native.Height / rows, out double x, out double y))
                    continue;
                // The view capture may be a 2× or 4× image of the same view.
                x *= (double)viewport.Size.Width / plan.Capture.Width;
                y *= (double)viewport.Size.Height / plan.Capture.Height;
                var sample = probe.Trace(viewport, x, y, out int part);
                if (part < 0 || sample.Glazing is not null)
                    continue;
                if (!regions.TryGetValue(part, out var region))
                    regions.Add(part, region = new(KnownFinish(sample.Opaque)));
                region.Add(column, row);
            }
        }

        string[] horizontal = ["left", "centre-left", "centre", "centre-right", "right"];
        string[] vertical = ["upper", "middle", "lower"];
        var cues = regions.Values
            .Where(r => r.Finish is not null && r.Count >= 12 && r.Count >= r.Width * r.Height / 3)
            .Select(r =>
            {
                string x = horizontal[(r.Left + r.Right + 1) * horizontal.Length / (2 * columns)];
                string y = vertical[(r.Top + r.Bottom + 1) * vertical.Length / (2 * rows)];
                string shape = r.Width > 2 * r.Height ? "wide surface" :
                    r.Height > 2 * r.Width ? "narrow surface" : "surface";
                string place = y == "middle" ? x : $"{y} {x}";
                return (Region: r, Location: $"{shape} near the {place} of the image");
            })
            .GroupBy(c => c.Location)
            .Where(group => group.Select(c => c.Region.Finish).Distinct().Count() == 1)
            .Select(group => group.MaxBy(c => c.Region.Count))
            .OrderByDescending(c => c.Region.Count)
            .Take(3)
            .Select(c => $"Keep {c.Region.Finish} on the {c.Location}.")
            .ToArray();

        return cues.Length == 0 ? null
            : "Preserve the visible finish, texture scale and pattern direction. " + string.Join(" ", cues);
    }

    private sealed class Region(string? finish)
    {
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
