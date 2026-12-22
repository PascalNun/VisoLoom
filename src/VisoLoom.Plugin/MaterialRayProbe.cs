using System.Diagnostics;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using VisoLoom.Core;

namespace VisoLoom.Plugin;

// Approximate the rendered view using bounded ray samples. Unknown foreground
// geometry reserves its bounding box so we cannot name a finish behind it.
internal sealed class MaterialRayProbe : IDisposable
{
    private readonly List<Part> parts = [];
    private readonly ClippingMetadata? clip;
    private readonly double tolerance;
    private readonly Stopwatch timer = Stopwatch.StartNew();

    private const int PartLimit = 1024;
    private const int FaceLimit = 100_000;
    private const int MillisecondLimit = 450;
    private sealed record Part(BoundingBox Bounds, ScreenBounds? Screen, string? Name, bool Glass, Brep? Solid, Mesh? Mesh, int MaterialIndex = -1);
    private readonly record struct ScreenBounds(double Left, double Top, double Right, double Bottom)
    {
        public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
    }
    public readonly record struct Sample(string? Glazing, string? Opaque, bool Section);

    public MaterialRayProbe(RhinoDoc doc, RhinoViewport viewport, SceneManifest scene)
    {
        tolerance = Math.Max(1e-8, doc.ModelAbsoluteTolerance);
        var clips = scene.Clipping.Where(c => c.Enabled && c.AppliesToView == true).ToArray();
        if (clips.Length > 1 || clips.Any(c => c.DepthEnabled == true || c.IsExclusion.HasValue))
            throw new InvalidOperationException("Material guidance supports one clipping plane applied to the whole view, without custom depth.");
        clip = clips.SingleOrDefault();
        int meshFaces = 0;
        try
        {
            foreach (var row in scene.Objects)
            {
                if (doc.Objects.FindId(row.Id) is not { } obj)
                    throw new InvalidOperationException("The view changed while checking materials.");
                if (obj is not ClippingPlaneObject)
                    Add(obj, Transform.Identity, null, -1, 0);
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        void Add(RhinoObject obj, Transform transform, Material? parent, int parentIndex, int depth)
        {
            CheckTime();
            if (depth > 8)
                throw new InvalidOperationException("This view has a block nested too deeply for material guidance.");
            if (obj.IsHidden || doc.Layers[obj.Attributes.LayerIndex] is not { IsVisible: true } layer ||
                !layer.PerViewportIsVisible(viewport.Id))
                return;
            var material = obj.Attributes.MaterialSource == ObjectMaterialSource.MaterialFromParent && parent is not null
                ? parent : obj.GetMaterial(true);
            // Matching names can refer to distinct document materials.
            int materialIndex = obj.Attributes.MaterialSource switch
            {
                ObjectMaterialSource.MaterialFromParent when parent is not null => parentIndex,
                ObjectMaterialSource.MaterialFromObject => obj.Attributes.MaterialIndex,
                _ => layer.RenderMaterialIndex
            };
            if (obj is InstanceObject instance && instance.InstanceDefinition is { } definition)
            {
                foreach (var child in definition.GetObjects())
                    Add(child, transform * instance.InstanceXform, material, materialIndex, depth + 1);
                return;
            }

            // Curves and point objects have no surface finish.
            var geometry = obj.Geometry;
            if (geometry is Curve or Point or PointCloud)
                return;
            var bounds = geometry.GetBoundingBox(false);
            bounds.Transform(transform);
            if (!bounds.IsValid)
                throw new InvalidOperationException("Rhino could not locate one of the visible objects.");
            if (!viewport.IsVisible(bounds))
                return;
            var screen = ProjectBounds(viewport, bounds, tolerance);
            if (parts.Count >= PartLimit)
                throw new InvalidOperationException("This view has too many visible objects for material guidance. Try isolating the area you want to show.");

            var brep = geometry as Brep;
            bool explicitFinish = brep is null || !brep.Faces.Any(f => f.MaterialChannelIndex != 0);
            if (material is null || !explicitFinish || clip is not null && brep is not { IsSolid: true })
            {
                parts.Add(new(bounds, screen, null, false, null, null));
                return;
            }

            Mesh[]? meshes = geometry is Mesh original ? [original] : obj.GetMeshes(MeshType.Render);
            Brep? solid = null;
            Mesh? mesh = null;
            bool ownsSourceMeshes = false;
            try
            {
                if (meshes is not { Length: > 0 } && brep is { IsSolid: true } && brep.Faces.Count <= 12)
                {
                    meshes = Mesh.CreateFromBrep(brep, MeshingParameters.FastRenderMesh);
                    ownsSourceMeshes = true;
                }
                if (meshes is { Length: > 0 })
                {
                    foreach (var piece in meshes)
                    {
                        if (piece.Faces.Count > FaceLimit - meshFaces)
                            throw new InvalidOperationException("This view has too many render mesh faces for material guidance.");
                        meshFaces += piece.Faces.Count;
                    }
                    mesh = new Mesh();
                    mesh.Append(meshes);
                    if (!mesh.Transform(transform))
                        throw new InvalidOperationException("Rhino could not place a render mesh.");
                    if (clip is not null)
                    {
                        solid = brep!.DuplicateBrep();
                        if (!solid.Transform(transform))
                            throw new InvalidOperationException("Rhino could not place a sectioned solid.");
                    }
                }
                bool transparent = mesh is not null && (material.Transparency > 0 ||
                    material.IsPhysicallyBased && material.PhysicallyBased is { } pbr && pbr.Opacity < 1);
                parts.Add(new(bounds, screen, mesh is null ? null : material.Name, transparent, solid, mesh, materialIndex));
                mesh = null;
                solid = null;
            }
            finally
            {
                mesh?.Dispose();
                solid?.Dispose();
                if (ownsSourceMeshes && meshes is not null)
                    foreach (var piece in meshes) piece.Dispose();
            }
        }
    }

    public void CheckTime()
    {
        if (timer.ElapsedMilliseconds > MillisecondLimit)
            throw new InvalidOperationException("Material guidance took too long for this view. Try isolating the objects you want to show.");
    }

    public Sample Trace(RhinoViewport viewport, double x, double y) => Trace(viewport, x, y, out _);

    public Sample Trace(RhinoViewport viewport, double x, double y, out int opaquePart) =>
        Trace(viewport, x, y, out opaquePart, out _);

    internal readonly record struct Surface(int MaterialIndex, string? Name, Point3d Point, bool Glass, bool Section);

    internal Sample Trace(RhinoViewport viewport, double x, double y, out int opaquePart, out Surface? front)
    {
        front = null;
        int closest = -1;
        opaquePart = -1;
        if (!viewport.GetFrustumLine(x, y, out var line))
            throw new InvalidOperationException("Could not project the capture through the Rhino camera.");
        var direction = line.UnitTangent;
        if (direction * viewport.CameraDirection < 0)
        {
            line.Flip();
            direction = line.UnitTangent;
        }

        double opaqueDepth = double.PositiveInfinity;
        double glassDepth = double.PositiveInfinity;
        string? opaque = null, glass = null;
        bool section = false;
        double near = 0, far = line.Length;
        if (clip is not null)
        {
            var normal = new Vector3d(clip.Normal.X, clip.Normal.Y, clip.Normal.Z);
            double distance = normal * (Vector3d)line.From + clip.D;
            if (!TryClip(ref near, ref far, -distance, -(normal * direction)))
                return new(null, null, false);
        }

        var ray = new Ray3d(line.From + near * direction, direction);
        var cutPoint = line.From + (near + tolerance) * direction;
        for (int index = 0; index < parts.Count; index++)
        {
            var part = parts[index];
            if (part.Screen is { } screen && !screen.Contains(x, y))
                continue;
            if (!Intersection.LineBox(line, part.Bounds, tolerance, out var interval) ||
                interval.T1 * line.Length < near || interval.T0 * line.Length > Math.Min(far, opaqueDepth))
                continue;
            // A cut face may have its own section style. Reserve its depth
            // and let the rendered source describe it.
            bool cut = near > tolerance && part.Solid?.IsPointInside(cutPoint, tolerance, true) == true;
            double distanceOnMesh = part.Mesh is null ? Math.Max(0, interval.T0 * line.Length - near)
                : cut ? 0 : Intersection.MeshRay(part.Mesh, ray);
            if (distanceOnMesh < 0 || near + distanceOnMesh > far)
                continue;

            double depth = near + distanceOnMesh;
            if (depth < Math.Min(glassDepth, opaqueDepth))
                closest = index;
            if (part.Glass && !cut)
            {
                if (depth < glassDepth)
                {
                    glassDepth = depth;
                    // A transparent pane with no name still obscures the
                    // appearance of the opaque surface behind it.
                    glass = part.Name ?? string.Empty;
                }
            }
            else if (depth < opaqueDepth)
            {
                opaqueDepth = depth;
                section = cut;
                opaque = cut ? null : part.Name;
                // Keep unknown foreground parts available for ambiguity checks,
                // but never assign a named finish to a section face.
                opaquePart = cut ? -1 : index;
            }
        }
        // An unresolved bounding box occludes the sample but is never a measured surface.
        if (closest >= 0 && parts[closest] is { Mesh: not null } first)
        {
            bool pane = glassDepth < opaqueDepth;
            var point = line.From + Math.Min(glassDepth, opaqueDepth) * direction;
            front = new Surface(first.MaterialIndex, first.Name, point, pane, section && !pane);
        }
        return new(glassDepth < opaqueDepth ? glass : null, opaque, section);
    }

    // A conservative screen rectangle avoids native line-box calls for
    // unrelated parts. Boxes that cross the camera plane fall back to the
    // original intersection path, where perspective projection can diverge.
    private static ScreenBounds? ProjectBounds(RhinoViewport viewport, BoundingBox bounds, double tolerance)
    {
        bounds.Inflate(tolerance);
        double left = double.PositiveInfinity, top = double.PositiveInfinity;
        double right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        var eye = viewport.CameraLocation;
        var direction = viewport.CameraDirection;
        foreach (var corner in bounds.GetCorners())
        {
            if (!viewport.IsParallelProjection && (corner - eye) * direction <= tolerance)
                return null;
            var point = viewport.WorldToClient(corner);
            if (!point.IsValid)
                return null;
            left = Math.Min(left, point.X);
            right = Math.Max(right, point.X);
            top = Math.Min(top, point.Y);
            bottom = Math.Max(bottom, point.Y);
        }
        // Include the pixel margin around projected edges and avoid losing
        // samples to rounding. Bounds are only a broad-phase test.
        return new(left - 2, top - 2, right + 2, bottom + 2);
    }

    // Restrict the ray segment to the visible side of the plane.
    private static bool TryClip(ref double min, ref double max, double atStart, double slope)
    {
        if (slope == 0)
            return atStart <= 0;

        double crossing = -atStart / slope;
        double entry = slope > 0 ? min : Math.Max(min, crossing);
        double exit = slope > 0 ? Math.Min(max, crossing) : max;
        if (entry >= exit)
            return false;
        min = entry;
        max = exit;
        return true;
    }

    public void Dispose()
    {
        foreach (var part in parts)
        {
            part.Solid?.Dispose();
            part.Mesh?.Dispose();
        }
    }
}
