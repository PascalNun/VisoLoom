using System.Diagnostics;
using Rhino;
using Rhino.Display;
using VisoLoom.Core;

namespace VisoLoom.Plugin;

internal sealed record Finish(ushort Id, string Name, int MaterialIndex, bool Glass, bool Section);

internal sealed class SurfaceCapture
{
    private readonly RhinoDoc doc;
    private readonly RhinoView view;
    private readonly SamplingRectangle bounds;
    private readonly string signature;
    private readonly long revision;
    private readonly List<Finish> finishes = [];
    public IReadOnlyList<Finish> Finishes => finishes;
    public CapturedScene Source { get; }
    public PixelSize Size { get; }
    public ushort[] Ids { get; }
    public double[] Depths { get; }
    public string Units { get; }

    public SurfaceCapture(RhinoDoc doc, RhinoView view, FrameOverlay? overlay = null,
        PixelSize? final = null, PixelSize? savedSize = null, CapturedScene? source = null)
    {
        this.doc = doc;
        this.view = view;
        if (source is null && !RhinoMaterialGuidance.ShowsAssignedMaterials(view.ActiveViewport.DisplayMode))
            throw new InvalidOperationException("Set the selected Rhino view to Rendered to inspect its materials.");
        var viewport = SceneBuilder.ViewportSize(view);
        Size = viewport;
        bounds = new(0, 0, viewport.Width, viewport.Height);
        if (final is { } output)
        {
            ResolutionPlanner.ValidateSize(output, ResolutionPlanner.ExportPixelLimit);
            if (!ResolutionPlanner.KeepsLinkedAspect(savedSize ?? viewport, output))
                bounds = SafeFrame.LargestCentered(viewport, output);
            double scale = Math.Min(1, Math.Sqrt((double)SurfaceMaps.MaxPixels / output.Pixels));
            Size = new(Math.Max(1, (int)(output.Width * scale)), Math.Max(1, (int)(output.Height * scale)));
        }
        if (Size.Pixels > SurfaceMaps.MaxPixels)
            throw new InvalidOperationException("Reduce the Rhino viewport to eight megapixels or less and try again.");
        signature = SceneBuilder.ViewSignature(view);
        revision = SceneBuilder.Revision;
        Units = doc.ModelUnitSystem.ToString().ToLowerInvariant();
        if (source is not null) Source = source;
        else
        {
            overlay?.Suspend();
            try { Source = SceneBuilder.Capture(doc, view.ActiveViewportID, savedSize ?? viewport, "spatial"); }
            finally { overlay?.Resume(); }
        }
        Ids = new ushort[Size.Pixels];
        Depths = new double[Size.Pixels];
    }

    public SurfaceSnapshot Snapshot() => new(Size, Ids, Depths, Finishes.Select(f => f.Name).ToArray());

    // Rhino viewport operations stay on the UI thread. Yield between short batches
    // so the dialog can repaint and cancel without a nested host event loop.
    public IEnumerable<int> Scan()
    {
        EnsureCurrent();
        var viewport = view.ActiveViewport;
        using var probe = new MaterialRayProbe(doc, viewport, Source.Manifest);
        var eye = viewport.CameraLocation;
        var axis = viewport.CameraDirection;
        if (!axis.Unitize()) throw new InvalidOperationException("Invalid camera direction.");
        var ids = new Dictionary<(int Material, bool Section), ushort>();
        var timer = Stopwatch.StartNew();
        long next = 20;
        double dx = bounds.Width / Size.Width, dy = bounds.Height / Size.Height;
        for (int i = 0; i < Ids.Length; i++)
        {
            if (i % 256 == 0 && timer.ElapsedMilliseconds >= next)
            {
                if (timer.Elapsed.TotalSeconds > 45)
                    throw new InvalidOperationException("Map capture timed out. Use a smaller view or isolate fewer objects.");
                yield return 100 * i / Ids.Length;
                EnsureCurrent();
                next = timer.ElapsedMilliseconds + 20;
            }
            probe.Trace(viewport, bounds.X + (i % Size.Width + .5) * dx,
                bounds.Y + (i / Size.Width + .5) * dy, out _, out var hit);
            if (hit is not { } surface) continue;
            var key = (Material: surface.Section ? -1 : surface.MaterialIndex, surface.Section);
            if (!ids.TryGetValue(key, out ushort id))
            {
                id = checked((ushort)(ids.Count + 1));
                ids.Add(key, id);
                string name = surface.Section ? "Section cut" : string.IsNullOrWhiteSpace(surface.Name)
                    ? $"Material {id}" : surface.Name;
                finishes.Add(new(id, name, key.Material, surface.Glass, surface.Section));
            }
            Ids[i] = id;
            Depths[i] = (surface.Point - eye) * axis;
        }
        EnsureCurrent();
        if (ids.Count == 0) throw new InvalidOperationException("No visible material surfaces in this view.");
    }

    private void EnsureCurrent()
    {
        if (revision != SceneBuilder.Revision || doc != RhinoDoc.ActiveDoc || signature != SceneBuilder.ViewSignature(view))
            throw new InvalidOperationException("The view changed during capture. Reopen the maps to try again.");
    }
}
