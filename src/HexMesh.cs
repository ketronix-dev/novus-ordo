using System.Runtime.InteropServices;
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
    /// the ground or lie on it: terrain, rivers and roads. A river surface has to
    /// follow its bed, or the relief lifts the bed through the water.
    /// </summary>
    public bool ApplyGroundRelief = false;

    /// <summary>
    /// Times to halve the edges the surface bends across, bowing each new
    /// vertex onto a curve, so creases at slope tops and feet, hex corners and
    /// summits read as rounded. Needs SmoothNormals; only meaningful with cell
    /// data and no uvs (the terrain layer).
    /// </summary>
    public int CurveSubdivisions = 0;

    /// <summary>
    /// Upload as 32 bytes a vertex instead of 64: position, the normal packed
    /// into 10 bits a component, integer cell indices and 8-bit cell weights,
    /// no uvs. For the terrain, which holds nearly every vertex: it halves the
    /// GPU copy (system RAM on an integrated GPU). Not for meshes that keep
    /// other data in the weights or uv slots (lit features: albedo, roughness).
    /// </summary>
    public bool CompactVertices = false;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct CompactVertex
    {
        public Vector3 Position;
        public uint Normal;            // GL_INT_2_10_10_10_REV, signed normalized
        public uint Cell0, Cell1, Cell2;
        public uint Weights;           // 4 x unsigned byte, normalized

        public static uint PackNormal(float x, float y, float z)
        {
            static uint Bits(float v) => (uint)Mathf.RoundToInt(Math.Clamp(v, -1f, 1f) * 511f) & 0x3FF;
            return Bits(x) | Bits(y) << 10 | Bits(z) << 20;
        }

        public static uint PackWeights(float r, float g, float b, float bank)
        {
            static uint Byte(float v) => (uint)Mathf.RoundToInt(Math.Clamp(v, 0f, 1f) * 255f);
            return Byte(r) | Byte(g) << 8 | Byte(b) << 16 | Byte(bank) << 24;
        }
    }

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

    /// <summary>Unique vertices in <see cref="VertexData"/>; 0 means the mesh is empty.</summary>
    public int VertexCount { get; private set; }

    /// <summary>Triangle list into <see cref="VertexData"/>, CCW front (GL convention).</summary>
    public int[] Indices { get; private set; } = Array.Empty<int>();

    /// <summary>Unsplit terrain triangles into the same welded vertices, also CCW.</summary>
    public int[] FarIndices { get; private set; } = Array.Empty<int>();

    // Collision geometry, kept only when UseCollider is set: one world-space position per
    // welded vertex and 16-bit triangle indices into them (the GL winding), 18 bytes a
    // triangle where three positions each took 36. Always the full-detail surface.
    private Vector3[] _collisionPositions = Array.Empty<Vector3>();
    private ushort[] _collisionIndices = Array.Empty<ushort>();

    /// <summary>Bytes held by the collision geometry (not counting the grid buckets).</summary>
    public long CollisionBytes => _collisionPositions.Length * 12L + _collisionIndices.Length * 2L;

    /// <summary>Corners of the collision triangle at offset <paramref name="t"/> (a multiple of 3).</summary>
    public void CollisionTriangle(int t, out Vector3 a, out Vector3 b, out Vector3 c)
    {
        a = _collisionPositions[_collisionIndices[t]];
        b = _collisionPositions[_collisionIndices[t + 1]];
        c = _collisionPositions[_collisionIndices[t + 2]];
    }

    public const float BucketSize = 2f;
    private int _bucketsX, _bucketsZ;

    public int BucketsX => _bucketsX;
    public int BucketsZ => _bucketsZ;

    /// <summary>Collision triangles (offsets for <see cref="CollisionTriangle"/>) in grid square (bx, bz).</summary>
    public ReadOnlySpan<int> BucketTriangles(int bx, int bz)
    {
        int b = bz * _bucketsX + bx;
        return _bucketTriangles.AsSpan(_bucketStart[b], _bucketStart[b + 1] - _bucketStart[b]);
    }
    private int[] _bucketStart = Array.Empty<int>(), _bucketTriangles = Array.Empty<int>();

    /// <summary>
    /// Collision triangles (as offsets for <see cref="CollisionTriangle"/>)
    /// whose XZ box overlaps the 2-unit grid square holding (x, z); empty
    /// outside the bounds. Lets a height probe test a handful of triangles
    /// instead of a whole chunk.
    /// </summary>
    public ReadOnlySpan<int> CollisionTrianglesNear(float x, float z)
    {
        int bx = (int)MathF.Floor((x - BoundsMin.X) / BucketSize);
        int bz = (int)MathF.Floor((z - BoundsMin.Z) / BucketSize);
        if (bx < 0 || bz < 0 || bx >= _bucketsX || bz >= _bucketsZ)
        {
            return ReadOnlySpan<int>.Empty;
        }
        return BucketTriangles(bx, bz);
    }

    /// <summary>Highest point of this chunk's full-detail terrain at local XZ.</summary>
    public float? HeightAt(float x, float z)
    {
        float? best = null;
        foreach (int t in CollisionTrianglesNear(x, z))
        {
            CollisionTriangle(t, out Vector3 a, out Vector3 b, out Vector3 c);
            // Barycentric weights in XZ; either winding.
            float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(det) < 1e-9f) continue;
            float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / det;
            float v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / det;
            if (u < 0f || v < 0f || u + v > 1f) continue;
            float y = u * a.Y + v * b.Y + (1f - u - v) * c.Y;
            best = best == null ? y : MathF.Max(best.Value, y);
        }
        return best;
    }

    private void BuildBuckets()
    {
        _bucketsX = (int)((BoundsMax.X - BoundsMin.X) / BucketSize) + 1;
        _bucketsZ = (int)((BoundsMax.Z - BoundsMin.Z) / BucketSize) + 1;
        _bucketStart = new int[_bucketsX * _bucketsZ + 1];
        (int x0, int x1, int z0, int z1) Range(int t)
        {
            CollisionTriangle(t, out Vector3 a, out Vector3 b, out Vector3 c);
            return (
                (int)((MathF.Min(a.X, MathF.Min(b.X, c.X)) - BoundsMin.X) / BucketSize),
                (int)((MathF.Max(a.X, MathF.Max(b.X, c.X)) - BoundsMin.X) / BucketSize),
                (int)((MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) - BoundsMin.Z) / BucketSize),
                (int)((MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) - BoundsMin.Z) / BucketSize));
        }
        // Counting pass, prefix sum, then fill: one flat array, no per-bucket lists.
        for (int t = 0; t < _collisionIndices.Length; t += 3)
        {
            var (x0, x1, z0, z1) = Range(t);
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    _bucketStart[z * _bucketsX + x + 1]++;
                }
            }
        }
        for (int b = 1; b < _bucketStart.Length; b++)
        {
            _bucketStart[b] += _bucketStart[b - 1];
        }
        _bucketTriangles = new int[_bucketStart[^1]];
        int[] fill = _bucketStart[..^1];
        for (int t = 0; t < _collisionIndices.Length; t += 3)
        {
            var (x0, x1, z0, z1) = Range(t);
            for (int z = z0; z <= z1; z++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    _bucketTriangles[fill[z * _bucketsX + x]++] = t;
                }
            }
        }
    }

    public Vector3 BoundsMin { get; private set; }
    public Vector3 BoundsMax { get; private set; }

    private uint _vao, _vbo, _ebo;
    private int _drawCount, _farDrawCount;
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
        Vector3[] normals = ComputeNormals(
            _vertices, _triangles, SmoothNormals, out int[] point, out Dictionary<long, int> edgeUses,
            out Dictionary<(int, int, int), Vector3> seamSums);
        var seamIds = new Dictionary<(int, int, int), List<int>>();
        FarIndices = Array.Empty<int>();
        if (CurveSubdivisions > 0 && SmoothNormals)
        {
            FarIndices = new int[_triangles.Count];
            normals = SubdivideCurves(normals, point, edgeUses);
        }
        int count = _triangles.Count;
        // Weld identical vertex records. The builder emits three fresh
        // vertices per triangle, but neighbouring triangles mostly repeat the
        // same position, normal, cell data and uvs bit for bit (every placement
        // is a pure function of position), so sharing them lets the GPU run
        // the vertex shader once per vertex instead of once per corner.
        var unique = new Dictionary<(Vector4, Vector4, Vector4, Vector4), int>(count / 2);
        var data = new List<float>(count * FloatsPerVertex / 2);
        var indices = new int[count];
        Span<float> r = stackalloc float[FloatsPerVertex];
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
                Vector3 v = _vertices[i];
                Vector3 n = normals[i];
                r.Clear();
                r[0] = v.X; r[1] = v.Y; r[2] = v.Z;
                r[3] = n.X; r[4] = n.Y; r[5] = n.Z;
                if (UseCellData)
                {
                    Vector3 ci = _cellIndices[i];
                    ColorF w = _cellWeights[i];
                    r[6] = ci.X; r[7] = ci.Y; r[8] = ci.Z;
                    r[9] = w.R; r[10] = w.G; r[11] = w.B;
                    // Terrain uses the spare weight byte for wet riverbanks.
                    if (CompactVertices) r[12] = 1f - w.A;
                }
                if (UseUv)
                {
                    r[12] = _uvs[i].X; r[13] = _uvs[i].Y;
                }
                if (UseUv2)
                {
                    r[14] = _uv2s[i].X; r[15] = _uv2s[i].Y;
                }
                var key = (new Vector4(r[..4]), new Vector4(r[4..8]), new Vector4(r[8..12]), new Vector4(r[12..]));
                if (!unique.TryGetValue(key, out int id))
                {
                    id = unique.Count;
                    unique.Add(key, id);
                    foreach (float f in r)
                    {
                        data.Add(f);
                    }
                    if (seamSums != null && seamSums.ContainsKey(PointKey(v)))
                    {
                        (seamIds.TryGetValue(PointKey(v), out List<int> list) ? list : seamIds[PointKey(v)] = new List<int>()).Add(id);
                    }
                }
                indices[t + k] = id;
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
        }

        VertexData = data.ToArray();
        VertexCount = unique.Count;
        Seam = new SeamPoint[seamIds.Count];
        int s = 0;
        foreach ((var key, List<int> ids) in seamIds)
        {
            Vector3 sum = seamSums[key];
            Seam[s++] = new SeamPoint(key, sum, ids.ToArray()) { Applied = sum.Length() > 0.0001f ? sum.Normalized() : Vector3.Up };
        }
        Indices = indices;
        // Split recorded each parent corner's offset in the fine triangle list.
        for (int i = 0; i < FarIndices.Length; i++)
        {
            FarIndices[i] = indices[FarIndices[i]];
        }
        BoundsMin = count > 0 ? min : Vector3.Zero;
        BoundsMax = count > 0 ? max : Vector3.Zero;
        _uploaded = false;

        if (UseCollider)
        {
            // shortcut: 16-bit collision indices; a terrain chunk peaks near 18k vertices.
            // Past 65536 this fails loudly rather than pick the wrong triangle.
            if (VertexCount > ushort.MaxValue + 1)
            {
                throw new InvalidOperationException($"Collision mesh has {VertexCount} vertices, over 16-bit indices");
            }
            var positions = new Vector3[VertexCount];
            for (int i = 0; i < positions.Length; i++)
            {
                positions[i] = new Vector3(VertexData[i * FloatsPerVertex], VertexData[i * FloatsPerVertex + 1], VertexData[i * FloatsPerVertex + 2]);
            }
            _collisionPositions = positions;
            _collisionIndices = Array.ConvertAll(indices, i => (ushort)i);
            BuildBuckets();
        }

        // Reorder only the draw lists, after collision has copied the original
        // triangle order. Apply runs on chunk workers; Upload is single-threaded.
        if (CompactVertices)
        {
            OptimizeVertexCache(Indices);
            OptimizeVertexCache(FarIndices);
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

    private unsafe void OptimizeVertexCache(int[] indices)
    {
        if (indices.Length == 0)
        {
            return;
        }
        fixed (int* p = indices)
        {
            MeshOptimizer.Meshopt.OptimizeVertexCache((uint*)p, (uint*)p, (nuint)indices.Length, (nuint)VertexCount);
        }
    }

    /// <summary>
    /// A point on the mesh's open boundary, where it meets another chunk's
    /// mesh. Its normal can only see this side's faces, so HexGrid pools
    /// <see cref="Sum"/> across every chunk sharing the point and hands the
    /// result back through <see cref="SetSeamNormal"/>; otherwise the two
    /// chunks shade the seam differently and it shows as a line.
    /// </summary>
    public sealed record SeamPoint((int, int, int) Key, Vector3 Sum, int[] Ids)
    {
        public Vector3 Applied;
    }

    /// <summary>Boundary points from the last Apply (smooth-normal meshes only).</summary>
    public SeamPoint[] Seam { get; private set; } = Array.Empty<SeamPoint>();

    // Fifteen tightly spaced channel rows shrink the normal filter to a
    // fraction of the surrounding fan. Sample the uncut slope at fan scale.
    public void SmoothSpringNormals(Vector3 center)
    {
        float[] v = VertexData;
        const float span = HexMetrics.OuterRadius * HexMetrics.SolidFactor;
        for (int i = 0; i < v.Length; i += FloatsPerVertex)
        {
            Vector3 p = new(v[i], 0f, v[i + 2]);
            float r = new Vector2(p.X - center.X, p.Z - center.Z).Length();
            if (r >= 4.3f) continue;
            Vector3 dx = Vector3.UnitX * span, dz = Vector3.UnitZ * span;
            Vector3 slope = new(HexMetrics.MountainRise(p - dx) - HexMetrics.MountainRise(p + dx),
                2f * span, HexMetrics.MountainRise(p - dz) - HexMetrics.MountainRise(p + dz));
            Vector3 n = new(v[i + 3], v[i + 4], v[i + 5]);
            n = slope.Normalized().Lerp(n, Mathf.SmoothStep(2.5f, 4.3f, r)).Normalized();
            v[i + 3] = n.X; v[i + 4] = n.Y; v[i + 5] = n.Z;
        }
    }

    public unsafe void SetSeamNormal(SeamPoint point, Vector3 normal)
    {
        point.Applied = normal;
        foreach (int id in point.Ids)
        {
            if (!_uploaded)
            {
                VertexData[id * FloatsPerVertex + 3] = normal.X;
                VertexData[id * FloatsPerVertex + 4] = normal.Y;
                VertexData[id * FloatsPerVertex + 5] = normal.Z;
            }
            else if (_vbo != 0 && _ebo != 0)
            {
                // shortcut: a mesh past 65536 vertices is drawn expanded and is
                // not patched here; none of the terrain chunks gets near that.
                if (CompactVertices)
                {
                    uint packed = CompactVertex.PackNormal(normal.X, normal.Y, normal.Z);
                    Rlgl.UpdateVertexBuffer(_vbo, &packed, sizeof(uint), id * sizeof(CompactVertex) + 12);
                }
                else
                {
                    Rlgl.UpdateVertexBuffer(_vbo, &normal, 3 * sizeof(float), (id * FloatsPerVertex + 3) * sizeof(float));
                }
            }
        }
    }

    /// <summary>Position key welding coincident vertices: ~1/1024 unit, absorbing ulp differences.</summary>
    private static (int, int, int) PointKey(Vector3 v)
    {
        return (Mathf.RoundToInt(v.X * 1024f), Mathf.RoundToInt(v.Y * 1024f), Mathf.RoundToInt(v.Z * 1024f));
    }

    /// <summary>Draws and triangles since the last reset, for --benchmark.</summary>
    public static int DrawCalls, TrianglesDrawn;

    /// <summary>Draw with whatever shader is bound, uploading the last Apply first if needed.</summary>
    public unsafe void Draw(bool far = false)
    {
        if (!_uploaded)
        {
            Upload();
        }
        if (VertexCount == 0)
        {
            return;
        }
        bool coarse = far && _farDrawCount > 0;
        int count = coarse ? _farDrawCount : _drawCount;
        DrawCalls++;
        TrianglesDrawn += count / 3;
        Rlgl.EnableVertexArray(_vao);
        if (_ebo != 0)
        {
            Rlgl.DrawVertexArrayElements(coarse ? _drawCount : 0, count, null);
        }
        else
        {
            Rlgl.DrawVertexArray(0, _drawCount);
        }
        Rlgl.DisableVertexArray();
    }

    // Pack the unsplit corners first so far draws don't fetch cache lines full of midpoints.
    private int[] OrderTerrainVertices()
    {
        var order = new int[VertexCount];
        Array.Fill(order, -1);
        int next = 0;
        void Remap(int[] ids)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                ref int slot = ref order[ids[i]];
                if (slot < 0)
                {
                    slot = next++;
                }
                ids[i] = slot;
            }
        }
        Remap(FarIndices);
        Remap(Indices);
        foreach (SeamPoint point in Seam)
        {
            Remap(point.Ids); // SetSeamNormal patches the GPU copy after upload.
        }
        return order;
    }

    private unsafe void Upload()
    {
        _uploaded = true;
        Release();
        if (VertexCount == 0)
        {
            return;
        }
        // rlgl draws elements as 16-bit indices. A mesh with more unique
        // vertices than that is expanded back into a plain triangle list.
        float[] vertices = VertexData;
        bool indexed = VertexCount <= ushort.MaxValue + 1;
        if (!indexed)
        {
            vertices = new float[Indices.Length * FloatsPerVertex];
            for (int i = 0; i < Indices.Length; i++)
            {
                Array.Copy(VertexData, Indices[i] * FloatsPerVertex, vertices, i * FloatsPerVertex, FloatsPerVertex);
            }
        }
        _drawCount = Indices.Length;
        _farDrawCount = indexed && FarIndices.Length < _drawCount ? FarIndices.Length : 0;
        _vao = Rlgl.LoadVertexArray();
        Rlgl.EnableVertexArray(_vao);
        if (CompactVertices)
        {
            var packed = new CompactVertex[vertices.Length / FloatsPerVertex];
            int[] remap = _farDrawCount > 0 ? OrderTerrainVertices() : null;
            for (int i = 0, f = 0; i < packed.Length; i++, f += FloatsPerVertex)
            {
                packed[remap == null ? i : remap[i]] = new CompactVertex
                {
                    Position = new Vector3(vertices[f], vertices[f + 1], vertices[f + 2]),
                    Normal = CompactVertex.PackNormal(vertices[f + 3], vertices[f + 4], vertices[f + 5]),
                    Cell0 = (uint)vertices[f + 6], Cell1 = (uint)vertices[f + 7], Cell2 = (uint)vertices[f + 8],
                    Weights = CompactVertex.PackWeights(vertices[f + 9], vertices[f + 10], vertices[f + 11], vertices[f + 12]),
                };
            }
            fixed (CompactVertex* p = packed)
            {
                _vbo = Rlgl.LoadVertexBuffer(p, packed.Length * sizeof(CompactVertex), false);
            }
        }
        else
        {
            fixed (float* p = vertices)
            {
                _vbo = Rlgl.LoadVertexBuffer(p, vertices.Length * sizeof(float), false);
            }
        }
        if (indexed)
        {
            // Both ranges live in one element buffer. Changing LOD costs only a draw offset.
            var shorts = new ushort[_drawCount + _farDrawCount];
            for (int i = 0; i < _drawCount; i++)
            {
                shorts[i] = (ushort)Indices[i];
            }
            for (int i = 0; i < _farDrawCount; i++)
            {
                shorts[_drawCount + i] = (ushort)FarIndices[i];
            }
            fixed (ushort* p = shorts)
            {
                _ebo = Rlgl.LoadVertexBufferElement(p, shorts.Length * sizeof(ushort), false);
            }
        }
        const int glFloat = 0x1406, glUnsignedInt = 0x1405, glUnsignedByte = 0x1401, glInt2101010Rev = 0x8D9F;
        if (CompactVertices)
        {
            // The shader still reads floats: GL converts. uv and uv2 stay disabled (read as 0).
            int stride = sizeof(CompactVertex);
            Rlgl.SetVertexAttribute(0, 3, glFloat, false, stride, 0);
            Rlgl.SetVertexAttribute(1, 4, glInt2101010Rev, true, stride, 12);
            Rlgl.SetVertexAttribute(2, 3, glUnsignedInt, false, stride, 16);
            Rlgl.SetVertexAttribute(3, 4, glUnsignedByte, true, stride, 28);
            for (uint a = 0; a < 4; a++)
            {
                Rlgl.EnableVertexAttribute(a);
            }
        }
        else
        {
            const int stride = FloatsPerVertex * sizeof(float);
            int[] sizes = { 3, 3, 3, 3, 2, 2 };
            int offset = 0;
            for (uint a = 0; a < sizes.Length; a++)
            {
                Rlgl.SetVertexAttribute(a, sizes[a], glFloat, false, stride, offset * sizeof(float));
                Rlgl.EnableVertexAttribute(a);
                offset += sizes[a];
            }
        }
        Rlgl.DisableVertexArray();
        // The GPU copy is all that is needed from here on.
        VertexData = Array.Empty<float>();
        Indices = Array.Empty<int>();
        FarIndices = Array.Empty<int>();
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
        if (_ebo != 0)
        {
            Rlgl.UnloadVertexBuffer(_ebo);
            _ebo = 0;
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
        if (ApplyGroundRelief)
        {
            p.Y = LakeShapes.Apply(p);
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

    // --- Curve subdivision ---------------------------------------------------

    /// <summary>Split an edge whose end normals turn by more than this (cosine; ~14 degrees).</summary>
    private const float CurveSplitCos = 0.992f;

    /// <summary>Edges shorter than this are left alone: the bend across them is already fine.</summary>
    private const float CurveMinEdge = 0.6f;

    /// <summary>
    /// How far towards the tangent-plane curve a new vertex moves (Phong
    /// tessellation's shape factor). At 1 strongly bent slopes overshoot into
    /// bulges; 0.75 is the usual compromise.
    /// </summary>
    private const float CurveBow = 0.75f;

    /// <summary>
    /// Split triangles across bent edges, Phong-tessellation style: the new
    /// vertex sits on the average of the two endpoints' tangent planes, so a
    /// crease turns into a curve the shading normals already describe.
    ///
    /// Watertight by construction. Only edges two triangles of this mesh share
    /// are split, and whether they split and where the new vertex goes depend
    /// only on the endpoints' position and pooled normal, symmetrically, so both
    /// triangles agree. Edges on the mesh's open boundary -- shared with a
    /// neighbouring chunk, whose normals there differ -- are never split, and
    /// neither is anything else the two sides could disagree on. Triangles
    /// split along one, two or three edges as their edges dictate, so no
    /// T-junction forms between a split triangle and an unsplit neighbour.
    ///
    /// Only Y moves; X and Z stay at the midpoint, so no triangle can flip
    /// over, and every original vertex stays exactly where it was, so the
    /// river, road and water meshes still meet the ground at them.
    /// </summary>
    private Vector3[] SubdivideCurves(Vector3[] normals, int[] point, Dictionary<long, int> edgeUses)
    {
        var vertices = ListPool<Vector3>.Get();
        var triangles = ListPool<int>.Get();
        var indices = ListPool<Vector3>.Get();
        var weights = ListPool<ColorF>.Get();
        var outNormals = new List<Vector3>(_vertices.Count);
        // Same key as SmoothAcrossNeighbours, which uses the point count.
        long count = 1;
        foreach (int id in point)
        {
            count = Math.Max(count, id + 1L);
        }
        bool Shared(int i, int j)
        {
            int p = point[i], q = point[j];
            long edge = p < q ? p * count + q : q * count + p;
            return edgeUses.TryGetValue(edge, out int uses) && uses == 2;
        }
        // Every copy of a point starts from one canonical position. Copies from
        // different call paths can differ in the last ulp; the split decisions
        // and midpoints below must come out bit-identical on both triangles of
        // an edge, or a threshold case splits on one side only and cracks.
        var canonical = new Vector3[count];
        var seen = new bool[count];
        for (int i = 0; i < _vertices.Count; i++)
        {
            if (!seen[point[i]])
            {
                seen[point[i]] = true;
                canonical[point[i]] = _vertices[i];
            }
        }
        for (int t = 0; t < _triangles.Count; t += 3)
        {
            int a = _triangles[t], b = _triangles[t + 1], c = _triangles[t + 2];
            // Carry the parent's CCW slots through rotations and recursive splits.
            Split(
                new Corner(canonical[point[a]], normals[a], _cellWeights[a], t),
                new Corner(canonical[point[b]], normals[b], _cellWeights[b], t + 2),
                new Corner(canonical[point[c]], normals[c], _cellWeights[c], t + 1),
                Shared(a, b), Shared(b, c), Shared(c, a),
                _cellIndices[a], CurveSubdivisions, vertices, outNormals, triangles, indices, weights);
        }
        ListPool<Vector3>.Add(_vertices);
        ListPool<int>.Add(_triangles);
        ListPool<Vector3>.Add(_cellIndices);
        ListPool<ColorF>.Add(_cellWeights);
        _vertices = vertices;
        _triangles = triangles;
        _cellIndices = indices;
        _cellWeights = weights;
        return outNormals.ToArray();
    }

    private readonly record struct Corner(Vector3 P, Vector3 N, ColorF W, int ParentSlot = -1);

    private static bool Bent(Corner p, Corner q)
    {
        float dx = p.P.X - q.P.X, dz = p.P.Z - q.P.Z;
        return Vector3.Dot(p.N, q.N) < CurveSplitCos && dx * dx + dz * dz > CurveMinEdge * CurveMinEdge;
    }

    /// <param name="sab">Edge a-b may split (shared inside this mesh); likewise sbc, sca.</param>
    private void Split(
        Corner a, Corner b, Corner c, bool sab, bool sbc, bool sca, Vector3 cell, int depth,
        List<Vector3> vertices, List<Vector3> normals, List<int> triangles, List<Vector3> indices, List<ColorF> weights)
    {
        bool ab = depth > 0 && sab && Bent(a, b);
        bool bc = depth > 0 && sbc && Bent(b, c);
        bool ca = depth > 0 && sca && Bent(c, a);
        int splits = (ab ? 1 : 0) + (bc ? 1 : 0) + (ca ? 1 : 0);
        if (splits == 0)
        {
            int i = vertices.Count;
            // Apply swaps the last two corners. Midpoints have no parent slot.
            if (a.ParentSlot >= 0) FarIndices[a.ParentSlot] = i;
            if (b.ParentSlot >= 0) FarIndices[b.ParentSlot] = i + 2;
            if (c.ParentSlot >= 0) FarIndices[c.ParentSlot] = i + 1;
            vertices.Add(a.P); vertices.Add(b.P); vertices.Add(c.P);
            normals.Add(a.N); normals.Add(b.N); normals.Add(c.N);
            weights.Add(a.W); weights.Add(b.W); weights.Add(c.W);
            indices.Add(cell); indices.Add(cell); indices.Add(cell);
            triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
            return;
        }
        // Rotate the corners (which keeps the winding) so the split edges are
        // a-b, then b-c: one split leaves b-c and c-a whole, two leave c-a.
        if (splits == 1 ? bc : (splits == 2 && !ab))
        {
            (a, b, c, sab, sbc, sca) = (b, c, a, sbc, sca, sab);
        }
        else if (splits == 1 ? ca : (splits == 2 && !bc))
        {
            (a, b, c, sab, sbc, sca) = (c, a, b, sca, sab, sbc);
        }
        Corner mab = Midpoint(a, b);
        depth--;
        // Halves of a parent edge keep its shareability; edges new inside this
        // triangle are shared by the two children either side of them.
        if (splits == 1)
        {
            Split(a, mab, c, sab, true, sca, cell, depth, vertices, normals, triangles, indices, weights);
            Split(mab, b, c, sab, sbc, true, cell, depth, vertices, normals, triangles, indices, weights);
            return;
        }
        Corner mbc = Midpoint(b, c);
        if (splits == 2)
        {
            Split(mab, b, mbc, sab, sbc, true, cell, depth, vertices, normals, triangles, indices, weights);
            Split(a, mab, mbc, sab, true, true, cell, depth, vertices, normals, triangles, indices, weights);
            Split(a, mbc, c, true, sbc, sca, cell, depth, vertices, normals, triangles, indices, weights);
            return;
        }
        Corner mca = Midpoint(c, a);
        Split(a, mab, mca, sab, true, sca, cell, depth, vertices, normals, triangles, indices, weights);
        Split(mab, b, mbc, sab, sbc, true, cell, depth, vertices, normals, triangles, indices, weights);
        Split(mca, mbc, c, true, sbc, sca, cell, depth, vertices, normals, triangles, indices, weights);
        Split(mab, mbc, mca, true, true, true, cell, depth, vertices, normals, triangles, indices, weights);
    }

    /// <summary>
    /// The edge's midpoint, raised or lowered towards where the two endpoint
    /// tangent planes meet it. Every operation is symmetric in p and q (float
    /// addition commutes), so both triangles on the edge get the same bits.
    /// </summary>
    private static Corner Midpoint(Corner p, Corner q)
    {
        var m = new Vector3((p.P.X + q.P.X) * 0.5f, (p.P.Y + q.P.Y) * 0.5f, (p.P.Z + q.P.Z) * 0.5f);
        float onP = p.P.Y - (p.N.X * (m.X - p.P.X) + p.N.Z * (m.Z - p.P.Z)) / MathF.Max(p.N.Y, 0.3f);
        float onQ = q.P.Y - (q.N.X * (m.X - q.P.X) + q.N.Z * (m.Z - q.P.Z)) / MathF.Max(q.N.Y, 0.3f);
        // Capped so a near-vertical normal can't throw the vertex off the slope.
        float limit = 0.25f * MathF.Sqrt((p.P.X - q.P.X) * (p.P.X - q.P.X) + (p.P.Z - q.P.Z) * (p.P.Z - q.P.Z));
        m.Y += Math.Clamp(((onP + onQ) * 0.5f - m.Y) * CurveBow, -limit, limit);
        // The bow can lift a point near a lake back over the water; reshape it like its ends.
        m.Y = LakeShapes.Apply(m);
        Vector3 n = p.N + q.N;
        var w = new ColorF(
            (p.W.R + q.W.R) * 0.5f, (p.W.G + q.W.G) * 0.5f, (p.W.B + q.W.B) * 0.5f, (p.W.A + q.W.A) * 0.5f);
        return new Corner(m, n.Length() > 0.0001f ? n.Normalized() : Vector3.Up, w);
    }

    /// <summary>Passes of neighbour averaging over the pooled normals.</summary>
    private const int NormalSmoothingPasses = 2;

    /// <summary>
    /// Average each point's normal with the points it shares an edge with.
    /// Pooling alone smooths only across coincident vertices, so lighting still
    /// turns at every vertex and each triangle reads as a facet; a couple of
    /// passes over the one-ring spread that turn over the neighbourhood.
    ///
    /// Points on the mesh's open boundary keep their pooled normal: their
    /// neighbours on the far side live in another chunk's mesh, and averaging
    /// only this side's would make the two chunks disagree along the seam.
    /// </summary>
    private static Vector3[] SmoothAcrossNeighbours(
        List<Vector3> pooled, int[] point, List<int> triangles, float[] faceArea,
        out Dictionary<long, int> edgeUses, out bool[] boundary)
    {
        int count = pooled.Count;
        // An edge used by one triangle only is on the open boundary.
        edgeUses = new Dictionary<long, int>(triangles.Count * 3 / 2);
        for (int t = 0; t < triangles.Count; t += 3)
        {
            // Zero-area slivers don't count: one lying along a chunk-border
            // edge would make it look shared inside this mesh, and curve
            // subdivision would then split an edge the neighbour chunk keeps.
            if (faceArea[t / 3] < 1e-10f)
            {
                continue;
            }
            for (int k = 0; k < 3; k++)
            {
                int p = point[triangles[t + k]], q = point[triangles[t + (k + 1) % 3]];
                // Not (p << 32) | q: long's hash XORs its halves, so that key
                // collides wholesale and the dictionary degrades to a scan.
                long edge = p < q ? (long)p * count + q : (long)q * count + p;
                System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(edgeUses, edge, out _)++;
            }
        }
        boundary = new bool[count];
        foreach ((long edge, int uses) in edgeUses)
        {
            if (uses == 1)
            {
                boundary[(int)(edge / count)] = boundary[(int)(edge % count)] = true;
            }
        }

        var current = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            Vector3 n = pooled[i];
            current[i] = n.Length() > 0.0001f ? n.Normalized() : Vector3.Up;
        }
        var next = new Vector3[count];
        for (int pass = 0; pass < NormalSmoothingPasses; pass++)
        {
            // Each triangle hands every corner its other two: a neighbour on
            // two triangles counts twice, which is weighting enough.
            Array.Copy(current, next, count);
            for (int t = 0; t < triangles.Count; t += 3)
            {
                int a = point[triangles[t]], b = point[triangles[t + 1]], c = point[triangles[t + 2]];
                next[a] += current[b] + current[c];
                next[b] += current[c] + current[a];
                next[c] += current[a] + current[b];
            }
            for (int i = 0; i < count; i++)
            {
                next[i] = boundary[i] || next[i].Length() <= 0.0001f ? current[i] : next[i].Normalized();
            }
            (current, next) = (next, current);
        }
        return current;
    }

    /// <param name="point">With smooth: each vertex's welded point id, else null.</param>
    /// <param name="edgeUses">With smooth: triangles per point-pair edge, keyed as in SmoothAcrossNeighbours.</param>
    private static Vector3[] ComputeNormals(
        List<Vector3> vertices, List<int> triangles, bool smooth, out int[] point, out Dictionary<long, int> edgeUses,
        out Dictionary<(int, int, int), Vector3> seamSums)
    {
        point = null;
        edgeUses = null;
        seamSums = null;
        var normals = new Vector3[vertices.Count];
        var faceArea = new float[triangles.Count / 3];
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
            faceArea[t / 3] = faceNormal.LengthSquared();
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
            var ids = new Dictionary<(int, int, int), int>(vertices.Count / 4);
            point = new int[vertices.Count];
            var pooled = new List<Vector3>(vertices.Count / 4);
            for (int i = 0; i < vertices.Count; i++)
            {
                var key = PointKey(vertices[i]);
                if (!ids.TryGetValue(key, out int id))
                {
                    id = pooled.Count;
                    ids.Add(key, id);
                    pooled.Add(Vector3.Zero);
                }
                point[i] = id;
                pooled[id] += normals[i];
            }
            Vector3[] smoothed = SmoothAcrossNeighbours(pooled, point, triangles, faceArea, out edgeUses, out bool[] boundary);
            seamSums = new Dictionary<(int, int, int), Vector3>();
            foreach ((var key, int id) in ids)
            {
                if (boundary[id])
                {
                    seamSums[key] = pooled[id];
                }
            }
            for (int i = 0; i < normals.Length; i++)
            {
                normals[i] = smoothed[point[i]];
            }
        }

        for (int i = 0; i < normals.Length; i++)
        {
            normals[i] = normals[i].Length() > 0.0001f ? normals[i].Normalized() : Vector3.Up;
        }
        return normals;
    }
}
