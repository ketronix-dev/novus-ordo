using Godot;

namespace NovusOrdo;

/// <summary>
/// Marks the cell under the cursor: a translucent wash over the whole hex, ringed
/// by a bright band on its boundary.
///
/// Both are built from the same perturbed positions the terrain is triangulated
/// from, so the mark sits on the ground and follows the cell's real, irregular
/// shape rather than hovering above it as a flat billboard.
///
/// Two things about it are deliberate and were previously wrong.
///
/// It traces the *whole* hexagon, from GetFirstCorner rather than
/// GetFirstSolidCorner. The solid corners describe only the flat core of a cell;
/// the ring outside them is the blend into its neighbours, and it belongs to this
/// cell just as much. Outlining the core drew a hex noticeably smaller than the
/// one the cursor had picked, and it shrank further whenever SolidFactor was
/// tuned -- the mark has to describe the cell, not the current triangulation of
/// it.
///
/// It also ignores the depth buffer. A hill or a peak standing between the camera
/// and the marked cell used to swallow the mark, which is exactly when knowing
/// what is selected matters most. Drawing it over everything costs the illusion
/// that it lies on the ground, and buys never losing it.
/// </summary>
public partial class HexCellOutline : Node3D
{
    /// <summary>Width of the boundary band, as a fraction of the cell radius.</summary>
    [Export] public float Thickness = 0.055f;

    /// <summary>Lift above the surface. Small: depth testing is off regardless.</summary>
    [Export] public float Lift = 0.1f;

    [Export] public Color LineColor = new(1f, 0.95f, 0.6f);

    /// <summary>Opacity of the wash inside the ring.</summary>
    [Export] public float FillAlpha = 0.13f;

    /// <summary>
    /// Segments per hex edge. The terrain subdivides its edges and perturbs every
    /// sub-vertex, so a mark drawn corner-to-corner would cut straight across
    /// ground that curves. Matching the subdivision keeps it on the cell's real
    /// outline.
    /// </summary>
    [Export] public int EdgeSegments = 4;

    /// <summary>
    /// How much wider the dark halo is than the bright band, as a multiplier.
    /// </summary>
    [Export] public float HaloScale = 2.4f;

    private MeshInstance3D _band;
    private MeshInstance3D _halo;
    private MeshInstance3D _fill;

    public override void _Ready()
    {
        _band = new MeshInstance3D
        {
            MaterialOverride = MarkMaterial(LineColor, 13),
            Visible = false,
        };
        AddChild(_band);

        // A dark halo under the bright band. A single pale line is legible over
        // grass and water and all but disappears over sand, which is most of this
        // map's coastline -- and a selection that vanishes on some terrain is
        // worse than one that is merely subtle everywhere. Backing it with dark
        // makes the contrast the mark's own, instead of borrowing it from
        // whatever happens to lie underneath.
        _halo = new MeshInstance3D
        {
            MaterialOverride = MarkMaterial(new Color(0.05f, 0.04f, 0.03f, 0.55f), 12),
            Visible = false,
        };
        AddChild(_halo);

        Color fill = LineColor;
        fill.A = FillAlpha;
        _fill = new MeshInstance3D
        {
            // Under both, so the ring stays crisp where they overlap.
            MaterialOverride = MarkMaterial(fill, 11),
            Visible = false,
        };
        AddChild(_fill);
    }

    private static StandardMaterial3D MarkMaterial(Color color, int priority)
    {
        return new StandardMaterial3D
        {
            AlbedoColor = color,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            // See the class note: never let terrain hide the selection.
            NoDepthTest = true,
            RenderPriority = priority,
        };
    }

    public void Hide()
    {
        if (_band != null)
        {
            _band.Visible = false;
        }
        if (_halo != null)
        {
            _halo.Visible = false;
        }
        if (_fill != null)
        {
            _fill.Visible = false;
        }
    }

    /// <summary>Rebuild the mark around the given cell.</summary>
    public void ShowFor(HexCell cell)
    {
        if (_band == null || cell == null)
        {
            Hide();
            return;
        }

        Vector3 center = cell.Position;
        int segments = Mathf.Max(1, EdgeSegments);

        // Walk the full boundary once, sampling both edges of the band at every
        // step, so the two rings stay in lockstep and the quads never twist.
        var inner = new System.Collections.Generic.List<Vector3>();
        var outer = new System.Collections.Generic.List<Vector3>();
        var haloInner = new System.Collections.Generic.List<Vector3>();
        var haloOuter = new System.Collections.Generic.List<Vector3>();
        float halo = Thickness * Mathf.Max(1f, HaloScale);
        for (int d = 0; d < 6; d++)
        {
            Vector3 c1 = HexMetrics.GetFirstCorner((HexDirection)d);
            Vector3 c2 = HexMetrics.GetSecondCorner((HexDirection)d);
            for (int s = 0; s < segments; s++)
            {
                Vector3 corner = c1.Lerp(c2, (float)s / segments);
                inner.Add(Perturbed(center + corner * (1f - Thickness)));
                outer.Add(Perturbed(center + corner * (1f + Thickness)));
                haloInner.Add(Perturbed(center + corner * (1f - halo)));
                haloOuter.Add(Perturbed(center + corner * (1f + halo)));
            }
        }

        _halo.Mesh = BuildRing(haloInner, haloOuter);
        _halo.Visible = true;

        _band.Mesh = BuildRing(inner, outer);
        _band.Visible = true;

        _fill.Mesh = BuildFan(Perturbed(center), haloInner);
        _fill.Visible = true;
    }

    /// <summary>A closed strip of quads between two rings of equal length.</summary>
    private static ArrayMesh BuildRing(
        System.Collections.Generic.List<Vector3> inner,
        System.Collections.Generic.List<Vector3> outer)
    {
        var vertices = new System.Collections.Generic.List<Vector3>();
        var indices = new System.Collections.Generic.List<int>();
        int count = inner.Count;

        for (int i = 0; i < count; i++)
        {
            int j = (i + 1) % count;   // wraps, which is what closes the ring
            int b = vertices.Count;
            vertices.Add(inner[i]);
            vertices.Add(inner[j]);
            vertices.Add(outer[i]);
            vertices.Add(outer[j]);

            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1);
            indices.Add(b + 1); indices.Add(b + 2); indices.Add(b + 3);
        }
        return Build(vertices, indices);
    }

    /// <summary>A triangle fan from the cell centre out to a closed ring.</summary>
    private static ArrayMesh BuildFan(
        Vector3 center, System.Collections.Generic.List<Vector3> ring)
    {
        var vertices = new System.Collections.Generic.List<Vector3> { center };
        var indices = new System.Collections.Generic.List<int>();
        foreach (Vector3 point in ring)
        {
            vertices.Add(point);
        }
        for (int i = 0; i < ring.Count; i++)
        {
            indices.Add(0);
            indices.Add(1 + ((i + 1) % ring.Count));
            indices.Add(1 + i);
        }
        return Build(vertices, indices);
    }

    private static ArrayMesh Build(
        System.Collections.Generic.List<Vector3> vertices,
        System.Collections.Generic.List<int> indices)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();

        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>Match the terrain's own vertex perturbation, then lift clear of it.</summary>
    private Vector3 Perturbed(Vector3 position)
    {
        Vector3 p = HexMetrics.Perturb(position);
        p.Y += Lift;
        return p;
    }
}
