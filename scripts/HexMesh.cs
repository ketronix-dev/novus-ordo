using System.Collections.Generic;
using Godot;

namespace NovusOrdo;

/// <summary>
/// Triangulates all hex cells into a single ArrayMesh with per-vertex colors,
/// blending only in the outer edge/corner regions, and builds a matching
/// trimesh collider for mouse picking.
/// </summary>
public partial class HexMesh : MeshInstance3D
{
    private readonly List<Vector3> _vertices = new();
    private readonly List<Color> _colors = new();
    private readonly List<int> _triangles = new();

    private StaticBody3D _body;
    private CollisionShape3D _collisionShape;

    public override void _Ready()
    {
        _body = new StaticBody3D();
        AddChild(_body);
        _collisionShape = new CollisionShape3D();
        _body.AddChild(_collisionShape);

        var material = new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            Roughness = 0.9f,
        };
        MaterialOverride = material;
    }

    public void Triangulate(HexCell[] cells)
    {
        _vertices.Clear();
        _colors.Clear();
        _triangles.Clear();

        foreach (HexCell cell in cells)
        {
            Triangulate(cell);
        }

        BuildMesh();
    }

    private void Triangulate(HexCell cell)
    {
        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            Triangulate(d, cell);
        }
    }

    private void Triangulate(HexDirection direction, HexCell cell)
    {
        Vector3 center = cell.Position;
        Vector3 v1 = center + HexMetrics.GetFirstSolidCorner(direction);
        Vector3 v2 = center + HexMetrics.GetSecondSolidCorner(direction);

        AddTriangle(center, v1, v2);
        AddTriangleColor(cell.Color);

        if (direction <= HexDirection.SE)
        {
            TriangulateConnection(direction, cell, v1, v2);
        }
    }

    private void TriangulateConnection(HexDirection direction, HexCell cell, Vector3 v1, Vector3 v2)
    {
        HexCell neighbor = cell.GetNeighbor(direction);
        if (neighbor == null)
        {
            return;
        }

        Vector3 bridge = HexMetrics.GetBridge(direction);
        Vector3 v3 = v1 + bridge;
        Vector3 v4 = v2 + bridge;

        AddQuad(v1, v2, v3, v4);
        AddQuadColor(cell.Color, neighbor.Color);

        HexCell nextNeighbor = cell.GetNeighbor(direction.Next());
        if (direction <= HexDirection.E && nextNeighbor != null)
        {
            AddTriangle(v2, v4, v2 + HexMetrics.GetBridge(direction.Next()));
            AddTriangleColor(cell.Color, neighbor.Color, nextNeighbor.Color);
        }
    }

    // --- Geometry helpers ---------------------------------------------------
    // Godot treats clockwise winding (from the front) as front-facing, so the
    // index order is mirrored relative to the classic Unity ordering to keep
    // faces pointing up.

    private void AddTriangle(Vector3 v1, Vector3 v2, Vector3 v3)
    {
        int index = _vertices.Count;
        _vertices.Add(v1);
        _vertices.Add(v2);
        _vertices.Add(v3);
        _triangles.Add(index);
        _triangles.Add(index + 2);
        _triangles.Add(index + 1);
    }

    private void AddTriangleColor(Color color)
    {
        _colors.Add(color);
        _colors.Add(color);
        _colors.Add(color);
    }

    private void AddTriangleColor(Color c1, Color c2, Color c3)
    {
        _colors.Add(c1);
        _colors.Add(c2);
        _colors.Add(c3);
    }

    private void AddQuad(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4)
    {
        int index = _vertices.Count;
        _vertices.Add(v1);
        _vertices.Add(v2);
        _vertices.Add(v3);
        _vertices.Add(v4);
        _triangles.Add(index);
        _triangles.Add(index + 1);
        _triangles.Add(index + 2);
        _triangles.Add(index + 1);
        _triangles.Add(index + 3);
        _triangles.Add(index + 2);
    }

    private void AddQuadColor(Color c1, Color c2)
    {
        _colors.Add(c1);
        _colors.Add(c1);
        _colors.Add(c2);
        _colors.Add(c2);
    }

    private void BuildMesh()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = _vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = _triangles.ToArray();

        // The grid is still flat, so every vertex normal points straight up.
        var normals = new Vector3[_vertices.Count];
        for (int i = 0; i < normals.Length; i++)
        {
            normals[i] = Vector3.Up;
        }
        arrays[(int)Mesh.ArrayType.Normal] = normals;

        var arrayMesh = new ArrayMesh();
        arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        Mesh = arrayMesh;

        _collisionShape.Shape = arrayMesh.CreateTrimeshShape();
    }
}
