using System.Collections.Generic;
using Godot;

namespace NovusOrdo;

/// <summary>
/// A generic mesh builder. It accumulates vertices/colors/uvs/indices via the
/// Add methods, then commits them to an ArrayMesh (with optional collider).
/// Terrain and rivers are both built with instances of this class.
/// </summary>
public partial class HexMesh : MeshInstance3D
{
    public bool UseCollider = false;
    public bool UseColors = false;
    public bool UseUv = false;
    public bool UseUv2 = false;

    private List<Vector3> _vertices;
    private List<Color> _colors;
    private List<Vector2> _uvs;
    private List<Vector2> _uv2s;
    private List<int> _triangles;

    private StaticBody3D _body;
    private CollisionShape3D _collisionShape;

    public override void _Ready()
    {
        if (UseCollider)
        {
            _body = new StaticBody3D();
            AddChild(_body);
            _collisionShape = new CollisionShape3D();
            _body.AddChild(_collisionShape);
        }
    }

    public void Clear()
    {
        _vertices = ListPool<Vector3>.Get();
        _triangles = ListPool<int>.Get();
        if (UseColors)
        {
            _colors = ListPool<Color>.Get();
        }
        if (UseUv)
        {
            _uvs = ListPool<Vector2>.Get();
        }
        if (UseUv2)
        {
            _uv2s = ListPool<Vector2>.Get();
        }
    }

    public void Apply()
    {
        var arrayMesh = new ArrayMesh();
        if (_vertices.Count > 0)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _vertices.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = ComputeNormals(_vertices, _triangles);
            if (UseColors)
            {
                arrays[(int)Mesh.ArrayType.Color] = _colors.ToArray();
            }
            if (UseUv)
            {
                arrays[(int)Mesh.ArrayType.TexUV] = _uvs.ToArray();
            }
            if (UseUv2)
            {
                arrays[(int)Mesh.ArrayType.TexUV2] = _uv2s.ToArray();
            }
            arrays[(int)Mesh.ArrayType.Index] = _triangles.ToArray();
            arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        }
        Mesh = arrayMesh;

        if (UseCollider)
        {
            _collisionShape.Shape = _vertices.Count > 0 ? arrayMesh.CreateTrimeshShape() : null;
        }

        ListPool<Vector3>.Add(_vertices);
        ListPool<int>.Add(_triangles);
        if (UseColors)
        {
            ListPool<Color>.Add(_colors);
        }
        if (UseUv)
        {
            ListPool<Vector2>.Add(_uvs);
        }
        if (UseUv2)
        {
            ListPool<Vector2>.Add(_uv2s);
        }
    }

    // --- Perturbed adders ---------------------------------------------------

    public void AddTriangle(Vector3 v1, Vector3 v2, Vector3 v3)
    {
        int index = _vertices.Count;
        _vertices.Add(HexMetrics.Perturb(v1));
        _vertices.Add(HexMetrics.Perturb(v2));
        _vertices.Add(HexMetrics.Perturb(v3));
        _triangles.Add(index);
        _triangles.Add(index + 2);
        _triangles.Add(index + 1);
    }

    public void AddTriangleUnperturbed(Vector3 v1, Vector3 v2, Vector3 v3)
    {
        int index = _vertices.Count;
        _vertices.Add(v1);
        _vertices.Add(v2);
        _vertices.Add(v3);
        _triangles.Add(index);
        _triangles.Add(index + 2);
        _triangles.Add(index + 1);
    }

    public void AddQuad(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4)
    {
        int index = _vertices.Count;
        _vertices.Add(HexMetrics.Perturb(v1));
        _vertices.Add(HexMetrics.Perturb(v2));
        _vertices.Add(HexMetrics.Perturb(v3));
        _vertices.Add(HexMetrics.Perturb(v4));
        _triangles.Add(index);
        _triangles.Add(index + 1);
        _triangles.Add(index + 2);
        _triangles.Add(index + 1);
        _triangles.Add(index + 3);
        _triangles.Add(index + 2);
    }

    public void AddQuadUnperturbed(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4)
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

    // --- Colors -------------------------------------------------------------

    public void AddTriangleColor(Color color)
    {
        _colors.Add(color);
        _colors.Add(color);
        _colors.Add(color);
    }

    public void AddTriangleColor(Color c1, Color c2, Color c3)
    {
        _colors.Add(c1);
        _colors.Add(c2);
        _colors.Add(c3);
    }

    public void AddQuadColor(Color color)
    {
        _colors.Add(color);
        _colors.Add(color);
        _colors.Add(color);
        _colors.Add(color);
    }

    public void AddQuadColor(Color c1, Color c2)
    {
        _colors.Add(c1);
        _colors.Add(c1);
        _colors.Add(c2);
        _colors.Add(c2);
    }

    public void AddQuadColor(Color c1, Color c2, Color c3, Color c4)
    {
        _colors.Add(c1);
        _colors.Add(c2);
        _colors.Add(c3);
        _colors.Add(c4);
    }

    // --- UVs ----------------------------------------------------------------

    public void AddTriangleUV(Vector2 uv1, Vector2 uv2, Vector2 uv3)
    {
        _uvs.Add(uv1);
        _uvs.Add(uv2);
        _uvs.Add(uv3);
    }

    public void AddQuadUV(Vector2 uv1, Vector2 uv2, Vector2 uv3, Vector2 uv4)
    {
        _uvs.Add(uv1);
        _uvs.Add(uv2);
        _uvs.Add(uv3);
        _uvs.Add(uv4);
    }

    public void AddQuadUV(float uMin, float uMax, float vMin, float vMax)
    {
        _uvs.Add(new Vector2(uMin, vMin));
        _uvs.Add(new Vector2(uMax, vMin));
        _uvs.Add(new Vector2(uMin, vMax));
        _uvs.Add(new Vector2(uMax, vMax));
    }

    // Terrain type indices per vertex (index1,index2 in UV, index3 in UV2.x).
    public void AddTriangleTerrainTypes(Vector3 types)
    {
        for (int i = 0; i < 3; i++)
        {
            _uvs.Add(new Vector2(types.X, types.Y));
            _uv2s.Add(new Vector2(types.Z, 0f));
        }
    }

    public void AddQuadTerrainTypes(Vector3 types)
    {
        for (int i = 0; i < 4; i++)
        {
            _uvs.Add(new Vector2(types.X, types.Y));
            _uv2s.Add(new Vector2(types.Z, 0f));
        }
    }

    public void AddTriangleUV2(Vector2 uv1, Vector2 uv2, Vector2 uv3)
    {
        _uv2s.Add(uv1);
        _uv2s.Add(uv2);
        _uv2s.Add(uv3);
    }

    public void AddQuadUV2(Vector2 uv1, Vector2 uv2, Vector2 uv3, Vector2 uv4)
    {
        _uv2s.Add(uv1);
        _uv2s.Add(uv2);
        _uv2s.Add(uv3);
        _uv2s.Add(uv4);
    }

    private static Vector3[] ComputeNormals(List<Vector3> vertices, List<int> triangles)
    {
        var normals = new Vector3[vertices.Count];
        for (int t = 0; t < triangles.Count; t += 3)
        {
            int i1 = triangles[t];
            int i2 = triangles[t + 1];
            int i3 = triangles[t + 2];
            Vector3 a = vertices[i1];
            Vector3 b = vertices[i2];
            Vector3 c = vertices[i3];
            Vector3 faceNormal = (c - a).Cross(b - a);
            normals[i1] += faceNormal;
            normals[i2] += faceNormal;
            normals[i3] += faceNormal;
        }
        for (int i = 0; i < normals.Length; i++)
        {
            normals[i] = normals[i].Length() > 0.0001f ? normals[i].Normalized() : Vector3.Up;
        }
        return normals;
    }
}
