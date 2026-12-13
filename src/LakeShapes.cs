using System;
using System.Collections.Generic;
using System.Numerics;

namespace NovusOrdo;

/// <summary>
/// The shoreline of lakes and seas, as a world-space field independent of the hex
/// grid. Lakes stay per-cell water in the data (rivers, pathfinding, owners
/// and resources are unchanged); only what is drawn follows this field.
///
/// A small lake's outline is a smooth union of a disc on every lake cell and a band
/// between neighbouring ones, bent by a broad noise warp and frayed by a fine
/// one, plus a channel out to every edge a river crosses so rivers still reach
/// the water. Seas and large lakes use the smoothed distance difference between
/// water and land instead. The field holds, per texel (InnerDiameter / 16
/// apart), the signed distance to that outline (negative inside), the lake's
/// surface height and how much of the texel lies in a water cell.
///
/// Three things read it, all through pure functions of world position, so
/// the terrain stays watertight:
/// - <see cref="Apply"/> reshapes the ground: inside the outline it sinks below
///   the surface, outside it rises to the bank, so the shore is wherever the
///   outline says, not where the hex mesh happens to cut the water plane;
/// - <see cref="AddSurface"/> lays one flat water lattice over each lake;
/// - water.glsl's LakeShore() clips that lattice to the outline per pixel,
///   which is what makes the shore smooth at any mesh density.
/// Built on the main thread before triangulation, read-only during it.
/// </summary>
public static class LakeShapes
{
    public const float Texel = HexMetrics.InnerDiameter / 16f;
    /// <summary>Spacing of the water lattice; divides the map width, so a wrapping map's seam lines up.</summary>
    public const float Step = HexMetrics.InnerDiameter / 8f;
    /// <summary>Beyond this distance outside an outline nothing is reshaped: the bank cap has passed <see cref="BandTop"/>.</summary>
    public const float Reach = 18f;
    /// <summary>Ground this far above the surface is never reshaped, so mountains near a lake keep their shape.</summary>
    private const float BandTop = 10f;
    private const float BandBottom = 4f;
    private const float None = 64f;
    /// <summary>How far below the surface the ground sits at the waterline.</summary>
    private const float Sink = 0.55f;
    /// <summary>Rise of the ground per world unit away from the waterline.</summary>
    private const float BankSlope = 0.6f;
    /// <summary>Deepest the shaping digs below the surface; the lake cell's own bed is about this deep.</summary>
    private const float MaxDepth = 1.6f;

    private static float[] _distance = Array.Empty<float>();
    private static float[] _surface = Array.Empty<float>();
    private static float[] _bed = Array.Empty<float>();
    private static int _width, _height;
    private static float _originX, _originZ;
    private static bool _wrapping;

    /// <summary>The distance channel for the GPU (R16F, clamped to ±64), its rect, and a version that changes with it.</summary>
    public static Half[] GpuData { get; private set; } = Array.Empty<Half>();
    public static int Width => _width;
    public static int Height => _height;
    public static Vector4 Rect { get; private set; }
    public static int Version { get; private set; }

    private readonly record struct Disc(Vector2 Center, float Radius);
    private readonly record struct Channel(Vector2 From, Vector2 To, float Radius);
    // Surface carries a swamp's lift (FitSwampsToBanks), so refitting a pool rebuilds the field.
    private readonly record struct WaterCell(int? Level, HexDirection? In, HexDirection? Out, float Surface, bool Swamp);
    private static WaterCell[] _previous = [];
    private static HexCell _first;
    private static int[] _layout = [];

    /// <summary>
    /// Mark lake cells and rebuild the field. A lake is a connected body of
    /// non-swamp water at one level that never reaches the map's rim (that is
    /// the sea). Swamp pools get an outline like a small lake's.
    /// </summary>
    public static void Build(HexGrid grid)
    {
        int countX = grid.CellCountXValue, countZ = grid.CellCountZValue, cells = countX * countZ;
        // Painting a road, biome or owner does not move the shoreline. A new map
        // needs classification even when all its water matches the previous one.
        var current = new WaterCell[cells];
        for (int i = 0; i < cells; i++)
        {
            HexCell cell = grid.GetCellByIndex(i);
            if (cell.IsUnderwater)
            {
                current[i] = new(cell.WaterLevel, cell.HasIncomingRiver ? cell.IncomingRiver : null,
                    cell.HasOutgoingRiver ? cell.OutgoingRiver : null, cell.WaterSurfaceY, cell.IsSwamp);
            }
        }
        bool sameMap = _first == grid.GetCellByIndex(0);
        if (sameMap && current.AsSpan().SequenceEqual(_previous)) return;
        if (!sameMap) _layout = new int[cells];
        _wrapping = grid.Wrapping;
        float mapWidth = countX * HexMetrics.InnerDiameter;
        _originX = _wrapping ? 0f : -HexMetrics.InnerDiameter;
        _originZ = -2f * HexMetrics.OuterRadius;
        float height = (countZ * 1.5f + 4f) * HexMetrics.OuterRadius;
        int w = (countX + (_wrapping ? 0 : 2)) * 16, h = (int)MathF.Ceiling(height / Texel);
        if (w != _width || h != _height)
        {
            _width = w;
            _height = h;
            _distance = new float[w * h];
            _surface = new float[w * h];
            _bed = new float[w * h];
        }
        Array.Fill(_distance, None);
        Array.Clear(_surface);
        Array.Clear(_bed);

        var lake = new List<HexCell>();
        var seen = new bool[cells];
        var broad = new bool[cells];
        var discs = new List<Disc>();
        var channels = new List<Channel>();
        for (int i = 0; i < cells; i++)
        {
            HexCell start = grid.GetCellByIndex(i);
            if (current[i].Level == null)
            {
                if (_layout[i] != 0) start.RefreshChunks(2);
                start.IsLake = false;
                _layout[i] = 0;
                continue;
            }
            if (seen[i]) continue;
            lake.Clear();
            lake.Add(start);
            seen[i] = true;
            bool sea = false;
            for (int head = 0; head < lake.Count; head++)
            {
                for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell n = lake[head].GetNeighbor(d);
                    if (n == null)
                    {
                        sea = true;
                    }
                    else if (!seen[n.Index] && n.IsUnderwater && n.IsSwamp == start.IsSwamp && n.WaterLevel == start.WaterLevel)
                    {
                        seen[n.Index] = true;
                        lake.Add(n);
                    }
                }
            }
            // The local disc layout is ambiguous beyond half a wrap, and
            // becomes quadratic for large basins.
            bool useCoast = sea || lake.Count > 64 || (_wrapping && lake.Count * 2 >= countX);
            int layout = sea ? -1 : useCoast ? -2 : i + 1;
            foreach (HexCell cell in lake)
            {
                // Closing a strait changes the whole basin; moving a small
                // lake's first cell changes the noise offset around all its banks.
                if (sameMap && (_layout[cell.Index] != layout || current[cell.Index] != _previous[cell.Index]))
                {
                    cell.RefreshChunks(2);
                }
                _layout[cell.Index] = layout;
                // A swamp keeps its hex water meshes (they carry the mud
                // shading); the field only clips them to the ragged outline.
                cell.IsLake = !sea && !start.IsSwamp;
                broad[cell.Index] = useCoast;
            }
            if (!useCoast) AddLake(grid, lake, discs, channels, mapWidth);
        }
        AddCoasts(grid, broad);
        _first = grid.GetCellByIndex(0);
        _previous = current;

        var data = new Half[w * h];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (Half)Math.Clamp(_distance[i], -None, None);
        }
        for (int i = 0; i < cells; i++)
        {
            HexCell cell = grid.GetCellByIndex(i);
            if (!cell.IsUnderwater || cell.IsSwamp) continue;
            System.Diagnostics.Debug.Assert(Sample(cell.Position.X, cell.Position.Z, out _, out _) < 0f);
        }
        GpuData = data;
        Rect = new Vector4(_originX, _originZ, w * Texel, h * Texel);
        Version++;
    }

    // A sea can span the wrap seam in every row. Work in a local window instead
    // of unwrapping the whole body around one cell and testing every disc per texel.
    private static void AddCoasts(HexGrid grid, bool[] water)
    {
        const float dx = HexMetrics.InnerDiameter, dz = 1.5f * HexMetrics.OuterRadius;
        int cols = grid.CellCountXValue, rows = grid.CellCountZValue;
        System.Threading.Tasks.Parallel.For(0, _height, z =>
        {
            float pz = _originZ + (z + 0.5f) * Texel;
            for (int x = 0; x < _width; x++)
            {
                float px = _originX + (x + 0.5f) * Texel;
                Vector3 p = new(px, 0f, pz);
                Vector4 warp = HexMetrics.SampleGroundNoise(p, HexMetrics.NoiseScale * 6f);
                Vector2 q = new(px + (warp.X - 0.5f) * 10f, pz + (warp.Z - 0.5f) * 10f);
                float wet = None, dry = None, mouth = None, surface = 0f;
                int row = (int)MathF.Round(q.Y / dz);
                for (int j = row - 2; j <= row + 2; j++)
                {
                    float shift = (j & 1) * 0.5f;
                    int col = (int)MathF.Round(q.X / dx - shift);
                    for (int i = col - 2; i <= col + 2; i++)
                    {
                        Vector2 center = new((i + shift) * dx, j * dz);
                        float r = Vector2.Distance(center, q);
                        if (r >= 37f) continue;
                        int ix = _wrapping ? Mathf.PosMod(i, cols) : Math.Clamp(i, 0, cols - 1);
                        int index = Math.Clamp(j, 0, rows - 1) * cols + ix;
                        if (!water[index])
                        {
                            dry = SmoothMin(dry, r, 6f);
                            continue;
                        }
                        HexCell cell = grid.GetCellByIndex(index);
                        if (r < wet) surface = cell.WaterSurfaceY;
                        wet = SmoothMin(wet, r, 6f);
                        if (!cell.HasRiver || r > 20f) continue;
                        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                        {
                            if (!cell.HasRiverThroughEdge(d) || cell.GetNeighbor(d).IsUnderwater) continue;
                            Vector2 end = center + MouthOffset(cell, d);
                            mouth = MathF.Min(mouth, Segment(new Vector2(px, pz), center, end) - 3f);
                        }
                    }
                }
                if (wet >= 30f) continue;
                float fine = HexMetrics.SampleGroundNoise(p, HexMetrics.NoiseScale * 24f).Y;
                // Half the distance difference is zero on the shore. Cap the
                // inland reach before joining the unwarped mouth, never after.
                float s = (wet - MathF.Min(dry, 30f)) * 0.5f + (fine - 0.5f) * 2.6f;
                s = Mathf.Lerp(s, wet - 10f, Mathf.SmoothStep(14f, 28f, wet));
                s = SmoothMin(s, mouth, 2f);
                int t = z * _width + x;
                if (s >= _distance[t]) continue;
                _distance[t] = s;
                _surface[t] = surface;
                _bed[t] = Mathf.SmoothStep(-4f, 4f, dry - wet);
            }
        });
    }

    private static Vector2 MouthOffset(HexCell cell, HexDirection d)
    {
        Vector3 edge = HexMetrics.Perturb(cell.Position + HexMetrics.GetSolidEdgeMiddle(d) / HexMetrics.SolidFactor);
        return new Vector2(edge.X - cell.Position.X, edge.Z - cell.Position.Z);
    }

    private static void AddLake(HexGrid grid, List<HexCell> lake, List<Disc> discs, List<Channel> channels, float mapWidth)
    {
        // Everything is laid out relative to the first cell, unwrapped, so a
        // lake across a wrapping map's seam stays in one piece.
        Vector2 origin = new(lake[0].Position.X, lake[0].Position.Z);
        Vector2 Local(Vector3 p)
        {
            float dx = p.X - origin.X;
            if (_wrapping)
            {
                dx -= MathF.Round(dx / mapWidth) * mapWidth;
            }
            return new Vector2(dx, p.Z - origin.Y);
        }

        discs.Clear();
        channels.Clear();
        float surface = lake[0].WaterSurfaceY;
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (HexCell cell in lake)
        {
            Vector2 c = Local(cell.Position);
            min = Vector2.Min(min, c);
            max = Vector2.Max(max, c);
            // One disc per cell, joined to its neighbours below: the cluster's
            // own outline, which the noise in Shape then bends into bays and capes.
            discs.Add(new Disc(c, 7.5f));
            // Rivers cross the hex edge at its middle: reach it, or the river
            // ends on a dry bank short of the lake. Neighbouring cells of one
            // lake are joined by a band wide enough to fill the triangle
            // between three of them, so a big lake has no dry islands inside.
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell n = cell.GetNeighbor(d);
                if (d <= HexDirection.SE && n != null && lake.Contains(n))
                {
                    channels.Add(new Channel(c, Local(n.Position), 7.5f));
                }
                if (cell.HasRiverThroughEdge(d) && !n.IsUnderwater)
                {
                    channels.Add(new Channel(c, c + MouthOffset(cell, d), 3f));
                }
            }
        }

        float lift = lake[0].Index * 0.37f; // a different wiggle per lake
        float Shape(Vector2 p)
        {
            // Two scales of noise: a broad warp that bends the whole outline off
            // the hex cluster, and a fine one that frays the shore into coves.
            // Both are kept gentle enough for Apply's slope limit.
            Vector4 n = HexMetrics.SampleNoise(new Vector3(p.X * 8f + lift * 97f, 0f, p.Y * 8f + lift * 53f));
            Vector4 f = HexMetrics.SampleNoise(new Vector3(p.X * 26f + lift * 31f, 0f, p.Y * 26f + lift * 71f));
            Vector2 q = p + new Vector2(n.X - 0.5f, n.Z - 0.5f) * 7f;
            float s = None;
            foreach (Disc disc in discs)
            {
                s = SmoothMin(s, Vector2.Distance(q, disc.Center) - disc.Radius, 4f);
            }
            foreach (Channel ch in channels)
            {
                Vector2 at = ch.Radius < 5f ? p : q; // river mouths stay where the river is
                s = SmoothMin(s, Segment(at, ch.From, ch.To) - ch.Radius, ch.Radius < 5f ? 1.5f : 4f);
            }
            return s + (f.Y - 0.5f) * 3f;
        }

        const float margin = 16f + Reach + 4f * Texel;
        int x0 = (int)MathF.Floor((origin.X + min.X - margin - _originX) / Texel);
        int x1 = (int)MathF.Ceiling((origin.X + max.X + margin - _originX) / Texel);
        int z0 = Math.Max(0, (int)MathF.Floor((origin.Y + min.Y - margin - _originZ) / Texel));
        int z1 = Math.Min(_height - 1, (int)MathF.Ceiling((origin.Y + max.Y + margin - _originZ) / Texel));
        if (!_wrapping)
        {
            x0 = Math.Max(0, x0);
            x1 = Math.Min(_width - 1, x1);
        }
        int bw = x1 - x0 + 1, bh = z1 - z0 + 1;
        var inLake = new float[bw * bh];
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                var world = new Vector3(_originX + (x + 0.5f) * Texel, 0f, _originZ + (z + 0.5f) * Texel);
                int t = Index(x, z);
                float s = Shape(Local(world));
                if (s < _distance[t])
                {
                    _distance[t] = s;
                    _surface[t] = surface;
                }
                if (_wrapping)
                {
                    world.X = Mathf.PosMod(world.X, mapWidth);
                }
                HexCell cell = grid.GetCell(world);
                inLake[(z - z0) * bw + (x - x0)] = cell != null && lake.Contains(cell) ? 1f : 0f;
            }
        }
        // Soften the lake cells' outline over a few texels, so the bank the
        // ground rises to never steps along a hex edge.
        var blurred = new float[bw * bh];
        for (int z = 0; z < bh; z++)
        {
            for (int x = 0; x < bw; x++)
            {
                float sum = 0f;
                for (int dz = -2; dz <= 2; dz++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int xx = Math.Clamp(x + dx, 0, bw - 1), zz = Math.Clamp(z + dz, 0, bh - 1);
                        sum += inLake[zz * bw + xx];
                    }
                }
                blurred[z * bw + x] = sum / 25f;
            }
        }
        for (int z = 0; z < bh; z++)
        {
            for (int x = 0; x < bw; x++)
            {
                int t = Index(x + x0, z + z0);
                _bed[t] = MathF.Max(_bed[t], blurred[z * bw + x]);
            }
        }
    }

    private static int Index(int x, int z) => z * _width + (_wrapping ? Mathf.PosMod(x, _width) : x);

    /// <summary>Signed distance to the nearest shoreline (negative inside), surface height and water-cell weight.</summary>
    public static float Sample(float x, float z, out float surface, out float bed)
    {
        surface = 0f;
        bed = 0f;
        if (_width == 0)
        {
            return None;
        }
        float u = (x - _originX) / Texel - 0.5f, v = (z - _originZ) / Texel - 0.5f;
        int ix = (int)MathF.Floor(u), iz = (int)MathF.Floor(v);
        float fx = u - ix, fz = v - iz;
        if (iz < 0 || iz + 1 >= _height || (!_wrapping && (ix < 0 || ix + 1 >= _width)))
        {
            return None;
        }
        int a = Index(ix, iz), b = Index(ix + 1, iz), c = Index(ix, iz + 1), d = Index(ix + 1, iz + 1);
        float s = Bilinear(_distance, a, b, c, d, fx, fz);
        if (s >= Reach)
        {
            return s;
        }
        surface = Bilinear(_surface, a, b, c, d, fx, fz);
        bed = Bilinear(_bed, a, b, c, d, fx, fz);
        return s;
    }

    /// <summary>
    /// The ground height at a point near a lake: under the surface inside the
    /// outline, rising off it outside, the lake cells' own bed lifted to the
    /// bank where the outline leaves it dry. A pure function of the point.
    /// </summary>
    public static float Apply(Vector3 p)
    {
        float s = Sample(p.X, p.Z, out float surface, out float bed);
        if (s >= Reach)
        {
            return p.Y;
        }
        // A bank that climbs away from the waterline: inside the outline it
        // holds the ground under water, outside it turns the hex terrace into a
        // slope. It fades out with height (BandBottom..BandTop over the
        // surface), so a mountain by the lake keeps its own shape, and by Reach
        // it is above the band, so it lets go continuously. Keep it gentle: two
        // copies of a vertex can differ by ~3e-4 in X or Z and --check welds
        // within 1e-3, so the height may change by at most ~3 per unit (the
        // outline's noise steepens the distance by up to ~2x).
        float y = p.Y;
        // Leave room for the unsplit terrace edges to bridge a small inlet.
        float slope = Mathf.Lerp(0.38f, BankSlope, Mathf.SmoothStep(0f, 8f, s));
        float cap = MathF.Max(surface - Sink + slope * s, surface - MaxDepth);
        float hold = 1f - Mathf.SmoothStep(surface + BandBottom, surface + BandTop, y);
        y = Mathf.Lerp(y, MathF.Min(y, cap), hold);
        if (s > 0f && bed > 0f)
        {
            float floor = surface - Sink + 0.8f * Mathf.SmoothStep(0f, 3f, s);
            y = Mathf.Lerp(y, MathF.Max(y, floor), bed);
        }
        return y;
    }

    /// <summary>
    /// Lay the flat water lattice for the part of a lake over this cell: every
    /// lattice square whose centre lies in the cell and that reaches inside
    /// an outline. Squares are shared by neighbouring cells through the global
    /// lattice, so the surface has no cracks; the shader clips it to the shore.
    /// </summary>
    public static void AddSurface(HexCell cell, HexMesh water)
    {
        Vector3 c = cell.Position;
        if (!cell.IsLake)
        {
            bool nearLake = false;
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                nearLake |= cell.GetNeighbor(d)?.IsLake == true;
            if (!nearLake) return;
        }
        float r = HexMetrics.OuterRadius + Step;
        int i0 = (int)MathF.Floor((c.X - r) / Step), i1 = (int)MathF.Ceiling((c.X + r) / Step);
        int j0 = (int)MathF.Floor((c.Z - r) / Step), j1 = (int)MathF.Ceiling((c.Z + r) / Step);
        for (int j = j0; j < j1; j++)
        {
            for (int i = i0; i < i1; i++)
            {
                float x0 = i * Step, z0 = j * Step, x1 = x0 + Step, z1 = z0 + Step;
                var center = new Vector3(x0 + Step * 0.5f, 0f, z0 + Step * 0.5f);
                if (!HexCoordinates.FromPosition(center).Equals(cell.Coordinates))
                {
                    continue;
                }
                float s00 = Sample(x0, z0, out float y00, out _), s10 = Sample(x1, z0, out float y10, out _);
                float s01 = Sample(x0, z1, out float y01, out _), s11 = Sample(x1, z1, out float y11, out _);
                // The outline's fine noise can dip inside a square between its
                // corners, so keep any square within a few units of it.
                if (MathF.Min(MathF.Min(s00, s10), MathF.Min(s01, s11)) > 3.5f)
                {
                    continue;
                }
                // A corner outside every outline carries no height of its own:
                // borrow the square's, which is what the shader clips to.
                float y = MathF.Max(MathF.Max(y00, y10), MathF.Max(y01, y11));
                var v00 = new Vector3(x0, s00 < Reach ? y00 : y, z0);
                var v10 = new Vector3(x1, s10 < Reach ? y10 : y, z0);
                var v01 = new Vector3(x0, s01 < Reach ? y01 : y, z1);
                var v11 = new Vector3(x1, s11 < Reach ? y11 : y, z1);
                var indices = new Vector3(cell.Index, cell.Index, cell.Index);
                // Weight alpha 0 keeps the lattice over dry mud from shading as swamp.
                water.AddTriangleUnperturbed(v00, v01, v11);
                water.AddTriangleCellData(indices, LatticeWeights);
                water.AddTriangleUnperturbed(v00, v11, v10);
                water.AddTriangleCellData(indices, LatticeWeights);
            }
        }
    }

    private static readonly ColorF LatticeWeights = new(1f, 0f, 0f, 0f);

    private static float Bilinear(float[] f, int a, int b, int c, int d, float fx, float fz) =>
        Mathf.Lerp(Mathf.Lerp(f[a], f[b], fx), Mathf.Lerp(f[c], f[d], fx), fz);

    private static float SmoothMin(float a, float b, float k)
    {
        float h = Math.Clamp(0.5f + 0.5f * (b - a) / k, 0f, 1f);
        return Mathf.Lerp(b, a, h) - k * h * (1f - h);
    }

    private static float Segment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }
}
