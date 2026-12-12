namespace NovusOrdo;

/// <summary>
/// Headless integrity check of the terrain surface: generate a map,
/// triangulate every chunk, weld vertices by position and count how many
/// triangles share each edge. A watertight surface has exactly two per edge
/// everywhere except the map's outer rim; anything else is a crack or a
/// fold. Also counts face-down triangles, which read as holes from above.
/// </summary>
public static class MeshCheck
{
    private static string Describe(HexGrid grid, Vector3 p)
    {
        HexCell c = grid.GetCell(p);
        if (c == null)
        {
            return "(no cell)";
        }
        string roads = "";
        for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell n = c.GetNeighbor(d);
            roads += c.HasRoadThroughEdge(d) ? "R" : "-";
            roads += n == null ? "x" : $"{n.Elevation}/{n.WaterLevel}{(n.HasRiver ? "~" : "")}";
            roads += " ";
        }
        return $"[cell {c.Coordinates} elev {c.Elevation} water {c.WaterLevel} terrain {c.TerrainTypeIndex} " +
            $"in {(c.HasIncomingRiver ? c.IncomingRiver.ToString() : "-")} out {(c.HasOutgoingRiver ? c.OutgoingRiver.ToString() : "-")} " +
            $"nbrs {roads}]";
    }

    public static int Run(int sizeX, int sizeZ, int? seed, bool wrapping, int maxOpen, int maxFaceDown)
    {
        var grid = new HexGrid();
        var gameUI = new HexGameUI { Grid = grid };
        var editor = new HexMapEditor(grid, gameUI);
        editor.SetWrapping(wrapping);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (seed is int s)
        {
            editor.SetUseFixedSeed(true);
            editor.SetMapSeed(s);
            editor.CreateNewMap(sizeX, sizeZ);
        }
        else
        {
            editor.GenerateStartupMap();
        }
        long generateMs = watch.ElapsedMilliseconds;
        watch.Restart();
        grid.Update(0f);
        long triangulateMs = watch.ElapsedMilliseconds;

        Console.WriteLine($"map {grid.CellCountXValue}x{grid.CellCountZValue} seed {editor.GetMapSeed()} wrap {wrapping}");
        Console.WriteLine($"generate {generateMs} ms, triangulate {triangulateMs} ms");
        bool ok = CheckSurface(grid, maxOpen, maxFaceDown, _ => false);
        // A checkerboard puts opposite LODs on either side of every interior chunk edge.
        int columns = grid.CellCountXValue / HexMetrics.ChunkSizeX;
        Console.WriteLine("Mixed LOD:");
        ok &= CheckSurface(grid, maxOpen, maxFaceDown, i => (i % columns + i / columns) % 2 == 0);
        Console.WriteLine("Far LOD:");
        ok &= CheckSurface(grid, maxOpen, maxFaceDown, _ => true);
        Console.WriteLine(ok ? "MESH OK" : "MESH BROKEN");
        return ok ? 0 : 1;
    }

    private static bool CheckSurface(HexGrid grid, int maxOpen, int maxFaceDown, Func<int, bool> far)
    {
        bool wrapping = grid.Wrapping;
        // Weld by position within 1/1000 unit: coincident vertices from
        // different triangulation paths agree to far better than that. Buckets
        // are twice that size and all neighbours are searched, so two points
        // straddling a bucket boundary still weld.
        const float tolerance = 0.001f;
        const float bucket = 2f * tolerance;
        var ids = new Dictionary<(int, int, int), List<int>>();
        var edges = new Dictionary<(int, int), int>();
        var positions = new List<Vector3>();
        int triangles = 0, faceDown = 0;
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;

        // A wrapping map's east column meets the west one a full map width
        // away; fold X so the seam welds like any other shared edge.
        float wrapWidth = grid.CellCountXValue * HexMetrics.InnerDiameter;

        int Id(Vector3 v)
        {
            if (wrapping)
            {
                v.X = Mathf.PosMod(v.X, wrapWidth);
            }
            int kx = (int)MathF.Floor(v.X / bucket), ky = (int)MathF.Floor(v.Y / bucket), kz = (int)MathF.Floor(v.Z / bucket);
            for (int x = kx - 1; x <= kx + 1; x++)
            {
                for (int y = ky - 1; y <= ky + 1; y++)
                {
                    for (int z = kz - 1; z <= kz + 1; z++)
                    {
                        if (ids.TryGetValue((x, y, z), out List<int> list))
                        {
                            foreach (int candidate in list)
                            {
                                if (Vector3.DistanceSquared(positions[candidate], v) <= tolerance * tolerance)
                                {
                                    return candidate;
                                }
                            }
                        }
                    }
                }
            }
            int id = positions.Count;
            positions.Add(v);
            if (!ids.TryGetValue((kx, ky, kz), out List<int> own))
            {
                ids[(kx, ky, kz)] = own = new List<int>();
            }
            own.Add(id);
            return id;
        }

        void Edge(int a, int b)
        {
            if (a == b)
            {
                return;
            }
            var key = a < b ? (a, b) : (b, a);
            edges[key] = edges.TryGetValue(key, out int n) ? n + 1 : 1;
        }

        for (int chunk = 0; chunk < grid.Chunks.Count; chunk++)
        {
            HexMesh terrain = grid.Chunks[chunk].Terrain;
            float[] d = terrain.VertexData;
            int[] tri = far(chunk) && terrain.FarIndices.Length > 0 ? terrain.FarIndices : terrain.Indices;
            // Only search the 27 spatial buckets once per indexed vertex.
            var welded = new int[terrain.VertexCount];
            Array.Fill(welded, -1);
            int Weld(int i, Vector3 p) => welded[i] >= 0 ? welded[i] : welded[i] = Id(p);
            const int f = HexMesh.FloatsPerVertex;
            Vector3 At(int i) => new(d[tri[i] * f], d[tri[i] * f + 1], d[tri[i] * f + 2]);
            for (int t = 0; t + 3 <= tri.Length; t += 3)
            {
                Vector3 a = At(t), b = At(t + 1), c = At(t + 2);
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared() < 1e-10f)
                {
                    continue; // degenerate sliver, contributes no surface
                }
                triangles++;
                HexCell under = grid.GetCell(a);
                if (n.Y < 0f && under != null && !under.IsUnderwater)
                {
                    faceDown++;
                    if (faceDown <= 5)
                    {
                        Console.WriteLine($"  face-down {a} {b} {c} (normal {Vector3.Normalize(n)}) {Describe(grid, a)}");
                    }
                }
                int ia = Weld(tri[t], a), ib = Weld(tri[t + 1], b), ic = Weld(tri[t + 2], c);
                Edge(ia, ib);
                Edge(ib, ic);
                Edge(ic, ia);
                minX = MathF.Min(minX, MathF.Min(a.X, MathF.Min(b.X, c.X)));
                maxX = MathF.Max(maxX, MathF.Max(a.X, MathF.Max(b.X, c.X)));
                minZ = MathF.Min(minZ, MathF.Min(a.Z, MathF.Min(b.Z, c.Z)));
                maxZ = MathF.Max(maxZ, MathF.Max(a.Z, MathF.Max(b.Z, c.Z)));
            }
        }

        // An open edge is fine only out on the rim of the map.
        float rim = HexMetrics.OuterRadius + HexMetrics.CellPerturbStrength;
        bool OnRim(Vector3 p) =>
            (!wrapping && (p.X < minX + rim || p.X > maxX - rim)) || p.Z < minZ + rim || p.Z > maxZ - rim;

        int open = 0, interiorOpen = 0, overShared = 0;
        foreach (var (key, count) in edges)
        {
            if (count == 1)
            {
                open++;
                if (!OnRim(positions[key.Item1]) || !OnRim(positions[key.Item2]))
                {
                    interiorOpen++;
                    if (interiorOpen <= 5)
                    {
                        Console.WriteLine($"  open edge {positions[key.Item1]} - {positions[key.Item2]} {Describe(grid, positions[key.Item1])}");
                    }
                }
            }
            else if (count > 2)
            {
                overShared++;
            }
        }

        Console.WriteLine($"terrain triangles {triangles}, vertices {positions.Count}, edges {edges.Count}");
        Console.WriteLine($"open edges {open} (interior {interiorOpen}), edges shared by >2: {overShared}, face-down land triangles {faceDown}");
        return interiorOpen <= maxOpen && overShared == 0 && faceDown <= maxFaceDown;
    }
}
