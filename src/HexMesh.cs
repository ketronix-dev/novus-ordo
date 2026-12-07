using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// A generic mesh builder. It accumulates vertices/colors/uvs/indices via the
/// Add methods, then commits them to an interleaved vertex array that is
/// uploaded to the GPU on first draw (with optional CPU-side triangles for
/// picking). Terrain and rivers are both built with instances of this class.
/// </summary>
public sealed class HexMesh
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
    /// Add HexMetrics.MountainRise to every vertex this mesh places. On for the
    /// meshes that sit on the ground (terrain, rivers, roads) and off for the
    /// water surfaces, which must stay level -- a mountain's foot can reach one
    /// cell past its own, and lifting the sea there would tilt the water plane.
    /// </summary>
    public bool ApplyMountainRise = false;

    /// <summary>
    /// Give this layer the ground's vertical relief. Set on the layers that are
    /// the ground or lie on it -- terrain and roads. Deliberately not set on the
    /// river layer: that mesh is a water surface, and it meets the flat lake and
    /// sea surfaces at every river mouth, so lifting it would open a step at the
    /// estuary. Its bed moves underneath it either way, and the surface sits far
    /// enough above the bed to absorb that.
    /// </summary>
    public bool ApplyGroundRelief = false;

    private List<Vector3> _vertices;
    private List<Vector3> _cellIndices;
    private List<ColorF> _cellWeights;
    private List<Vector2> _uvs;
    private List<Vector2> _uv2s;
    private List<int> _triangles;

    /// <summary>
    /// Floats per vertex in the interleaved layout every hex shader reads:
    /// position (location 0), normal (1), cell indices (2), cell weights (3),
    /// uv (4), uv2 (5).
    /// </summary>
    public const int FloatsPerVertex = 16;

    /// <summary>Interleaved vertex data from the last Apply, three vertices per triangle.</summary>
    public float[] VertexData { get; private set; } = Array.Empty<float>();

    public int VertexCount { get; private set; }

    /// <summary>World-space positions, three per triangle, kept only when UseCollider is set.</summary>
    public Vector3[] CollisionTriangles { get; private set; } = Array.Empty<Vector3>();

    public Vector3 BoundsMin { get; private set; }
    public Vector3 BoundsMax { get; private set; }

    private uint _vao, _vbo;
    private bool _uploaded = true;

    public void Clear()
    {
        _vertices = ListPool<Vector3>.Get();
        _triangles = ListPool<int>.Get();
        if (UseCellData)
        {
            _cellWeights = ListPool<ColorF>.Get();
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
        Vector3[] normals = ComputeNormals(_vertices, _triangles, SmoothNormals);
        int count = _triangles.Count;
        var data = new float[count * FloatsPerVertex];
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (int t = 0; t < count; t += 3)
        {
            // The builder winds triangles clockwise (seen from their front);
            // OpenGL treats counter-clockwise as front, so emit each one with
            // its last two corners swapped.
            for (int k = 0; k < 3; k++)
            {
                int i = _triangles[t + (k == 0 ? 0 : 3 - k)];
                int o = (t + k) * FloatsPerVertex;
                Vector3 v = _vertices[i];
                Vector3 n = normals[i];
                data[o] = v.X; data[o + 1] = v.Y; data[o + 2] = v.Z;
                data[o + 3] = n.X; data[o + 4] = n.Y; data[o + 5] = n.Z;
                if (UseCellData)
                {
                    Vector3 ci = _cellIndices[i];
                    ColorF w = _cellWeights[i];
                    data[o + 6] = ci.X; data[o + 7] = ci.Y; data[o + 8] = ci.Z;
                    data[o + 9] = w.R; data[o + 10] = w.G; data[o + 11] = w.B;
                }
                if (UseUv)
                {
                    data[o + 12] = _uvs[i].X; data[o + 13] = _uvs[i].Y;
                }
                if (UseUv2)
                {
                    data[o + 14] = _uv2s[i].X; data[o + 15] = _uv2s[i].Y;
                }
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
        }

        VertexData = data;
        VertexCount = count;
        BoundsMin = count > 0 ? min : Vector3.Zero;
        BoundsMax = count > 0 ? max : Vector3.Zero;
        _uploaded = false;

        if (UseCollider)
        {
            var tris = new Vector3[count];
            for (int t = 0; t < count; t++)
            {
                tris[t] = _vertices[_triangles[t]];
            }
            CollisionTriangles = tris;
        }

        ListPool<Vector3>.Add(_vertices);
        ListPool<int>.Add(_triangles);
        if (UseCellData)
        {
            ListPool<ColorF>.Add(_cellWeights);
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

    /// <summary>Draw with whatever shader is bound, uploading the last Apply first if needed.</summary>
    public unsafe void Draw()
    {
        if (!_uploaded)
        {
            Upload();
        }
        if (VertexCount == 0)
        {
            return;
        }
        Rlgl.EnableVertexArray(_vao);
        Rlgl.DrawVertexArray(0, VertexCount);
        Rlgl.DisableVertexArray();
    }

    private unsafe void Upload()
    {
        _uploaded = true;
        Release();
        if (VertexCount == 0)
        {
            return;
        }
        _vao = Rlgl.LoadVertexArray();
        Rlgl.EnableVertexArray(_vao);
        fixed (float* p = VertexData)
        {
            _vbo = Rlgl.LoadVertexBuffer(p, VertexData.Length * sizeof(float), false);
        }
        const int stride = FloatsPerVertex * sizeof(float);
        const int glFloat = 0x1406;
        int[] sizes = { 3, 3, 3, 3, 2, 2 };
        int offset = 0;
        for (uint a = 0; a < sizes.Length; a++)
        {
            Rlgl.SetVertexAttribute(a, sizes[a], glFloat, false, stride, offset * sizeof(float));
            Rlgl.EnableVertexAttribute(a);
            offset += sizes[a];
        }
        Rlgl.DisableVertexArray();
        // The GPU copy is all that is needed from here on.
        VertexData = Array.Empty<float>();
    }

    /// <summary>Free the GPU buffers; the mesh re-uploads on its next Apply and Draw.</summary>
    public void Release()
    {
        if (_vao != 0)
        {
            Rlgl.UnloadVertexArray(_vao);
            _vao = 0;
        }
        if (_vbo != 0)
        {
            Rlgl.UnloadVertexBuffer(_vbo);
            _vbo = 0;
        }
    }

    // --- Perturbed adders ---------------------------------------------------

    /// <summary>
    /// Perturb a vertex and, for ground meshes, lift it onto the mountain
    /// height field. Both steps are pure functions of the vertex position, so
    /// any two meshes emitting the same vertex land on the same point and the
    /// terrain stays watertight. The rise is sampled at the *perturbed* XZ --
    /// the position the vertex actually occupies -- so the shader's
    /// height-driven snow line agrees with the geometry.
    /// </summary>
    private Vector3 Place(Vector3 v)
    {
        Vector3 p = HexMetrics.Perturb(v);
        if (ApplyGroundRelief)
        {
            p.Y += HexMetrics.GroundRelief(p);
        }
        if (ApplyMountainRise)
        {
            p.Y += HexMetrics.MountainRise(p);
        }
        return p;
    }

    public void AddTriangle(Vector3 v1, Vector3 v2, Vector3 v3)
    {
        int index = _vertices.Count;
        _vertices.Add(Place(v1));
        _vertices.Add(Place(v2));
        _vertices.Add(Place(v3));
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
        _vertices.Add(Place(v1));
        _vertices.Add(Place(v2));
        _vertices.Add(Place(v3));
        _vertices.Add(Place(v4));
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

    public void AddTriangleCellData(Vector3 indices, ColorF weights1, ColorF weights2, ColorF weights3)
    {
        _cellIndices.Add(indices);
        _cellIndices.Add(indices);
        _cellIndices.Add(indices);
        _cellWeights.Add(weights1);
        _cellWeights.Add(weights2);
        _cellWeights.Add(weights3);
    }

    public void AddTriangleCellData(Vector3 indices, ColorF weights)
    {
        AddTriangleCellData(indices, weights, weights, weights);
    }

    public void AddQuadCellData(Vector3 indices, ColorF weights1, ColorF weights2, ColorF weights3, ColorF weights4)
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

    public void AddQuadCellData(Vector3 indices, ColorF weights1, ColorF weights2)
    {
        AddQuadCellData(indices, weights1, weights1, weights2, weights2);
    }

    public void AddQuadCellData(Vector3 indices, ColorF weights)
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
            var sums = new Dictionary<(int, int, int), Vector3>(vertices.Count);
            var keys = new (int, int, int)[vertices.Count];
            for (int i = 0; i < vertices.Count; i++)
            {
                Vector3 v = vertices[i];
                var key = (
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
