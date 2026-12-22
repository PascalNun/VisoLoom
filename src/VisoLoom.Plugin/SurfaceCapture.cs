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
    private readonly string signature;
    private readonly long revision;
    private readonly List<Finish> finishes = [];
    public IReadOnlyList<Finish> Finishes => finishes;
    public CapturedScene Source { get; }
    public PixelSize Size { get; }
    public ushort[] Ids { get; }
    public double[] Depths { get; }
    public string Units { get; }

    public SurfaceCapture(RhinoDoc doc, RhinoView view, FrameOverlay? overlay = null)
    {
        this.doc = doc;
        this.view = view;
        if (!RhinoMaterialGuidance.ShowsAssignedMaterials(view.ActiveViewport.DisplayMode))
            throw new InvalidOperationException("Set the selected Rhino view to Rendered to inspect its materials.");
        Size = SceneBuilder.ViewportSize(view);
        if (Size.Pixels > SurfaceMaps.MaxPixels)
            throw new InvalidOperationException("Reduce the Rhino viewport to eight megapixels or less and try again.");
        signature = SceneBuilder.ViewSignature(view);
        revision = SceneBuilder.Revision;
        Units = doc.ModelUnitSystem.ToString().ToLowerInvariant();
        overlay?.Suspend();
        try { Source = SceneBuilder.Capture(doc, view.ActiveViewportID, Size, "spatial"); }
        finally { overlay?.Resume(); }
        Ids = new ushort[Size.Pixels];
        Depths = new double[Size.Pixels];
    }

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
            probe.Trace(viewport, i % Size.Width + .5, i / Size.Width + .5, out _, out var hit);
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
