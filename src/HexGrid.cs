namespace NovusOrdo;

/// <summary>
/// Builds a rectangular map sized in chunks, creates and positions all cells,
/// and hands each cell to the chunk that owns its mesh.
/// </summary>
public sealed class HexGrid
{
    public int CellCountX = 105;
    public int CellCountZ = 75;

    /// <summary>
    /// Whether the east and west map edges are joined into a cylinder. Off by
    /// default: a bounded map keeps still under the camera, which is clamped
    /// identically on both axes.
    /// </summary>
    public bool Wrapping = false;

    public int Seed = 1234;

    private readonly System.Collections.Generic.List<HexUnit> _units = new();

    private int _chunkCountX;
    private int _chunkCountZ;

    private HexCell[] _cells;
    private HexGridChunk[] _chunks;

    // Chunks are grouped into columns so a whole column can be teleported to the
    // other side of the map, keeping the view centred on the camera.
    private float[] _columnOffsets;
    private int _currentCenterColumnIndex = -1;

    private int _cellCountX;
    private int _cellCountZ;

    private HexCellShaderData _cellShaderData;
    private HexMapBorder _border;

    private int _searchFrontierPhase;
    private HexCellPriorityQueue _searchFrontier;
    
    private HexCell _currentPathFrom;
    private HexCell _currentPathTo;
    private bool _currentPathExists;

    // Exposed for the camera's bounds clamping.
    public int CellCountXValue => _cellCountX;
    public int CellCountZValue => _cellCountZ;

    public HexCellShaderData CellShaderData => _cellShaderData;
    public HexMapBorder Border => _border;
    public IReadOnlyList<HexGridChunk> Chunks => _chunks;
    public IReadOnlyList<HexUnit> Units => _units;

    public HexGrid()
    {
        HexMetrics.InitializeNoise();
        HexMetrics.InitializeHashGrid(Seed);

        _cellShaderData = new HexCellShaderData { Grid = this };

        // Not offset with a chunk column: the frame must not teleport around.
        _border = new HexMapBorder();

        CreateMap(CellCountX, CellCountZ, Wrapping);

        // Hide labels by default; the editor UI can toggle them on.
        ShowUI(false);
    }

    /// <summary>Recreate the whole map at the given cell dimensions.</summary>
    public bool CreateMap(int x, int z)
    {
        return CreateMap(x, z, Wrapping);
    }

    /// <summary>Recreate the whole map, optionally joining its east and west edges.</summary>
    public bool CreateMap(int x, int z, bool wrapping)
    {
        if (x <= 0 || x % HexMetrics.ChunkSizeX != 0 ||
            z <= 0 || z % HexMetrics.ChunkSizeZ != 0)
        {
            Console.Error.WriteLine("Unsupported map size.");
            return false;
        }

        ClearPath();
        ClearUnits();

        if (_chunks != null)
        {
            foreach (HexGridChunk chunk in _chunks)
            {
                chunk.Release();
            }
        }

        _cellCountX = x;
        _cellCountZ = z;
        Wrapping = wrapping;
        _currentCenterColumnIndex = -1;
        HexMetrics.WrapSize = wrapping ? _cellCountX : 0;
        _chunkCountX = _cellCountX / HexMetrics.ChunkSizeX;
        _chunkCountZ = _cellCountZ / HexMetrics.ChunkSizeZ;

        CreateChunks();
        _cellShaderData.Initialize(_cellCountX, _cellCountZ);
        CreateCells();
        _border?.Build(_cellCountX, _cellCountZ, Wrapping);

        // The mountain height field is derived from cell state, so it has to be
        // rebuilt whenever that state changes. Chunks ask for it just before
        // they triangulate; this registers who can supply it.
        HexMetrics.MountainFieldBuilder = BuildMountainField;
        HexMetrics.InvalidateMountainField();
        return true;
    }

    /// <summary>
    /// Publish per-cell peak heights for HexMetrics.MountainRise.
    ///
    /// Height follows how enclosed a cell is by other mountains, so a range
    /// rises towards its spine and tapers at its ends instead of standing at
    /// one uniform altitude. Enclosure is measured directly rather than read
    /// off the snow terrain type: the generator only paints snow where all six
    /// neighbours are mountain, which a two-cell-wide range essentially never
    /// satisfies, so keying height off it flattened every range at once.
    ///
    /// Each cell's own hash then spreads the heights so no two neighbouring
    /// summits match.
    /// </summary>
    private void BuildMountainField()
    {
        if (_cells == null)
        {
            return;
        }

        var peak = new float[_cells.Length];
        var river = new bool[_cells.Length];
        var center = new Vector2[_cells.Length];

        for (int i = 0; i < _cells.Length; i++)
        {
            HexCell cell = _cells[i];
            Vector3 position = cell.Position;
            center[i] = new Vector2(position.X, position.Z);
            // Only a through-channel needs a pass. A spring starts on the flank.
            river[i] = cell.HasIncomingRiver && cell.HasOutgoingRiver;

            if (cell.IsUnderwater || !HexMetrics.IsMountainTerrain(cell.TerrainTypeIndex))
            {
                continue;
            }

            int enclosing = 0;
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                if (neighbor != null && !neighbor.IsUnderwater &&
                    HexMetrics.IsMountainTerrain(neighbor.TerrainTypeIndex))
                {
                    enclosing++;
                }
            }

            HexHash hash = HexMetrics.SampleHashGrid(position);
            peak[i] = 7f + enclosing * 1.25f + hash.A * hash.A * 8f;
            Vector2 offset = new(hash.B - 0.5f, hash.C - 0.5f);
            offset *= 2f * HexMetrics.MountainApexJitter;
            if (cell.HasRiverBeginOrEnd)
            {
                // Put the summit on dry ground just behind the tapered tip.
                Vector3 summit = HexMetrics.Perturb(HexMetrics.RiverCenter(cell));
                offset = new Vector2(summit.X, summit.Z) - center[i];
            }
            center[i] += offset * (HexMetrics.MountainApexJitter / MathF.Max(offset.Length(), HexMetrics.MountainApexJitter));
        }

        HexMetrics.SetMountainField(peak, river, center, _cellCountX, _cellCountZ);
    }

    private void CreateChunks()
    {
        _columnOffsets = new float[_chunkCountX];

        _chunks = new HexGridChunk[_chunkCountX * _chunkCountZ];
        for (int z = 0, i = 0; z < _chunkCountZ; z++)
        {
            for (int x = 0; x < _chunkCountX; x++)
            {
                _chunks[i++] = new HexGridChunk();
            }
        }
    }

    private void CreateCells()
    {
        _cells = new HexCell[_cellCountZ * _cellCountX];
        for (int z = 0, i = 0; z < _cellCountZ; z++)
        {
            for (int x = 0; x < _cellCountX; x++)
            {
                CreateCell(x, z, i++);
            }
        }
    }

    private void CreateCell(int x, int z, int i)
    {
        var position = new Vector3(
            (x + z * 0.5f - z / 2) * HexMetrics.InnerDiameter,
            0f,
            z * (HexMetrics.OuterRadius * 1.5f));

        var cell = new HexCell
        {
            Position = position,
            Coordinates = HexCoordinates.FromOffsetCoordinates(x, z),
            Index = i,
            ColumnIndex = x / HexMetrics.ChunkSizeX,
            ShaderData = _cellShaderData,
            // Border cells stay unexplorable so the map fades out at its edge
            // instead of ending in mid-air. A wrapping map has no east/west edge.
            Explorable = Wrapping
                ? z > 0 && z < _cellCountZ - 1
                : x > 0 && z > 0 && x < _cellCountX - 1 && z < _cellCountZ - 1,
        };
        _cells[i] = cell;

        // Link to already-created neighbors (west and previous row), plus the
        // extra links that close the map into a cylinder when wrapping.
        if (x > 0)
        {
            cell.SetNeighbor(HexDirection.W, _cells[i - 1]);
            if (Wrapping && x == _cellCountX - 1)
            {
                cell.SetNeighbor(HexDirection.E, _cells[i - x]);
            }
        }
        if (z > 0)
        {
            if ((z & 1) == 0)
            {
                cell.SetNeighbor(HexDirection.SE, _cells[i - _cellCountX]);
                if (x > 0)
                {
                    cell.SetNeighbor(HexDirection.SW, _cells[i - _cellCountX - 1]);
                }
                else if (Wrapping)
                {
                    cell.SetNeighbor(HexDirection.SW, _cells[i - 1]);
                }
            }
            else
            {
                cell.SetNeighbor(HexDirection.SW, _cells[i - _cellCountX]);
                if (x < _cellCountX - 1)
                {
                    cell.SetNeighbor(HexDirection.SE, _cells[i - _cellCountX + 1]);
                }
                else if (Wrapping)
                {
                    cell.SetNeighbor(HexDirection.SE, _cells[i - _cellCountX * 2 + 1]);
                }
            }
        }

        AddCellToChunk(x, z, cell);

        cell.Elevation = 0;
    }

    private void AddCellToChunk(int x, int z, HexCell cell)
    {
        int chunkX = x / HexMetrics.ChunkSizeX;
        int chunkZ = z / HexMetrics.ChunkSizeZ;
        HexGridChunk chunk = _chunks[chunkX + chunkZ * _chunkCountX];

        int localX = x - chunkX * HexMetrics.ChunkSizeX;
        int localZ = z - chunkZ * HexMetrics.ChunkSizeZ;
        chunk.AddCell(localX + localZ * HexMetrics.ChunkSizeX, cell);
    }

    /// <summary>Return the cell under the given world-space position, or null.</summary>
    public HexCell GetCell(Vector3 position)
    {
        HexCoordinates coordinates = HexCoordinates.FromPosition(position);
        return GetCell(coordinates);
    }

    /// <summary>
    /// Cast a ray against the terrain of every chunk, in world space (column
    /// offsets included). Returns the nearest hit point, if any.
    /// </summary>
    public bool Raycast(Vector3 origin, Vector3 direction, out Vector3 hit)
    {
        hit = default;
        if (_chunks == null)
        {
            return false;
        }
        float best = float.MaxValue;
        Vector3 invDir = new(1f / direction.X, 1f / direction.Y, 1f / direction.Z);
        // Test the chunks the ray enters nearest first: once a hit is closer than where the
        // next box begins, no further chunk can beat it. In index order a far chunk could be
        // tested first, and every chunk between it and the camera after it.
        _rayChunks.Clear();
        foreach (HexGridChunk chunk in _chunks)
        {
            HexMesh terrain = chunk.Terrain;
            Vector3 o = origin - new Vector3(chunk.OffsetX, 0f, 0f); // the chunk's own space: move the ray, not the mesh
            if (terrain.VertexCount > 0 && RayEntersBox(o, invDir, terrain.BoundsMin, terrain.BoundsMax, out float enter, out float exit))
            {
                _rayChunks.Add((enter, exit, chunk));
            }
        }
        _rayChunks.Sort((x, y) => x.Enter.CompareTo(y.Enter));
        foreach ((float enter, float exit, HexGridChunk chunk) in _rayChunks)
        {
            if (enter > best)
            {
                break;
            }
            RaycastChunk(chunk.Terrain, origin - new Vector3(chunk.OffsetX, 0f, 0f), direction, enter, exit, ref best);
        }
        if (best == float.MaxValue)
        {
            return false;
        }
        hit = origin + direction * best;
        return true;
    }

    /// <summary>
    /// Height of the terrain surface at a chunk-local XZ (column offsets
    /// ignored), or null where there is none. On a wrapping map the strip
    /// across the seam is triangulated by the eastern column, so a miss is
    /// retried a map-width over.
    /// </summary>
    public float? GroundHeight(Vector3 p)
    {
        float? y = GroundHeightLocal(p.X, p.Z);
        if (y == null && Wrapping)
        {
            float width = HexMetrics.WrapSize * HexMetrics.InnerDiameter;
            y = GroundHeightLocal(p.X + width, p.Z) ?? GroundHeightLocal(p.X - width, p.Z);
        }
        // Over a lake, the water surface: territory borders run across it.
        if (y is float ground && LakeShapes.Sample(p.X, p.Z, out float surface, out _) < 0f)
        {
            return MathF.Max(ground, surface);
        }
        return y;
    }

    private float? GroundHeightLocal(float x, float z)
    {
        float? best = null;
        foreach (HexGridChunk chunk in _chunks)
        {
            HexMesh terrain = chunk.Terrain;
            if (terrain.VertexCount == 0 || x < terrain.BoundsMin.X || x > terrain.BoundsMax.X ||
                z < terrain.BoundsMin.Z || z > terrain.BoundsMax.Z)
            {
                continue;
            }
            foreach (int t in terrain.CollisionTrianglesNear(x, z))
            {
                terrain.CollisionTriangle(t, out Vector3 a, out Vector3 b, out Vector3 c);
                // Barycentric weights in XZ; either winding.
                float det = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (MathF.Abs(det) < 1e-9f)
                {
                    continue;
                }
                float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / det;
                float v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / det;
                if (u < 0f || v < 0f || u + v > 1f)
                {
                    continue;
                }
                float y = u * a.Y + v * b.Y + (1f - u - v) * c.Y;
                best = best == null ? y : MathF.Max(best.Value, y);
            }
        }
        return best;
    }

    private readonly List<(float Enter, float Exit, HexGridChunk Chunk)> _rayChunks = new();

    /// <summary>
    /// Walk the chunk's 2-unit collision grid squares under the ray, nearest first (a 2D DDA
    /// over XZ between <paramref name="enter"/> and <paramref name="exit"/>), testing only
    /// their triangles; stop once a hit lies within the square being left. A mountain chunk
    /// has ~17k triangles, and an oblique ray used to test every one of several chunks.
    /// </summary>
    private static void RaycastChunk(HexMesh mesh, Vector3 o, Vector3 d, float enter, float exit, ref float best)
    {
        const float size = HexMesh.BucketSize;
        Vector3 start = o + d * enter;
        int bx = Math.Clamp((int)MathF.Floor((start.X - mesh.BoundsMin.X) / size), 0, mesh.BucketsX - 1);
        int bz = Math.Clamp((int)MathF.Floor((start.Z - mesh.BoundsMin.Z) / size), 0, mesh.BucketsZ - 1);
        int stepX = d.X > 0 ? 1 : -1, stepZ = d.Z > 0 ? 1 : -1;
        // Ray distance to the next square boundary in X and Z, and per square crossed.
        float nextX = d.X == 0 ? float.MaxValue : (mesh.BoundsMin.X + (bx + (stepX > 0 ? 1 : 0)) * size - o.X) / d.X;
        float nextZ = d.Z == 0 ? float.MaxValue : (mesh.BoundsMin.Z + (bz + (stepZ > 0 ? 1 : 0)) * size - o.Z) / d.Z;
        float deltaX = d.X == 0 ? float.MaxValue : size / MathF.Abs(d.X);
        float deltaZ = d.Z == 0 ? float.MaxValue : size / MathF.Abs(d.Z);
        while (true)
        {
            foreach (int t in mesh.BucketTriangles(bx, bz))
            {
                mesh.CollisionTriangle(t, out Vector3 a, out Vector3 b, out Vector3 c);
                if (RayHitsTriangle(o, d, a, b, c, out float hit) && hit < best)
                {
                    best = hit;
                }
            }
            float leave = MathF.Min(MathF.Min(nextX, nextZ), exit);
            if (best <= leave || leave >= exit)
            {
                return;
            }
            if (nextX < nextZ)
            {
                bx += stepX;
                nextX += deltaX;
            }
            else
            {
                bz += stepZ;
                nextZ += deltaZ;
            }
            if (bx < 0 || bz < 0 || bx >= mesh.BucketsX || bz >= mesh.BucketsZ)
            {
                return;
            }
        }
    }

    /// <summary>Whether the ray meets the box, and how far along it enters (0 if it starts inside) and leaves it.</summary>
    private static bool RayEntersBox(Vector3 o, Vector3 invDir, Vector3 min, Vector3 max, out float enter, out float exit)
    {
        float t1 = (min.X - o.X) * invDir.X, t2 = (max.X - o.X) * invDir.X;
        float tMin = Mathf.Min(t1, t2), tMax = Mathf.Max(t1, t2);
        t1 = (min.Y - o.Y) * invDir.Y; t2 = (max.Y - o.Y) * invDir.Y;
        tMin = Mathf.Max(tMin, Mathf.Min(t1, t2)); tMax = Mathf.Min(tMax, Mathf.Max(t1, t2));
        t1 = (min.Z - o.Z) * invDir.Z; t2 = (max.Z - o.Z) * invDir.Z;
        tMin = Mathf.Max(tMin, Mathf.Min(t1, t2)); tMax = Mathf.Min(tMax, Mathf.Max(t1, t2));
        enter = Mathf.Max(tMin, 0f);
        exit = tMax;
        return tMax >= enter;
    }

    /// <summary>Two-sided Moller-Trumbore intersection.</summary>
    private static bool RayHitsTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float distance)
    {
        distance = 0f;
        Vector3 e1 = b - a, e2 = c - a;
        Vector3 p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-8f)
        {
            return false;
        }
        float inv = 1f / det;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0f || u > 1f)
        {
            return false;
        }
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0f || u + v > 1f)
        {
            return false;
        }
        distance = Vector3.Dot(e2, q) * inv;
        return distance > 0f;
    }

    /// <summary>World X shift currently applied to a chunk column (map wrapping).</summary>
    public float GetColumnOffset(int columnIndex)
    {
        if (_columnOffsets == null || columnIndex < 0 || columnIndex >= _columnOffsets.Length)
        {
            return 0f;
        }
        return _columnOffsets[columnIndex];
    }

    // Raise the bed and surface together, leaving a shallow pool just below
    // its lowest bank. Adjacent water fans must share one height across chunks.
    private void FitSwampsToBanks()
    {
        const float clearance = 0.25f;
        var seen = new HashSet<HexCell>();
        var pool = ListPool<HexCell>.Get();
        foreach (HexCell seed in _cells)
        {
            if (!seed.IsSwamp || !seen.Add(seed))
            {
                continue;
            }
            pool.Clear();
            pool.Add(seed);
            float rim = seed.WaterLevel * HexMetrics.ElevationStep;
            float surface = seed.BaseWaterSurfaceY;
            for (int i = 0; i < pool.Count; i++)
            {
                HexCell cell = pool[i];
                if (cell.HasRiver)
                {
                    rim = surface;
                }
                for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell n = cell.GetNeighbor(d);
                    if (n == null || n.IsUnderwater)
                    {
                        // Keep the standard waterline where painted mud joins open water.
                        if (n == null || !n.IsSwamp || n.WaterLevel != seed.WaterLevel)
                        {
                            rim = surface;
                        }
                        else if (seen.Add(n))
                        {
                            pool.Add(n);
                        }
                        continue;
                    }
                    // Sample the land edge where the shore mesh ends, including its relief.
                    Vector3 a = n.Position + HexMetrics.GetFirstSolidCorner(d.Opposite());
                    Vector3 b = n.Position + HexMetrics.GetSecondSolidCorner(d.Opposite());
                    for (int j = 0; j <= 4; j++)
                    {
                        Vector3 p = HexMetrics.Perturb(a.Lerp(b, j * 0.25f));
                        rim = MathF.Min(rim, p.Y + HexMetrics.GroundRelief(p));
                    }
                }
            }
            float lift = MathF.Max(0f, rim - clearance - surface);
            foreach (HexCell cell in pool)
            {
                cell.SetSwampLift(lift);
            }
        }
        ListPool<HexCell>.Add(pool);
    }

    /// <summary>
    /// Water surface height of the sea: the most common water level among
    /// underwater cells. Water standing higher is a lake (water.glsl's
    /// StandingWater); a lake at sea level shades as sea.
    /// </summary>
    public float SeaSurfaceY { get; private set; }

    private void FindSeaLevel()
    {
        var counts = new Dictionary<int, int>();
        foreach (HexCell cell in _cells)
        {
            if (cell.IsUnderwater)
            {
                counts[cell.WaterLevel] = counts.GetValueOrDefault(cell.WaterLevel) + 1;
            }
        }
        int level = counts.Count == 0 ? 0 : System.Linq.Enumerable.MaxBy(counts, kv => kv.Value).Key;
        SeaSurfaceY = (level + HexMetrics.WaterElevationOffset) * HexMetrics.ElevationStep;
    }

    /// <summary>
    /// World-space distance from land, in world units, over the whole map (R16F
    /// texels about 2.5 units apart, blurred): water.glsl's Offshore() reads it
    /// to deepen the open sea, whose cells are all one step deep like the
    /// coast's. Outside a non-wrapping map counts as open sea; on a wrapping map
    /// the field repeats in X at exactly the map width. Rebuilt with the meshes,
    /// GL-free; <see cref="OffshoreVersion"/> tells the renderer to re-upload.
    /// </summary>
    public Half[] OffshoreData { get; private set; } = Array.Empty<Half>();
    public int OffshoreWidth { get; private set; }
    public int OffshoreHeight { get; private set; }
    /// <summary>World X and Z of the field's first texel corner, and the field's world width and height.</summary>
    public Vector4 OffshoreRect { get; private set; }
    public int OffshoreVersion { get; private set; }

    private bool[] _offshoreLand = Array.Empty<bool>();
    private bool _offshoreWrapping;

    private void BuildOffshoreField()
    {
        // ~160 ms: skip it unless land and water moved (most edits paint terrain or features).
        var land = new bool[_cells.Length];
        for (int i = 0; i < land.Length; i++)
        {
            land[i] = !_cells[i].IsUnderwater;
        }
        if (land.AsSpan().SequenceEqual(_offshoreLand) && Wrapping == _offshoreWrapping)
        {
            return;
        }
        _offshoreLand = land;
        _offshoreWrapping = Wrapping;
        const float texel = 2.5f;
        float originX = Wrapping ? 0f : -HexMetrics.InnerDiameter;
        float width = Wrapping ? _cellCountX * HexMetrics.InnerDiameter : (_cellCountX + 2f) * HexMetrics.InnerDiameter;
        float originZ = -2f * HexMetrics.OuterRadius;
        float height = (_cellCountZ * 1.5f + 4f) * HexMetrics.OuterRadius;
        int w = Math.Max(1, (int)MathF.Round(width / texel)), h = Math.Max(1, (int)MathF.Round(height / texel));
        float sx = width / w, sz = height / h;
        float wrapWidth = _cellCountX * HexMetrics.InnerDiameter;

        // Chamfer distance in texels (1 straight, 1.414 diagonal) from every land texel.
        var d = new float[w * h];
        System.Threading.Tasks.Parallel.For(0, h, z =>
        {
            for (int x = 0; x < w; x++)
            {
                var p = new Vector3(originX + (x + 0.5f) * sx, 0f, originZ + (z + 0.5f) * sz);
                if (Wrapping)
                {
                    p.X = Mathf.PosMod(p.X, wrapWidth);
                }
                HexCell cell = GetCell(p);
                d[z * w + x] = cell != null && !cell.IsUnderwater ? 0f : 1e6f;
            }
        });
        int X(int x) => Wrapping ? Mathf.PosMod(x, w) : x;
        float At(int x, int z) => z < 0 || z >= h || (!Wrapping && (x < 0 || x >= w)) ? 1e6f : d[z * w + X(x)];
        const float diag = 1.41421356f;
        // A wrapping field needs a second round for distances that cross the seam.
        for (int round = 0; round < (Wrapping ? 2 : 1); round++)
        {
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = d[z * w + x];
                    v = MathF.Min(v, At(x - 1, z) + 1f);
                    v = MathF.Min(v, At(x - 1, z - 1) + diag);
                    v = MathF.Min(v, At(x, z - 1) + 1f);
                    v = MathF.Min(v, At(x + 1, z - 1) + diag);
                    d[z * w + x] = v;
                }
            }
            for (int z = h - 1; z >= 0; z--)
            {
                for (int x = w - 1; x >= 0; x--)
                {
                    float v = d[z * w + x];
                    v = MathF.Min(v, At(x + 1, z) + 1f);
                    v = MathF.Min(v, At(x + 1, z + 1) + diag);
                    v = MathF.Min(v, At(x, z + 1) + 1f);
                    v = MathF.Min(v, At(x - 1, z + 1) + diag);
                    d[z * w + x] = v;
                }
            }
        }

        // Box blur, radius 3 texels, twice each way: the chamfer's octagons and the
        // hex outlines of the coast melt into a smooth shelf.
        var tmp = new float[w * h];
        for (int pass = 0; pass < 2; pass++)
        {
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    float sum = 0f;
                    for (int k = -3; k <= 3; k++)
                    {
                        int xx = Wrapping ? Mathf.PosMod(x + k, w) : Math.Clamp(x + k, 0, w - 1);
                        sum += MathF.Min(d[z * w + xx], 400f);
                    }
                    tmp[z * w + x] = sum / 7f;
                }
            }
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    float sum = 0f;
                    for (int k = -3; k <= 3; k++)
                    {
                        sum += tmp[Math.Clamp(z + k, 0, h - 1) * w + x];
                    }
                    d[z * w + x] = sum / 7f;
                }
            }
        }

        var data = new Half[w * h];
        float texelWorld = (sx + sz) * 0.5f;
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (Half)(d[i] * texelWorld);
        }
        OffshoreData = data;
        OffshoreWidth = w;
        OffshoreHeight = h;
        OffshoreRect = new Vector4(originX, originZ, width, height);
        OffshoreVersion++;
    }

    /// <summary>Counts retriangulations, so the renderer knows when to re-bake what it derives from the meshes.</summary>
    public int MeshVersion { get; private set; }

    public void Update(float delta)
    {
        _cellShaderData.Update(delta);
        bool retriangulated = false;
        foreach (HexGridChunk chunk in _chunks)
        {
            retriangulated |= chunk.Dirty;
        }
        if (retriangulated)
        {
            // Chunks triangulate independently: each only reads cells and the shared
            // noise, hash grid and mountain field, and writes its own meshes (Apply is
            // CPU-only; the upload happens at draw). Build the lazily made shared state
            // first, so no thread builds it while another reads it.
            HexMetrics.InitializeNoise();
            FitSwampsToBanks();
            HexMetrics.EnsureMountainField();
            LakeShapes.Build(this);
            System.Threading.Tasks.Parallel.ForEach(_chunks, chunk => chunk.Update());
            MeshVersion++;
            StitchTerrainSeams();
            FindSeaLevel();
            BuildOffshoreField();
        }
        foreach (HexGridChunk chunk in _chunks)
        {
            if (chunk.DecalsDirty)
            {
                chunk.BuildDecals(this);
            }
        }
        for (int i = 0; i < _units.Count; i++)
        {
            _units[i].Update(delta);
        }
    }

    /// <summary>
    /// Give the terrain one normal per point along chunk borders. Each chunk
    /// only sees its own faces there, so it pools the normal from half the
    /// neighbourhood and the neighbour from the other half; the two disagree
    /// and the border shows as a shading line. Summing every chunk's share
    /// gives both the full normal. Rebuilt from all chunks whenever any of
    /// them re-triangulates -- a dictionary pass, cheap next to triangulation
    /// -- and only points whose normal actually changed are written.
    /// </summary>
    private void StitchTerrainSeams()
    {
        // One entry per distinct point key. Keys are positions x 1024 rounded, and two
        // chunks' copies of one point can differ in the last float digit and so round to
        // neighbouring keys; on a wrapping map the two sides of the seam also sit a map
        // width apart. Fold X by the map width, then join a key only one chunk has with
        // the adjacent keys other chunks have, so both sides sum the same normal.
        int wrapKey = Wrapping ? Mathf.RoundToInt(_cellCountX * HexMetrics.InnerDiameter * 1024f) : 0;
        var index = new Dictionary<(int, int, int), int>();
        var sums = new List<Vector3>();
        var owners = new List<HexGridChunk>(); // null once two chunks share the key
        foreach (HexGridChunk chunk in _chunks)
        {
            foreach (HexMesh.SeamPoint p in chunk.Terrain.Seam)
            {
                var key = Fold(p.Key, wrapKey);
                if (index.TryGetValue(key, out int i))
                {
                    sums[i] += p.Sum;
                    if (owners[i] != chunk)
                    {
                        owners[i] = null;
                    }
                }
                else
                {
                    index[key] = sums.Count;
                    sums.Add(p.Sum);
                    owners.Add(chunk);
                }
            }
        }

        // Union-find over the entries, so a joined group sums to one normal for all its keys.
        var parent = new int[sums.Count];
        for (int i = 0; i < parent.Length; i++)
        {
            parent[i] = i;
        }
        int Root(int i)
        {
            while (parent[i] != i)
            {
                i = parent[i] = parent[parent[i]];
            }
            return i;
        }
        foreach (KeyValuePair<(int, int, int), int> entry in index)
        {
            HexGridChunk owner = owners[entry.Value];
            if (owner == null)
            {
                continue;
            }
            (int x, int y, int z) = entry.Key;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (index.TryGetValue(Fold((x + dx, y + dy, z + dz), wrapKey), out int other) && owners[other] != owner)
                        {
                            parent[Root(other)] = Root(entry.Value);
                        }
                    }
                }
            }
        }
        var totals = new Vector3[sums.Count];
        for (int i = 0; i < sums.Count; i++)
        {
            totals[Root(i)] += sums[i];
        }

        foreach (HexGridChunk chunk in _chunks)
        {
            foreach (HexMesh.SeamPoint p in chunk.Terrain.Seam)
            {
                Vector3 total = totals[Root(index[Fold(p.Key, wrapKey)])];
                Vector3 n = total.Length() > 0.0001f ? total.Normalized() : Vector3.Up;
                if (Vector3.DistanceSquared(n, p.Applied) > 1e-10f)
                {
                    chunk.Terrain.SetSeamNormal(p, n);
                }
            }
        }
    }

    private static (int, int, int) Fold((int x, int y, int z) key, int wrapKey) =>
        wrapKey > 0 ? (Mathf.PosMod(key.x, wrapKey), key.y, key.z) : key;

    /// <summary>
    /// Slide chunk columns around so the map stays centred on the given X
    /// position. Columns more than half a map away teleport to the other side,
    /// which is what makes a wrapping map look endless.
    /// </summary>
    public void CenterMap(float xPosition)
    {
        if (!Wrapping || _columnOffsets == null)
        {
            return;
        }

        int centerColumnIndex = (int)(xPosition / (HexMetrics.InnerDiameter * HexMetrics.ChunkSizeX));
        if (centerColumnIndex == _currentCenterColumnIndex)
        {
            return;
        }
        _currentCenterColumnIndex = centerColumnIndex;

        int minColumnIndex = centerColumnIndex - _chunkCountX / 2;
        int maxColumnIndex = centerColumnIndex + _chunkCountX / 2;

        float mapWidth = _chunkCountX * (HexMetrics.InnerDiameter * HexMetrics.ChunkSizeX);
        for (int i = 0; i < _columnOffsets.Length; i++)
        {
            float offset = 0f;
            if (i < minColumnIndex)
            {
                offset = mapWidth;
            }
            else if (i > maxColumnIndex)
            {
                offset = -mapWidth;
            }
            _columnOffsets[i] = offset;
        }
        for (int i = 0; i < _chunks.Length; i++)
        {
            _chunks[i].OffsetX = _columnOffsets[i % _chunkCountX];
        }
    }

    /// <summary>Return the cell at rectangular offset coordinates.</summary>
    public HexCell GetCellByOffset(int xOffset, int zOffset)
    {
        return _cells[xOffset + zOffset * _cellCountX];
    }

    /// <summary>Return the cell at its flat index in the map.</summary>
    public HexCell GetCellByIndex(int cellIndex)
    {
        return _cells[cellIndex];
    }

    /// <summary>Return the cell at the given axial coordinates, or null.</summary>
    public HexCell GetCell(HexCoordinates coordinates)
    {
        int z = coordinates.Z;
        if (z < 0 || z >= _cellCountZ)
        {
            return null;
        }
        int x = coordinates.X + z / 2;
        if (x < 0 || x >= _cellCountX)
        {
            return null;
        }
        return _cells[x + z * _cellCountX];
    }

    public void ShowUI(bool visible)
    {
        foreach (HexGridChunk chunk in _chunks)
        {
            chunk.ShowUI(visible);
        }
    }

    public void FindPath(HexCell fromCell, HexCell toCell, HexUnit unit)
    {
        ClearPath();
        _currentPathFrom = fromCell;
        _currentPathTo = toCell;
        _currentPathExists = Search(fromCell, toCell, unit);
        if (_currentPathExists)
        {
            ShowPath(unit.Speed);
        }
    }

    private void ShowPath(int speed)
    {
        if (_currentPathExists)
        {
            HexCell current = _currentPathTo;
            while (current != _currentPathFrom)
            {
                int turn = (current.Distance - 1) / speed;
                current.SetLabel(turn.ToString());
                current.EnableHighlight(ColorF.White);
                current = current.PathFrom;
            }
        }
        _currentPathFrom.EnableHighlight(ColorF.Blue);
        _currentPathTo.EnableHighlight(ColorF.Red);
    }

    public void ClearPath()
    {
        if (_currentPathExists)
        {
            HexCell current = _currentPathTo;
            while (current != _currentPathFrom)
            {
                current.SetLabel(null);
                current.DisableHighlight();
                current = current.PathFrom;
            }
            current.DisableHighlight();
            _currentPathExists = false;
        }
        else if (_currentPathFrom != null)
        {
            _currentPathFrom.DisableHighlight();
            _currentPathTo.DisableHighlight();
        }
        _currentPathFrom = _currentPathTo = null;
    }

    public System.Collections.Generic.List<HexCell> GetPath()
    {
        if (!_currentPathExists)
        {
            return null;
        }

        var path = ListPool<HexCell>.Get();
        for (HexCell c = _currentPathTo; c != _currentPathFrom; c = c.PathFrom)
        {
            path.Add(c);
        }
        path.Add(_currentPathFrom);
        path.Reverse();
        return path;
    }

    public HexUnit InstantiateUnit() => new HexUnit();

    public void AddUnit(HexUnit unit, HexCell location, float orientation)
    {
        if (unit == null || location == null)
        {
            return;
        }
        _units.Add(unit);
        unit.Grid = this;
        // Assigned to its column by the Location setter, so it wraps with the map.
        unit.Location = location;
        unit.Orientation = orientation;
    }

    public void RemoveUnit(HexUnit unit)
    {
        _units.Remove(unit);
        unit.Die();
    }

    private void ClearUnits()
    {
        for (int i = 0; i < _units.Count; i++)
        {
            _units[i].Die();
        }
        _units.Clear();
    }

    public bool HasPath => _currentPathExists;

    private bool Search(HexCell fromCell, HexCell toCell, HexUnit unit)
    {
        int speed = unit.Speed;
        _searchFrontierPhase += 2;
        if (_searchFrontier == null)
        {
            _searchFrontier = new HexCellPriorityQueue();
        }
        else
        {
            _searchFrontier.Clear();
        }

        fromCell.SearchPhase = _searchFrontierPhase;
        fromCell.Distance = 0;
        _searchFrontier.Enqueue(fromCell);

        while (_searchFrontier.Count > 0)
        {
            HexCell current = _searchFrontier.Dequeue();
            current.SearchPhase += 1;

            if (current == toCell)
            {
                return true;
            }

            // Turn boundary is one step from the start, so bias by -1 (start cell
            // is turn -1, which is never displayed).
            int currentTurn = (current.Distance - 1) / speed;

            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = current.GetNeighbor(d);
                if (neighbor == null || neighbor.SearchPhase > _searchFrontierPhase)
                {
                    continue;
                }

                // The unit decides what it can enter (explored, not underwater,
                // unoccupied) and what each step costs.
                if (!unit.IsValidDestination(neighbor))
                {
                    continue;
                }
                int moveCost = unit.GetMoveCost(current, neighbor, d);
                if (moveCost < 0)
                {
                    continue;
                }

                int distance = current.Distance + moveCost;
                int turn = (distance - 1) / speed;
                if (turn > currentTurn)
                {
                    distance = turn * speed + moveCost;
                }

                if (neighbor.SearchPhase < _searchFrontierPhase)
                {
                    neighbor.SearchPhase = _searchFrontierPhase;
                    neighbor.Distance = distance;
                    neighbor.PathFrom = current;
                    neighbor.SearchHeuristic = neighbor.Coordinates.DistanceTo(toCell.Coordinates);
                    _searchFrontier.Enqueue(neighbor);
                }
                else if (distance < neighbor.Distance)
                {
                    int oldPriority = neighbor.SearchPriority;
                    neighbor.Distance = distance;
                    neighbor.PathFrom = current;
                    _searchFrontier.Change(neighbor, oldPriority);
                }
            }
        }
        return false;
    }

    // --- Visibility ---------------------------------------------------------

    public void IncreaseVisibility(HexCell fromCell, int range)
    {
        List<HexCell> cells = GetVisibleCells(fromCell, range);
        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].IncreaseVisibility();
        }
        ListPool<HexCell>.Add(cells);
    }

    public void DecreaseVisibility(HexCell fromCell, int range)
    {
        List<HexCell> cells = GetVisibleCells(fromCell, range);
        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].DecreaseVisibility();
        }
        ListPool<HexCell>.Add(cells);
    }

    /// <summary>Drop all vision, then re-apply every unit's sight from scratch.</summary>
    public void ResetVisibility()
    {
        if (_cells == null)
        {
            return;
        }
        for (int i = 0; i < _cells.Length; i++)
        {
            _cells[i].ResetVisibility();
        }
        for (int i = 0; i < _units.Count; i++)
        {
            HexUnit unit = _units[i];
            IncreaseVisibility(unit.VisionCell, unit.VisionRange);
        }
    }

    /// <summary>
    /// All cells visible from <paramref name="fromCell"/>. Sight travels along
    /// shortest paths only, its reach is extended by the viewer's elevation, and
    /// tall cells shorten it — so they block the view of lower ground behind them.
    /// </summary>
    private List<HexCell> GetVisibleCells(HexCell fromCell, int range)
    {
        List<HexCell> visibleCells = ListPool<HexCell>.Get();

        _searchFrontierPhase += 2;
        if (_searchFrontier == null)
        {
            _searchFrontier = new HexCellPriorityQueue();
        }
        else
        {
            _searchFrontier.Clear();
        }

        // A high vantage point sees further.
        range += fromCell.ViewElevation;
        HexCoordinates fromCoordinates = fromCell.Coordinates;

        fromCell.SearchPhase = _searchFrontierPhase;
        fromCell.Distance = 0;
        _searchFrontier.Enqueue(fromCell);

        while (_searchFrontier.Count > 0)
        {
            HexCell current = _searchFrontier.Dequeue();
            current.SearchPhase += 1;
            visibleCells.Add(current);

            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = current.GetNeighbor(d);
                if (neighbor == null ||
                    neighbor.SearchPhase > _searchFrontierPhase ||
                    !neighbor.Explorable)
                {
                    continue;
                }

                int distance = current.Distance + 1;
                // Tall cells eat into the remaining range (so they block sight),
                // and vision may not bend around obstacles: only shortest paths.
                if (distance + neighbor.ViewElevation > range ||
                    distance > fromCoordinates.DistanceTo(neighbor.Coordinates))
                {
                    continue;
                }

                if (neighbor.SearchPhase < _searchFrontierPhase)
                {
                    neighbor.SearchPhase = _searchFrontierPhase;
                    neighbor.Distance = distance;
                    neighbor.SearchHeuristic = 0;
                    _searchFrontier.Enqueue(neighbor);
                }
                else if (distance < neighbor.Distance)
                {
                    int oldPriority = neighbor.SearchPriority;
                    neighbor.Distance = distance;
                    _searchFrontier.Change(neighbor, oldPriority);
                }
            }
        }
        return visibleCells;
    }

    // --- Serialization ------------------------------------------------------

    public void Save(System.IO.BinaryWriter writer)
    {
        writer.Write(_cellCountX);
        writer.Write(_cellCountZ);
        writer.Write(Wrapping);
        foreach (HexCell cell in _cells)
        {
            cell.Save(writer);
        }
        writer.Write(_units.Count);
        for (int i = 0; i < _units.Count; i++)
        {
            _units[i].Save(writer);
        }
    }

    /// <summary>Read a map; false when its size can't be made. Throws on a truncated or corrupt file.</summary>
    public bool Load(System.IO.BinaryReader reader, int header)
    {
        ClearPath();
        ClearUnits();
        int x = 20, z = 15;
        if (header >= 1)
        {
            x = reader.ReadInt32();
            z = reader.ReadInt32();
        }
        // Maps older than version 5 predate wrapping, so they don't wrap.
        bool wrapping = header >= 5 && reader.ReadBoolean();
        if ((x != _cellCountX || z != _cellCountZ || Wrapping != wrapping) &&
            !CreateMap(x, z, wrapping))
        {
            return false;
        }

        // A saved map already represents settled visibility, so snap instead of
        // animating every cell (which would also be slow on large maps).
        bool originalImmediateMode = _cellShaderData.ImmediateMode;
        _cellShaderData.ImmediateMode = true;
        try
        {
            foreach (HexCell cell in _cells)
            {
                cell.Load(reader, header);
            }
            foreach (HexGridChunk chunk in _chunks)
            {
                chunk.Refresh();
            }
            if (header >= 2)
            {
                int unitCount = reader.ReadInt32();
                for (int i = 0; i < unitCount; i++)
                {
                    HexUnit.Load(reader, this);
                }
            }
        }
        finally
        {
            _cellShaderData.ImmediateMode = originalImmediateMode;
        }
        return true;
    }
}
