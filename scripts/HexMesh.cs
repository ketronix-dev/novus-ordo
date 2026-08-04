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
    public bool UseCellData = false;
    public bool UseUv = false;
    public bool UseUv2 = false;
    /// <summary>
    /// Average normals across every primitive that shares a position, not just
    /// within one quad. The builder never welds vertices -- each Add* call
    /// appends fresh ones, because coincident vertices still differ in COLOR
    /// splat weights and CUSTOM0 cell indices -- so by default each quad
    /// smooths only against itself and a geometrically smooth slope still
    /// renders as banded facets. Off for meshes that *want* per-face normals:
    /// the river relies on NORMAL.y in its vertex shader to tell waterfall
    /// sheets from horizontal water, and averaging across the lip would smear
    /// that mask.
    /// </summary>
    public bool SmoothNormals = false;
    /// <summary>
    /// Drop triangles whose geometric normal points down. Perturb can displace
    /// adjacent edge vertices past each other -- its noise gradient times
    /// CellPerturbStrength locally exceeds their sub-unit spacing -- folding a
    /// sliver of the surface face-down. Such a sliver's footprint is, by the
    /// geometry of a fold, already covered by its neighbouring face-up
    /// triangles, so culling it costs nothing visually; keeping it either
    /// opens a see-through slit (back-face culling on) or z-fights its own
    /// covering surface (culling off). Terrain-only: genuinely steep terrain
    /// stays well above horizontal, so face-down there can only mean a fold.
    /// </summary>
    public bool DropDownwardFolds = false;

    private List<Vector3> _vertices;
    private List<Vector3> _cellIndices;
    private List<Color> _cellWeights;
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
        if (UseCellData)
        {
            _cellWeights = ListPool<Color>.Get();
            _cellIndices = ListPool<Vector3>.Get();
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
        if (DropDownwardFolds)
        {
            RemoveDownwardFolds(_vertices, _triangles);
        }
        if (_vertices.Count > 0)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _vertices.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = ComputeNormals(_vertices, _triangles, SmoothNormals);
            if (UseCellData)
            {
                // Weights ride the vertex COLOR channel; the three cell indices
                // ride CUSTOM0 (RGBA float) so UV/UV2 stay free for textures.
                arrays[(int)Mesh.ArrayType.Color] = _cellWeights.ToArray();
                var custom = new float[_cellIndices.Count * 4];
                for (int i = 0; i < _cellIndices.Count; i++)
                {
                    custom[i * 4] = _cellIndices[i].X;
                    custom[i * 4 + 1] = _cellIndices[i].Y;
                    custom[i * 4 + 2] = _cellIndices[i].Z;
                    custom[i * 4 + 3] = 0f;
                }
                arrays[(int)Mesh.ArrayType.Custom0] = custom;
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

            // CUSTOM0 needs its format declared in the surface flags: RGBA float
            // = ARRAY_CUSTOM_RGBA_FLOAT (7), shifted by ARRAY_FORMAT_CUSTOM0_SHIFT (13).
            var flags = (Mesh.ArrayFormat)((ulong)7 << 13);
            arrayMesh.AddSurfaceFromArrays(
                Mesh.PrimitiveType.Triangles, arrays,
                flags: UseCellData ? flags : (Mesh.ArrayFormat)0);
        }
        Mesh = arrayMesh;

        if (UseCollider)
        {
            _collisionShape.Shape = _vertices.Count > 0 ? arrayMesh.CreateTrimeshShape() : null;
        }

        ListPool<Vector3>.Add(_vertices);
        ListPool<int>.Add(_triangles);
        if (UseCellData)
        {
            ListPool<Color>.Add(_cellWeights);
            ListPool<Vector3>.Add(_cellIndices);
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

    // --- Cell data (indices in CUSTOM0, blend weights in COLOR) --------------

    public void AddTriangleCellData(Vector3 indices, Color weights1, Color weights2, Color weights3)
    {
        _cellIndices.Add(indices);
        _cellIndices.Add(indices);
        _cellIndices.Add(indices);
        _cellWeights.Add(weights1);
        _cellWeights.Add(weights2);
        _cellWeights.Add(weights3);
    }

    public void AddTriangleCellData(Vector3 indices, Color weights)
    {
        AddTriangleCellData(indices, weights, weights, weights);
    }

    public void AddQuadCellData(Vector3 indices, Color weights1, Color weights2, Color weights3, Color weights4)
    {
        _cellIndices.Add(indices);
        _cellIndices.Add(indices);
        _cellIndices.Add(indices);
        _cellIndices.Add(indices);
        _cellWeights.Add(weights1);
        _cellWeights.Add(weights2);
        _cellWeights.Add(weights3);
        _cellWeights.Add(weights4);
    }

    public void AddQuadCellData(Vector3 indices, Color weights1, Color weights2)
    {
        AddQuadCellData(indices, weights1, weights1, weights2, weights2);
    }

    public void AddQuadCellData(Vector3 indices, Color weights)
    {
        AddQuadCellData(indices, weights, weights, weights, weights);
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

    /// <summary>In-place removal of face-down triangles; see DropDownwardFolds.</summary>
    private static void RemoveDownwardFolds(List<Vector3> vertices, List<int> triangles)
    {
        int kept = 0;
        for (int t = 0; t < triangles.Count; t += 3)
        {
            Vector3 a = vertices[triangles[t]];
            Vector3 b = vertices[triangles[t + 1]];
            Vector3 c = vertices[triangles[t + 2]];
            if ((c - a).Cross(b - a).Y < -0.0001f)
            {
                continue;
            }
            triangles[kept] = triangles[t];
            triangles[kept + 1] = triangles[t + 1];
            triangles[kept + 2] = triangles[t + 2];
            kept += 3;
        }
        triangles.RemoveRange(kept, triangles.Count - kept);
    }

    private static Vector3[] ComputeNormals(List<Vector3> vertices, List<int> triangles, bool smooth)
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
            // Unnormalized: the cross product's length is twice the face area,
            // so accumulation is area-weighted and slivers can't dominate.
            Vector3 faceNormal = (c - a).Cross(b - a);
            normals[i1] += faceNormal;
            normals[i2] += faceNormal;
            normals[i3] += faceNormal;
        }

        if (smooth)
        {
            // Weld by position: pool the accumulated normals of every vertex
            // that sits at the same point, then hand the pooled sum back to
            // each of them. Positions are quantized to ~1/1024 world unit --
            // coincident vertices come from different call paths whose float
            // rounding may differ in the last few ulps, but never by more
            // than that. A point that fails to weld merely keeps its old
            // per-primitive normal, so the failure mode is the status quo.
            var sums = new Dictionary<Vector3I, Vector3>(vertices.Count);
            var keys = new Vector3I[vertices.Count];
            for (int i = 0; i < vertices.Count; i++)
            {
                Vector3 v = vertices[i];
                var key = new Vector3I(
                    Mathf.RoundToInt(v.X * 1024f),
                    Mathf.RoundToInt(v.Y * 1024f),
                    Mathf.RoundToInt(v.Z * 1024f));
                keys[i] = key;
                sums[key] = sums.TryGetValue(key, out Vector3 s) ? s + normals[i] : normals[i];
            }
            for (int i = 0; i < normals.Length; i++)
            {
                normals[i] = sums[keys[i]];
            }
        }

        for (int i = 0; i < normals.Length; i++)
        {
            normals[i] = normals[i].Length() > 0.0001f ? normals[i].Normalized() : Vector3.Up;
        }
        return normals;
    }
}
