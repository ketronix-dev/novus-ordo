using Godot;

namespace NovusOrdo;

/// <summary>
/// Draws a hex outline around a single cell, built from the same perturbed
/// corner positions the terrain itself is triangulated from, so it sits on the
/// ground and follows the cell's real, irregular shape instead of hovering above
/// it as a flat billboard.
/// </summary>
public partial class HexCellOutline : Node3D
{
    /// <summary>Thickness of the outline band, as a fraction of the cell radius.</summary>
    [Export] public float Thickness = 0.09f;

    /// <summary>Lift above the surface, just enough to clear it.</summary>
    [Export] public float Lift = 0.12f;

    [Export] public Color LineColor = new(1f, 0.95f, 0.6f);

    private MeshInstance3D _mesh;
    private StandardMaterial3D _material;

    public override void _Ready()
    {
        _material = new StandardMaterial3D
        {
            AlbedoColor = LineColor,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            // Ride slightly toward the camera so the band never fights the ground.
            NoDepthTest = false,
            RenderPriority = 5,
        };

        _mesh = new MeshInstance3D { MaterialOverride = _material, Visible = false };
        AddChild(_mesh);
    }

    public void Hide()
    {
        if (_mesh != null)
        {
            _mesh.Visible = false;
        }
    }

    /// <summary>Rebuild the outline around the given cell.</summary>
    public void ShowFor(HexCell cell)
    {
        if (_mesh == null || cell == null)
        {
            Hide();
            return;
        }

        Vector3 center = cell.Position;
        var vertices = new System.Collections.Generic.List<Vector3>();
        var indices = new System.Collections.Generic.List<int>();

        // One quad per hex edge, spanning from just inside the solid corner to
        // just outside it, so the band traces the cell boundary.
        for (int d = 0; d < 6; d++)
        {
            Vector3 c1 = HexMetrics.GetFirstSolidCorner((HexDirection)d);
            Vector3 c2 = HexMetrics.GetSecondSolidCorner((HexDirection)d);

            Vector3 innerA = Perturbed(center + c1 * (1f - Thickness));
            Vector3 innerB = Perturbed(center + c2 * (1f - Thickness));
            Vector3 outerA = Perturbed(center + c1 * (1f + Thickness));
            Vector3 outerB = Perturbed(center + c2 * (1f + Thickness));

            int b = vertices.Count;
            vertices.Add(innerA);
            vertices.Add(innerB);
            vertices.Add(outerA);
            vertices.Add(outerB);

            indices.Add(b); indices.Add(b + 2); indices.Add(b + 1);
            indices.Add(b + 1); indices.Add(b + 2); indices.Add(b + 3);
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();

        var arrayMesh = new ArrayMesh();
        arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _mesh.Mesh = arrayMesh;
        _mesh.Visible = true;
    }

    /// <summary>Match the terrain's own vertex perturbation, then lift clear of it.</summary>
    private Vector3 Perturbed(Vector3 position)
    {
        Vector3 p = HexMetrics.Perturb(position);
        p.Y += Lift;
        return p;
    }
}
