using System.Collections.Generic;
using Godot;

namespace NovusOrdo;

/// <summary>
/// Triangulates all hex cells into a single ArrayMesh with per-vertex colors,
/// and builds a matching trimesh collider for mouse picking.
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
        Vector3 center = cell.Position;
        for (int i = 0; i < 6; i++)
        {
            AddTriangle(
                center,
                center + HexMetrics.Corners[i],
                center + HexMetrics.Corners[i + 1]);
            AddTriangleColor(cell.Color);
        }
    }

    private void AddTriangle(Vector3 v1, Vector3 v2, Vector3 v3)
    {
        int index = _vertices.Count;
        _vertices.Add(v1);
        _vertices.Add(v2);
        _vertices.Add(v3);
        // Godot treats clockwise winding (viewed from the front) as front-facing,
        // so reverse the last two indices to make the top face visible from above.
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

    private void BuildMesh()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = _vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = _triangles.ToArray();

        // All triangles are coplanar and face up in stage 1.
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
