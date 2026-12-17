using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using VisoLoom.Core;

namespace VisoLoom.NativeChecks;

// Closed Breps in the authored fixture have plain object, layer or parent
// materials. The live renderer also handles materials and geometry outside
// this subset, including section fills and refractive glass.
internal sealed class MaterialRayProbe : IDisposable
{
    private readonly List<Part> parts = [];
    private readonly ClippingMetadata clip;
    private const double Tolerance = 0.001;

    private sealed record Part(string Name, bool Glass, Brep Solid, Mesh Mesh);
    public sealed record Sample(string? Glazing, string? Opaque, bool Section);

    public MaterialRayProbe(RhinoDoc doc, SceneManifest scene)
    {
        var clips = scene.Clipping.Where(c => c.Enabled && c.AppliesToView == true).ToArray();
        if (clips.Length != 1 || clips[0].DepthEnabled == true || clips[0].IsExclusion.HasValue)
            throw new InvalidOperationException("The fixture requires one viewport-wide clipping plane of unlimited depth.");
        clip = clips[0];
        try
        {
            foreach (var row in scene.Objects)
            {
                var obj = doc.Objects.FindId(row.Id);
                if (obj is ClippingPlaneObject)
                    continue;
                Add(obj, Transform.Identity, null, 0);
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        void Add(RhinoObject obj, Transform transform, Material? parent, int depth)
        {
            if (depth > 8)
                throw new InvalidOperationException("The fixture block nesting limit was exceeded.");
            var material = obj.Attributes.MaterialSource == ObjectMaterialSource.MaterialFromParent && parent is not null
                ? parent : obj.GetMaterial(true);
            if (obj is InstanceObject instance && instance.InstanceDefinition is { } definition)
            {
                foreach (var child in definition.GetObjects())
                    Add(child, transform * instance.InstanceXform, material, depth + 1);
                return;
            }

            if (material is null || obj.Geometry is not Brep brep || !brep.IsSolid)
                throw new InvalidOperationException("Expected a material and a closed Brep in the authored fixture.");
            var solid = brep.DuplicateBrep();
            solid.Transform(transform);
            var mesh = new Mesh();
            var fragments = Mesh.CreateFromBrep(solid, MeshingParameters.FastRenderMesh);
            foreach (var fragment in fragments)
            {
                using (fragment)
                    mesh.Append(fragment);
            }
            parts.Add(new(material.Name, material.Transparency > 0, solid, mesh));
        }
    }

    public Sample Trace(RhinoViewport viewport, double x, double y)
    {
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
        var normal = new Vector3d(clip.Normal.X, clip.Normal.Y, clip.Normal.Z);
        double near = 0, far = line.Length;
        double distance = normal * (Vector3d)line.From + clip.D;
        if (!TryClip(ref near, ref far, -distance, -(normal * direction)))
            return new(null, null, false);

        var ray = new Ray3d(line.From + near * direction, direction);
        var cutPoint = line.From + (near + Tolerance) * direction;
        foreach (var part in parts)
        {
            // Rhino may fill a cut from the object's section style. Reserve
            // that sample so a rear wall is never assigned to the cut face.
            bool cut = near > Tolerance && part.Solid.IsPointInside(cutPoint, Tolerance, true);
            double distanceOnMesh = cut ? 0 : Intersection.MeshRay(part.Mesh, ray);
            if (distanceOnMesh < 0 || near + distanceOnMesh > far)
                continue;

            double depth = near + distanceOnMesh;
            if (part.Glass && !cut)
            {
                if (depth < glassDepth)
                {
                    glassDepth = depth;
                    glass = part.Name;
                }
            }
            else if (depth < opaqueDepth)
            {
                opaqueDepth = depth;
                section = cut;
                opaque = cut ? null : part.Name;
            }
        }
        return new(glassDepth < opaqueDepth ? glass : null, opaque, section);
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
            part.Solid.Dispose();
            part.Mesh.Dispose();
        }
    }
}
