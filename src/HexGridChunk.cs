namespace NovusOrdo;

/// <summary>
/// A fixed-size block of cells. Owns a terrain mesh and a river-water mesh, and
/// performs all triangulation. Changes mark the chunk dirty and it re-builds
/// once per frame.
/// </summary>
public sealed class HexGridChunk
{
    private readonly HexCell[] _cells;
    private readonly HexMesh _terrain;
    private readonly HexMesh _rivers;
    private readonly HexMesh _roads;
    private readonly HexMesh _water;
    private readonly HexMesh _waterShore;
    private readonly HexMesh _estuaries;
    private readonly HexFeatureManager _features;
    private bool _dirty;
    private bool _decalsDirty;

    private static readonly ColorF Color1 = new(1f, 0f, 0f);
    private static readonly ColorF Color2 = new(0f, 1f, 0f);
    private static readonly ColorF Color3 = new(0f, 0f, 1f);

    /// <summary>Editor mode: shaders treat every cell as visible and explored.</summary>
    public static bool EditMode { get; private set; }

    public static bool ShowGrid { get; private set; }

    public static void SetEditMode(bool editMode) => EditMode = editMode;

    public static void SetShowGrid(bool show) => ShowGrid = show;

    public HexMesh Terrain => _terrain;
    public bool FarTerrain { get; private set; }

    public void SelectTerrainLod(float widthPixels)
    {
        // Keep the previous level between thresholds so small camera moves can't flip it back.
        FarTerrain = widthPixels < (FarTerrain ? 240f : 200f);
    }

    public HexMesh Rivers => _rivers;
    public HexMesh Roads => _roads;
    public HexMesh Water => _water;
    public HexMesh WaterShore => _waterShore;
    public HexMesh Estuaries => _estuaries;
    public HexFeatureManager Features => _features;
    /// <summary>Ground decals of this chunk's cells: the territory borders (<see cref="HexTerritory"/>).</summary>
    public OverlayBatch Decals { get; } = new();
    public bool DecalsDirty => _decalsDirty;
    public IReadOnlyList<HexCell> Cells => _cells;

    /// <summary>World X shift of the column this chunk sits in (map wrapping).</summary>
    public float OffsetX { get; set; }

    public HexGridChunk()
    {
        _cells = new HexCell[HexMetrics.ChunkSizeX * HexMetrics.ChunkSizeZ];
        _terrain = new HexMesh
        {
            UseCollider = true, UseCellData = true, SmoothNormals = true,
            ApplyMountainRise = true, ApplyGroundRelief = true, CurveSubdivisions = 2,
            CompactVertices = true,
        };
        _rivers = new HexMesh
        {
            UseCellData = true, UseUv = true, UseUv2 = true,
            ApplyMountainRise = true, ApplyGroundRelief = true,
        };
        _roads = new HexMesh
        {
            UseCellData = true, UseUv = true,
            ApplyMountainRise = true, ApplyGroundRelief = true,
        };
        _water = new HexMesh { UseCellData = true };
        _waterShore = new HexMesh { UseCellData = true, UseUv = true };
        _estuaries = new HexMesh { UseCellData = true, UseUv = true, UseUv2 = true };
        _features = new HexFeatureManager();
    }

    public void AddCell(int index, HexCell cell)
    {
        _cells[index] = cell;
        cell.Chunk = this;
    }

    public void Refresh()
    {
        _dirty = true;
        // Any cell edit can move a mountain, a river or a coastline, all of
        // which feed the mountain height field. Marking it stale is a single
        // bool; the rebuild happens once, on the first chunk to triangulate.
        HexMetrics.InvalidateMountainField();
    }

    /// <summary>Re-triangulate if anything changed since the last call; true if it did.</summary>
    /// <summary>Needs re-triangulating (see <see cref="Update"/>).</summary>
    public bool Dirty => _dirty;

    public bool Update()
    {
        if (!_dirty)
        {
            return false;
        }
        Triangulate();
        _dirty = false;
        _decalsDirty = true; // they are draped on the terrain just rebuilt
        return true;
    }

    public void RefreshDecals() => _decalsDirty = true;

    /// <summary>Rebuild the decals; needs every chunk triangulated, since they probe its heights.</summary>
    public void BuildDecals(HexGrid grid)
    {
        HexTerritory.Build(_cells, grid, Decals);
        _decalsDirty = false;
    }

    /// <summary>Free every GPU buffer this chunk owns.</summary>
    public void Release()
    {
        _terrain.Release();
        _rivers.Release();
        _roads.Release();
        _water.Release();
        _waterShore.Release();
        _estuaries.Release();
        _features.Release();
        Decals.Release();
    }

    public void ShowUI(bool visible)
    {
        foreach (HexCell cell in _cells)
        {
            cell?.SetLabelVisible(visible);
        }
    }

    // --- Triangulation ------------------------------------------------------

    private void Triangulate()
    {
        HexMetrics.EnsureMountainField();
        _terrain.Clear();
        _rivers.Clear();
        _roads.Clear();
        _water.Clear();
        _waterShore.Clear();
        _estuaries.Clear();
        _features.Clear();
        foreach (HexCell cell in _cells)
        {
            Triangulate(cell);
        }
        _terrain.Apply();
        foreach (HexCell cell in _cells)
        {
            if (cell.IsMountainSpring) _terrain.SmoothSpringNormals(HexMetrics.Perturb(cell.Position));
        }
        _rivers.Apply();
        _roads.Apply();
        _water.Apply();
        _waterShore.Apply();
        _estuaries.Apply();
        _features.Apply();
    }

    private void Triangulate(HexCell cell)
    {
        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            Triangulate(d, cell);
        }

        LakeShapes.AddSurface(cell, _water);

        // Nothing stands on a mountain. Beyond being what a bare rock summit
        // should look like, features are placed at the cell's own elevation
        // while the peak above them is raised by MountainRise, so anything left
        // here would be buried inside the mountain.
        if (!cell.IsUnderwater && !HexMetrics.IsMountainTerrain(cell.TerrainTypeIndex))
        {
            if (!cell.HasRiver && !cell.HasRoads)
            {
                _features.AddFeature(cell, cell.Position);
            }
            if (cell.IsSpecial)
            {
                _features.AddSpecialFeature(cell, cell.Position);
            }
        }
    }

    private void Triangulate(HexDirection direction, HexCell cell)
    {
        Vector3 center = cell.Position;
        var e = new EdgeVertices(
            center + HexMetrics.GetFirstSolidCorner(direction),
            center + HexMetrics.GetSecondSolidCorner(direction));

        // A river ending in existing water marks that submerged cell with an
        // "incoming river" flag too (SetOutgoingRiver sets both ends of the
        // edge), but the cell itself is still plain sea floor with no real
        // channel. Treating it as a river cell here dipped its own edge fan to
        // StreamBedY and carved a phantom groove into the seabed, tapering to a
        // point at the cell's center. Only a dry cell has an actual streambed.
        if (cell.HasRiver && !cell.IsUnderwater)
        {
            center = HexMetrics.RiverCenter(cell);
            e.V1.Y = CornerY(cell, direction, e.V1.Y);
            e.V5.Y = CornerY(cell, direction.Next(), e.V5.Y);
            if (cell.HasRiverThroughEdge(direction))
            {
                TriangulateWithRiver(direction, cell, center, ref e);
            }
            else
            {
                TriangulateAdjacentToRiver(direction, cell, center, e);
            }
        }
        else
        {
            TriangulateWithoutRiver(direction, cell, center, e);

            if (!cell.IsUnderwater && !cell.HasRoadThroughEdge(direction))
            {
                _features.AddFeature(cell, (center + e.V1 + e.V5) * (1f / 3f));
            }
        }

        if (direction <= HexDirection.SE)
        {
            TriangulateConnection(direction, cell, e);
        }

        // A lake's water is one lattice clipped to its outline (LakeShapes), not per-hex fans.
        if (cell.IsUnderwater && !cell.IsLake)
        {
            TriangulateWater(direction, cell, center);
        }
    }

    // --- Water --------------------------------------------------------------

    private void TriangulateWater(HexDirection direction, HexCell cell, Vector3 center)
    {
        center.Y = cell.WaterSurfaceY;

        HexCell neighbor = cell.GetNeighbor(direction);
        if (neighbor != null && !neighbor.IsUnderwater)
        {
            TriangulateWaterShore(direction, cell, neighbor, center);
        }
        else
        {
            TriangulateOpenWater(direction, cell, neighbor, center);
        }
    }

    private void TriangulateOpenWater(HexDirection direction, HexCell cell, HexCell neighbor, Vector3 center)
    {
        Vector3 c1 = center + HexMetrics.GetFirstWaterCorner(direction);
        Vector3 c2 = center + HexMetrics.GetSecondWaterCorner(direction);

        _water.AddTriangle(center, c1, c2);
        var indices = new Vector3(cell.Index, cell.Index, cell.Index);
        _water.AddTriangleCellData(indices, Color1);

        if (direction <= HexDirection.SE && neighbor != null)
        {
            Vector3 bridge = HexMetrics.GetWaterBridge(direction);
            Vector3 e1 = c1 + bridge;
            Vector3 e2 = c2 + bridge;
            _water.AddQuad(c1, c2, e1, e2);
            indices.Y = neighbor.Index;
            _water.AddQuadCellData(indices, Color1, Color2);

            if (direction <= HexDirection.E)
            {
                HexCell nextNeighbor = cell.GetNeighbor(direction.Next());
                if (nextNeighbor == null || !nextNeighbor.IsUnderwater)
                {
                    return;
                }
                _water.AddTriangle(c2, e2, c2 + HexMetrics.GetWaterBridge(direction.Next()));
                indices.Z = nextNeighbor.Index;
                _water.AddTriangleCellData(indices, Color1, Color2, Color3);
            }
        }
        else if (neighbor == null)
        {
            Vector3 bridge = HexMetrics.GetWaterBridge(direction);
            Vector3 e1 = c1 + bridge;
            Vector3 e2 = c2 + bridge;
            _water.AddQuad(c1, c2, e1, e2);
            _water.AddQuadCellData(indices, Color1, Color1);

            HexCell nextNeighbor = cell.GetNeighbor(direction.Next());
            if (nextNeighbor == null || nextNeighbor.IsUnderwater)
            {
                _water.AddTriangle(c2, e2, c2 + HexMetrics.GetWaterBridge(direction.Next()));
                _water.AddTriangleCellData(indices, Color1, Color1, Color1);
            }
        }
    }

    private void TriangulateWaterShore(HexDirection direction, HexCell cell, HexCell neighbor, Vector3 center)
    {
        var e1 = new EdgeVertices(
            center + HexMetrics.GetFirstWaterCorner(direction),
            center + HexMetrics.GetSecondWaterCorner(direction));

        _water.AddTriangle(center, e1.V1, e1.V2);
        _water.AddTriangle(center, e1.V2, e1.V3);
        _water.AddTriangle(center, e1.V3, e1.V4);
        _water.AddTriangle(center, e1.V4, e1.V5);
        var indices = new Vector3(cell.Index, neighbor.Index, cell.Index);
        _water.AddTriangleCellData(indices, Color1);
        _water.AddTriangleCellData(indices, Color1);
        _water.AddTriangleCellData(indices, Color1);
        _water.AddTriangleCellData(indices, Color1);

        // Build the far edge from the neighbor's solid edge so land meets water cleanly.
        // Across the wrap seam the neighbor's raw position is a whole map away, so
        // bring it alongside before using it.
        Vector3 center2 = neighbor.Position;
        if (neighbor.ColumnIndex < cell.ColumnIndex - 1)
        {
            center2.X += HexMetrics.WrapSize * HexMetrics.InnerDiameter;
        }
        else if (neighbor.ColumnIndex > cell.ColumnIndex + 1)
        {
            center2.X -= HexMetrics.WrapSize * HexMetrics.InnerDiameter;
        }
        center2.Y = center.Y;
        // Cover the furthest warped inlet; the fragment shader cuts the strip back.
        float bank = cell.IsSwamp ? HexMetrics.SolidFactor : 0.2f;
        var e2 = new EdgeVertices(
            center2 + HexMetrics.GetSecondCorner(direction.Opposite()) * bank,
            center2 + HexMetrics.GetFirstCorner(direction.Opposite()) * bank);

        if (cell.HasRiverThroughEdge(direction))
        {
            // Must confirm an incoming river exists: at a river's *start* the
            // direction can match while the flow is actually outgoing, which
            // would reverse the estuary's animation.
            TriangulateEstuary(
                e1, e2, cell.HasIncomingRiver && cell.IncomingRiver == direction, indices);
        }
        else
        {
            _waterShore.AddQuad(e1.V1, e1.V2, e2.V1, e2.V2);
            _waterShore.AddQuad(e1.V2, e1.V3, e2.V2, e2.V3);
            _waterShore.AddQuad(e1.V3, e1.V4, e2.V3, e2.V4);
            _waterShore.AddQuad(e1.V4, e1.V5, e2.V4, e2.V5);
            _waterShore.AddQuadUV(0f, 0f, 0f, 1f);
            _waterShore.AddQuadUV(0f, 0f, 0f, 1f);
            _waterShore.AddQuadUV(0f, 0f, 0f, 1f);
            _waterShore.AddQuadUV(0f, 0f, 0f, 1f);
            _waterShore.AddQuadCellData(indices, Color1, Color2);
            _waterShore.AddQuadCellData(indices, Color1, Color2);
            _waterShore.AddQuadCellData(indices, Color1, Color2);
            _waterShore.AddQuadCellData(indices, Color1, Color2);
        }

        HexCell nextNeighbor = cell.GetNeighbor(direction.Next());
        if (nextNeighbor != null)
        {
            Vector3 center3 = nextNeighbor.Position;
            if (nextNeighbor.ColumnIndex < cell.ColumnIndex - 1)
            {
                center3.X += HexMetrics.WrapSize * HexMetrics.InnerDiameter;
            }
            else if (nextNeighbor.ColumnIndex > cell.ColumnIndex + 1)
            {
                center3.X -= HexMetrics.WrapSize * HexMetrics.InnerDiameter;
            }
            Vector3 v3 = center3 + (nextNeighbor.IsUnderwater
                ? HexMetrics.GetFirstWaterCorner(direction.Previous())
                : HexMetrics.GetFirstCorner(direction.Previous()) * bank);
            v3.Y = center.Y;
            _waterShore.AddTriangle(e1.V5, e2.V5, v3);
            _waterShore.AddTriangleUV(
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(0f, nextNeighbor.IsUnderwater ? 0f : 1f));
            indices.Z = nextNeighbor.Index;
            _waterShore.AddTriangleCellData(indices, Color1, Color2, Color3);
        }
    }

    private void TriangulateEstuary(EdgeVertices e1, EdgeVertices e2, bool incomingRiver, Vector3 indices)
    {
        e1.V1 = HexMetrics.Perturb(e1.V1);
        e1.V2 = HexMetrics.Perturb(e1.V2);
        e1.V3 = HexMetrics.Perturb(e1.V3);
        e1.V4 = HexMetrics.Perturb(e1.V4);
        e1.V5 = HexMetrics.Perturb(e1.V5);

        e2.V1 = HexMetrics.Perturb(e2.V1); e2.V1.Y += HexMetrics.MountainRise(e2.V1);
        e2.VA3 = HexMetrics.Perturb(e2.VA3); e2.VA3.Y += HexMetrics.MountainRise(e2.VA3);
        e2.V2 = HexMetrics.Perturb(e2.V2); e2.V2.Y += HexMetrics.MountainRise(e2.V2);
        e2.V3 = HexMetrics.Perturb(e2.V3); e2.V3.Y += HexMetrics.MountainRise(e2.V3);
        e2.V4 = HexMetrics.Perturb(e2.V4); e2.V4.Y += HexMetrics.MountainRise(e2.V4);
        e2.VB3 = HexMetrics.Perturb(e2.VB3); e2.VB3.Y += HexMetrics.MountainRise(e2.VB3);
        e2.V5 = HexMetrics.Perturb(e2.V5); e2.V5.Y += HexMetrics.MountainRise(e2.V5);

        _waterShore.AddQuadUnperturbed(e1.V1, e1.V2, e2.V1, e2.VA3);
        _waterShore.AddQuadUnperturbed(e1.V4, e1.V5, e2.VB3, e2.V5);
        _waterShore.AddQuadUV(0f, 0f, 0f, 1f);
        _waterShore.AddQuadUV(0f, 0f, 0f, 1f);
        _waterShore.AddQuadCellData(indices, Color1, Color2);
        _waterShore.AddQuadCellData(indices, Color1, Color2);

        _estuaries.AddQuadUnperturbed(e2.VA3, e1.V2, e2.V2, e1.V3);
        _estuaries.AddTriangleUnperturbed(e1.V3, e2.V2, e2.V4);
        _estuaries.AddQuadUnperturbed(e1.V3, e1.V4, e2.V4, e2.VB3);

        _estuaries.AddQuadUV(new Vector2(0f, 1f), new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(0f, 0f));
        _estuaries.AddTriangleUV(new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(1f, 1f));
        _estuaries.AddQuadUV(new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f));

        _estuaries.AddQuadCellData(indices, Color2, Color1, Color2, Color1);
        _estuaries.AddTriangleCellData(indices, Color1, Color2, Color2);
        _estuaries.AddQuadCellData(indices, Color1, Color1, Color2, Color2);

        if (incomingRiver)
        {
            _estuaries.AddQuadUV2(
                new Vector2(1.5f, 1f), new Vector2(0.7f, 1.15f),
                new Vector2(1f, 0.8f), new Vector2(0.5f, 1.1f));
            _estuaries.AddTriangleUV2(
                new Vector2(0.5f, 1.1f), new Vector2(1f, 0.8f), new Vector2(0f, 0.8f));
            _estuaries.AddQuadUV2(
                new Vector2(0.5f, 1.1f), new Vector2(0.3f, 1.15f),
                new Vector2(0f, 0.8f), new Vector2(-0.5f, 1f));
        }
        else
        {
            _estuaries.AddQuadUV2(
                new Vector2(-0.5f, -0.2f), new Vector2(0.3f, -0.35f),
                new Vector2(0f, 0f), new Vector2(0.5f, -0.3f));
            _estuaries.AddTriangleUV2(
                new Vector2(0.5f, -0.3f), new Vector2(0f, 0f), new Vector2(1f, 0f));
            _estuaries.AddQuadUV2(
                new Vector2(0.5f, -0.3f), new Vector2(0.7f, -0.35f),
                new Vector2(1f, 0f), new Vector2(1.5f, -0.2f));
        }
    }

    private void TriangulateWithoutRiver(HexDirection direction, HexCell cell, Vector3 center, EdgeVertices e)
    {
        // Sample the shoulder too: a single fan can miss an off-centre summit entirely.
        if (!cell.IsUnderwater && HexMetrics.IsMountainTerrain(cell.TerrainTypeIndex))
        {
            var shoulder = new EdgeVertices(center.Lerp(e.V1, 0.48f), center.Lerp(e.V5, 0.48f));
            TriangulateEdgeStrip(shoulder, Color1, cell.Index, e, Color1, cell.Index);
            TriangulateEdgeFan(center, shoulder, cell.Index);
        }
        else
        {
            TriangulateEdgeFan(center, e, cell.Index);
        }

        if (cell.HasRoads)
        {
            Vector2 interpolators = GetRoadInterpolators(direction, cell);
            TriangulateRoad(
                center,
                center.Lerp(e.V1, interpolators.X),
                center.Lerp(e.V5, interpolators.Y),
                e,
                cell.HasRoadThroughEdge(direction),
                cell.Index);
        }
    }

    private static Vector2 GetRoadInterpolators(HexDirection direction, HexCell cell)
    {
        Vector2 interpolators;
        if (cell.HasRoadThroughEdge(direction))
        {
            interpolators.X = interpolators.Y = 0.5f;
        }
        else
        {
            interpolators.X = cell.HasRoadThroughEdge(direction.Previous()) ? 0.5f : 0.25f;
            interpolators.Y = cell.HasRoadThroughEdge(direction.Next()) ? 0.5f : 0.25f;
        }
        return interpolators;
    }

    // One UV repeat from centre to centre. Keep the current moving at the
    // same speed through the solid part and the link between cells.
    private const float RiverEdgeV = HexMetrics.SolidFactor * 0.5f;

    // Bow both shared fan edges outwards to make room for the last meander.
    private static Vector3 TipBankOffset(HexDirection d) =>
        (HexMetrics.GetSecondSolidCorner(d) - HexMetrics.GetFirstSolidCorner(d)) * 0.15f;

    private void TriangulateWithRiver(HexDirection direction, HexCell cell, Vector3 center, ref EdgeVertices e)
    {
        var reach = new HexMetrics.RiverReach(cell, direction);
        e.CarveStreamBed(cell, reach.EdgeWidth);
        bool taper = cell.HasRiverBeginOrEnd;
        int steps = taper ? 15 : reach.Tight ? 6 : 4;
        float step = 1f / (taper ? steps + 1 : steps);
        float start = taper ? step : 0f;
        Vector3 bend = reach.Point(start, out Vector3 bendAcross);
        const float halfWidth = HexMetrics.ChannelHalfWidth;
        Vector3 l = bend - bendAcross * halfWidth, r = bend + bendAcross * halfWidth;
        Vector3 anchorL, anchorR;
        if (taper)
        {
            anchorL = anchorR = center;
        }
        else if (reach.Straight)
        {
            anchorL = center + HexMetrics.GetFirstSolidCorner(direction.Previous()) * 0.25f;
            anchorR = center + HexMetrics.GetSecondSolidCorner(direction.Next()) * 0.25f;
        }
        else
        {
            Vector3 inside = reach.Tight ? (reach.Right ? r : l)
                : center + HexMetrics.GetSolidEdgeMiddle(reach.Right ? direction.Next() : direction.Previous())
                    * (0.5f * HexMetrics.InnerToOuter);
            anchorL = reach.Right ? center : inside;
            anchorR = reach.Right ? inside : center;
        }

        // The adjacent dry fans own these two-segment boundaries. Only the
        // channel inside them can gain rows without splitting a shared edge.
        float surface = cell.RiverSurfaceY;
        anchorL.Y = anchorR.Y = cell.RiverBankY;
        Vector3 bankL = anchorL.Lerp(e.V1, 0.5f), bankR = anchorR.Lerp(e.V5, 0.5f);
        if (taper)
        {
            Vector3 offset = TipBankOffset(direction);
            bankL -= offset;
            bankR += offset;
        }
        l.Y = r.Y = e.V2.Y;
        Vector3 bed = bend;
        bed.Y = e.V3.Y;

        var indices = new Vector3(cell.Index, cell.Index, cell.Index);
        ColorF wet = Color1 with { A = 1f - e.Channel };
        void Bank(Vector3 a, Vector3 b, Vector3 c, ColorF wb, ColorF wc)
        {
            _terrain.AddTriangle(a, b, c);
            _terrain.AddTriangleCellData(indices, Color1, wb, wc);
        }

        bool reversed = cell.HasIncomingRiver && cell.IncomingRiver == direction;
        float seaBlend = RiverSeaBlend(cell);
        if (taper)
        {
            // Bury the narrowest row. The water disappears into the rising bed.
            bed.Y = surface + 0.06f;
            Bank(anchorL, l, bed, wet, wet);
            Bank(anchorR, bed, r, wet, wet);
        }
        // At a hairpin the two halves already share the entire inner bank.
        if (!reach.Tight || reach.Right) Bank(anchorL, bankL, l, Color1, wet);
        if (!reach.Tight || !reach.Right) Bank(anchorR, r, bankR, wet, Color1);
        Bank(bankL, e.V1, e.VA, Color1, Color1);
        Bank(bankL, e.VA, e.VA2, Color1, Color1);
        Bank(bankL, e.VA2, e.VA3, Color1, Color1);
        Bank(bankL, e.VA3, e.V2, Color1, wet);
        Bank(bankR, e.V4, e.VB3, wet, Color1);
        Bank(bankR, e.VB3, e.VB2, Color1, Color1);
        Bank(bankR, e.VB2, e.VB, Color1, Color1);
        Bank(bankR, e.VB, e.V5, Color1, Color1);

        float stepV = RiverEdgeV * step * (taper ? 4f / 3f : 1f);
        for (int i = 1; i <= steps; i++)
        {
            float t = start + i * step;
            Vector3 mid = reach.Point(t, out Vector3 side);
            Vector3 nextL = i == steps ? e.V2 : mid - side * halfWidth;
            Vector3 nextR = i == steps ? e.V4 : mid + side * halfWidth;
            nextL.Y = nextR.Y = e.V2.Y;
            if (i == steps) mid = e.V3;
            else mid.Y = taper ? Mathf.Lerp(surface + 0.06f, e.V3.Y, Mathf.SmoothStep(0f, 1f, t)) : e.V3.Y;
            Bank(bankL, nextL, l, wet, wet);
            Bank(bankR, r, nextR, wet, wet);
            _terrain.AddQuad(l, bed, nextL, mid);
            _terrain.AddQuad(bed, r, mid, nextR);
            _terrain.AddQuadCellData(indices, wet);
            _terrain.AddQuadCellData(indices, wet);
            TriangulateRiverQuad(l, r, nextL, nextR, surface, surface, RiverEdgeV - (steps - i + 1) * stepV,
                reversed, indices, seaBlend, seaBlend, length: stepV);
            (l, bed, r) = (nextL, mid, nextR);
        }
    }

    private void TriangulateAdjacentToRiver(HexDirection direction, HexCell cell, Vector3 center, EdgeVertices e)
    {
        center.Y = cell.RiverBankY;

        if (cell.HasRoads)
        {
            TriangulateRoadAdjacentToRiver(direction, cell, center, e);
        }

        if (cell.HasRiverThroughEdge(direction.Next()))
        {
            if (cell.HasRiverThroughEdge(direction.Previous()))
            {
                center += HexMetrics.GetSolidEdgeMiddle(direction) * (HexMetrics.InnerToOuter * 0.5f);
            }
            else if (cell.HasRiverThroughEdge(direction.Previous2()))
            {
                center += HexMetrics.GetFirstSolidCorner(direction) * 0.25f;
            }
        }
        else if (cell.HasRiverThroughEdge(direction.Previous()) &&
                 cell.HasRiverThroughEdge(direction.Next2()))
        {
            center += HexMetrics.GetSecondSolidCorner(direction) * 0.25f;
        }

        Vector3 left = center.Lerp(e.V1, 0.5f), right = center.Lerp(e.V5, 0.5f);
        if (cell.HasRiverBeginOrEnd)
        {
            HexDirection d = cell.RiverBeginOrEndDirection;
            if (direction == d.Next()) left += TipBankOffset(d);
            if (direction == d.Previous()) right -= TipBankOffset(d);
        }
        var m = new EdgeVertices(left, right);

        TriangulateEdgeStrip(m, Color1, cell.Index, e, Color1, cell.Index);
        TriangulateEdgeFan(center, m, cell.Index);

        if (!cell.IsUnderwater && !cell.HasRoadThroughEdge(direction))
        {
            _features.AddFeature(cell, (center + e.V1 + e.V5) * (1f / 3f));
        }
    }

    private void TriangulateRoadAdjacentToRiver(HexDirection direction, HexCell cell, Vector3 center, EdgeVertices e)
    {
        bool hasRoadThroughEdge = cell.HasRoadThroughEdge(direction);
        bool previousHasRiver = cell.HasRiverThroughEdge(direction.Previous());
        bool nextHasRiver = cell.HasRiverThroughEdge(direction.Next());
        Vector2 interpolators = GetRoadInterpolators(direction, cell);
        Vector3 roadCenter = center;

        if (cell.HasRiverBeginOrEnd)
        {
            // The fan centre is already behind the spring.
            TriangulateRoad(center, center.Lerp(e.V1, interpolators.X), center.Lerp(e.V5, interpolators.Y),
                e, hasRoadThroughEdge, cell.Index);
            return;
        }
        else if (cell.IncomingRiver == cell.OutgoingRiver.Opposite())
        {
            // Straight river splits the cell; shove roads to one side and prune isolated bits.
            Vector3 corner;
            if (previousHasRiver)
            {
                if (!hasRoadThroughEdge && !cell.HasRoadThroughEdge(direction.Next()))
                {
                    return;
                }
                corner = HexMetrics.GetSecondSolidCorner(direction);
            }
            else
            {
                if (!hasRoadThroughEdge && !cell.HasRoadThroughEdge(direction.Previous()))
                {
                    return;
                }
                corner = HexMetrics.GetFirstSolidCorner(direction);
            }
            roadCenter += corner * 0.5f;
            if (cell.IncomingRiver == direction.Next() &&
                (cell.HasRoadThroughEdge(direction.Next2()) || cell.HasRoadThroughEdge(direction.Opposite())))
            {
                _features.AddBridge(roadCenter, center - corner * 0.5f);
            }
            center += corner * 0.25f;
        }
        else if (cell.IncomingRiver == cell.OutgoingRiver.Previous())
        {
            roadCenter -= HexMetrics.GetSecondCorner(cell.IncomingRiver) * 0.2f;
        }
        else if (cell.IncomingRiver == cell.OutgoingRiver.Next())
        {
            roadCenter -= HexMetrics.GetFirstCorner(cell.IncomingRiver) * 0.2f;
        }
        else if (previousHasRiver && nextHasRiver)
        {
            // Inside of a curve.
            if (!hasRoadThroughEdge)
            {
                return;
            }
            Vector3 offset = HexMetrics.GetSolidEdgeMiddle(direction) * HexMetrics.InnerToOuter;
            roadCenter += offset * 0.7f;
            center += offset * 0.5f;
        }
        else
        {
            // Outside of a curve.
            HexDirection middle;
            if (previousHasRiver)
            {
                middle = direction.Next();
            }
            else if (nextHasRiver)
            {
                middle = direction.Previous();
            }
            else
            {
                middle = direction;
            }
            if (!cell.HasRoadThroughEdge(middle) &&
                !cell.HasRoadThroughEdge(middle.Previous()) &&
                !cell.HasRoadThroughEdge(middle.Next()))
            {
                return;
            }
            Vector3 offset = HexMetrics.GetSolidEdgeMiddle(middle);
            roadCenter += offset * 0.25f;
            if (direction == middle && cell.HasRoadThroughEdge(direction.Opposite()))
            {
                _features.AddBridge(roadCenter, center - offset * (HexMetrics.InnerToOuter * 0.7f));
            }
        }

        Vector3 mL = roadCenter.Lerp(e.V1, interpolators.X);
        Vector3 mR = roadCenter.Lerp(e.V5, interpolators.Y);
        TriangulateRoad(roadCenter, mL, mR, e, hasRoadThroughEdge, cell.Index);

        if (previousHasRiver)
        {
            TriangulateRoadEdge(roadCenter, center, mL, cell.Index);
        }
        if (nextHasRiver)
        {
            TriangulateRoadEdge(roadCenter, mR, center, cell.Index);
        }
    }

    private static float CornerY(HexCell cell, HexDirection second, float baseY)
    {
        if (cell.HasRiver && !cell.IsUnderwater &&
            cell.HasRiverThroughEdge(second) && cell.HasRiverThroughEdge(second.Previous()))
        {
            return Mathf.Min(baseY, cell.RiverSurfaceY + 0.35f);
        }
        return baseY;
    }

    private void TriangulateConnection(HexDirection direction, HexCell cell, EdgeVertices e1)
    {
        HexCell neighbor = cell.GetNeighbor(direction);
        if (neighbor == null)
        {
            return;
        }

        // A tight bend lowers one corner here. Don't interpolate that drop
        // into the opposite fan, especially across an uncarved lake floor.
        Vector3 bridge = HexMetrics.GetBridge(direction);
        Vector3 first = e1.V1 + bridge, last = e1.V5 + bridge;
        first.Y = last.Y = neighbor.Position.Y;
        var e2 = new EdgeVertices(first, last);
        e2.V1.Y = CornerY(neighbor, direction.Opposite().Next(), neighbor.Position.Y);
        e2.V5.Y = CornerY(neighbor, direction.Opposite(), neighbor.Position.Y);

        bool hasRiver = cell.HasRiverThroughEdge(direction);
        bool hasRoad = cell.HasRoadThroughEdge(direction);

        if (hasRiver)
        {
            // Only carve a stream-bed groove into the shared terrain edge when
            // the neighbor genuinely continues the channel. An underwater
            // neighbor has no channel of its own -- neighbor.StreamBedY is just
            // its (irrelevant) elevation formula -- so applying it here dug an
            // artificial trench into the sea floor right where a river reaches
            // the coast, visible through the transparent water.
            if (!neighbor.IsUnderwater)
            {
                var reach = new HexMetrics.RiverReach(neighbor, direction.Opposite());
                e2.CarveStreamBed(neighbor, reach.EdgeWidth);
            }
            var riverIndices = new Vector3(cell.Index, neighbor.Index, cell.Index);

            if (!cell.IsUnderwater)
            {
                if (!neighbor.IsUnderwater && cell.Elevation == neighbor.Elevation)
                {
                    // Like the ground underneath, a level link has no terrace rows.
                    TriangulateRiverQuad(e1.V2, e1.V4, e2.V2, e2.V4, cell.RiverSurfaceY, neighbor.RiverSurfaceY,
                        RiverEdgeV, cell.HasIncomingRiver && cell.IncomingRiver == direction,
                        riverIndices, RiverSeaBlend(cell), RiverSeaBlend(neighbor));
                }
                else if (!neighbor.IsUnderwater)
                {
                    TriangulateRiverSlope(
                        e1.V2, e1.V4, e2.V2, e2.V4,
                        cell.RiverSurfaceY, neighbor.RiverSurfaceY,
                        cell.HasIncomingRiver && cell.IncomingRiver == direction,
                        riverIndices, RiverSeaBlend(cell), RiverSeaBlend(neighbor));
                }
                else if (cell.Elevation > neighbor.WaterLevel)
                {
                    TriangulateWaterfallInWater(
                        e1.V2, e1.V4, e2.V2, e2.V4,
                        cell.RiverSurfaceY, neighbor.RiverSurfaceY, neighbor.WaterSurfaceY,
                        riverIndices, RiverSeaBlend(cell));
                }
                else
                {
                    // The river's own bank sits at or below the lake it is
                    // joining. Ramp from the river's height up to the lake's
                    // surface across this quad instead of snapping straight to
                    // it, or the join shows as a hard step against the cell's
                    // interior river mesh, which still sits at cell.RiverSurfaceY.
                    // The far end fades out (mouth fade 1) because this quad
                    // reaches past the lake's own water edge onto open water.
                    TriangulateRiverQuad(
                        e1.V2, e1.V4, e2.V2, e2.V4,
                        cell.RiverSurfaceY, neighbor.WaterSurfaceY, RiverEdgeV,
                        cell.HasIncomingRiver && cell.IncomingRiver == direction,
                        riverIndices, RiverSeaBlend(cell), 1f, mouth: true);
                }
            }
            else if (!neighbor.IsUnderwater && neighbor.Elevation > cell.WaterLevel)
            {
                TriangulateWaterfallInWater(
                    e2.V4, e2.V2, e1.V4, e1.V2,
                    neighbor.RiverSurfaceY, cell.RiverSurfaceY, cell.WaterSurfaceY,
                    riverIndices, RiverSeaBlend(neighbor));
            }
            else if (!neighbor.IsUnderwater)
            {
                TriangulateRiverQuad(
                    e2.V4, e2.V2, e1.V4, e1.V2,
                    neighbor.RiverSurfaceY, cell.WaterSurfaceY, RiverEdgeV,
                    neighbor.HasIncomingRiver && neighbor.IncomingRiver == direction.Opposite(),
                    new Vector3(neighbor.Index, cell.Index, neighbor.Index), RiverSeaBlend(neighbor), 1f, mouth: true);
            }
        }

        if (cell.GetEdgeType(direction) == HexEdgeType.Slope)
        {
            TriangulateEdgeTerraces(e1, cell, e2, neighbor, hasRoad);
        }
        else
        {
            TriangulateEdgeStrip(
                e1, Color1, cell.Index,
                e2, Color2, neighbor.Index, hasRoad);
        }

        _features.AddWall(e1, cell, e2, neighbor, hasRiver, hasRoad);

        HexCell nextNeighbor = cell.GetNeighbor(direction.Next());
        if (direction <= HexDirection.E && nextNeighbor != null)
        {
            Vector3 v5 = e1.V5 + HexMetrics.GetBridge(direction.Next());
            v5.Y = CornerY(nextNeighbor, direction.Next().Opposite().Next(), nextNeighbor.Position.Y);

            if (cell.Elevation <= neighbor.Elevation)
            {
                if (cell.Elevation <= nextNeighbor.Elevation)
                {
                    TriangulateCorner(e1.V5, cell, e2.V5, neighbor, v5, nextNeighbor);
                }
                else
                {
                    TriangulateCorner(v5, nextNeighbor, e1.V5, cell, e2.V5, neighbor);
                }
            }
            else if (neighbor.Elevation <= nextNeighbor.Elevation)
            {
                TriangulateCorner(e2.V5, neighbor, v5, nextNeighbor, e1.V5, cell);
            }
            else
            {
                TriangulateCorner(v5, nextNeighbor, e1.V5, cell, e2.V5, neighbor);
            }
        }
    }

    private void TriangulateEdgeTerraces(
        EdgeVertices begin, HexCell beginCell, EdgeVertices end, HexCell endCell, bool hasRoad)
    {
        EdgeVertices e2 = EdgeVertices.TerraceLerp(begin, end, 1);
        ColorF c2 = HexMetrics.TerraceLerp(Color1, Color2, 1);
        float i1 = beginCell.Index;
        float i2 = endCell.Index;

        TriangulateEdgeStrip(begin, Color1, i1, e2, c2, i2, hasRoad);

        for (int i = 2; i < HexMetrics.TerraceSteps; i++)
        {
            EdgeVertices e1 = e2;
            ColorF c1 = c2;
            e2 = EdgeVertices.TerraceLerp(begin, end, i);
            c2 = HexMetrics.TerraceLerp(Color1, Color2, i);
            TriangulateEdgeStrip(e1, c1, i1, e2, c2, i2, hasRoad);
        }

        TriangulateEdgeStrip(e2, c2, i1, end, Color2, i2, hasRoad);
    }

    private void TriangulateCorner(
        Vector3 bottom, HexCell bottomCell,
        Vector3 left, HexCell leftCell,
        Vector3 right, HexCell rightCell)
    {
        // GetEdgeType never returns Cliff (every elevation difference is a
        // Slope), which collapses the tutorial's seven-way corner dispatch to
        // three reachable cases. The begin cell of the fan must sit across
        // from the one Flat edge when there is one, so the fan's stepped rows
        // run parallel to it.
        HexEdgeType leftEdgeType = bottomCell.GetEdgeType(leftCell);
        HexEdgeType rightEdgeType = bottomCell.GetEdgeType(rightCell);

        if (leftEdgeType == HexEdgeType.Slope)
        {
            if (rightEdgeType == HexEdgeType.Slope)
            {
                TriangulateCornerTerraces(bottom, bottomCell, left, leftCell, right, rightCell);
            }
            else
            {
                // Right edge is Flat (bottom == right); terrace from the left.
                TriangulateCornerTerraces(left, leftCell, right, rightCell, bottom, bottomCell);
            }
        }
        else if (rightEdgeType == HexEdgeType.Slope)
        {
            // Left edge is Flat (bottom == left); terrace from the right.
            TriangulateCornerTerraces(right, rightCell, bottom, bottomCell, left, leftCell);
        }
        else
        {
            // Both edges Flat means all three cells are level -- the
            // left<->right edge cannot be a Slope on its own.
            _terrain.AddTriangle(bottom, left, right);
            var indices = new Vector3(bottomCell.Index, leftCell.Index, rightCell.Index);
            _terrain.AddTriangleCellData(indices, Color1, Color2, Color3);
        }

        _features.AddWall(bottom, bottomCell, left, leftCell, right, rightCell);
    }

    private void TriangulateCornerTerraces(
        Vector3 begin, HexCell beginCell,
        Vector3 left, HexCell leftCell,
        Vector3 right, HexCell rightCell)
    {
        Vector3 v3 = HexMetrics.TerraceLerp(begin, left, 1);
        Vector3 v4 = HexMetrics.TerraceLerp(begin, right, 1);
        ColorF c3 = HexMetrics.TerraceLerp(Color1, Color2, 1);
        ColorF c4 = HexMetrics.TerraceLerp(Color1, Color3, 1);
        var indices = new Vector3(beginCell.Index, leftCell.Index, rightCell.Index);

        _terrain.AddTriangle(begin, v3, v4);
        _terrain.AddTriangleCellData(indices, Color1, c3, c4);

        for (int i = 2; i < HexMetrics.TerraceSteps; i++)
        {
            Vector3 v1 = v3;
            Vector3 v2 = v4;
            ColorF c1 = c3;
            ColorF c2 = c4;
            v3 = HexMetrics.TerraceLerp(begin, left, i);
            v4 = HexMetrics.TerraceLerp(begin, right, i);
            c3 = HexMetrics.TerraceLerp(Color1, Color2, i);
            c4 = HexMetrics.TerraceLerp(Color1, Color3, i);
            _terrain.AddQuad(v1, v2, v3, v4);
            _terrain.AddQuadCellData(indices, c1, c2, c3, c4);
        }

        // Close the fan against the far (left<->right) edge. Since GetEdgeType
        // no longer distinguishes Cliff from Slope, "both Slope" no longer
        // implies leftCell.Elevation == rightCell.Elevation -- that edge can
        // itself be a 9-step terrace, exactly the one HexGridChunk builds
        // separately for the shared leftCell/rightCell connection. Left as a
        // single straight quad, its far side would still only touch that
        // connection's tip at its two endpoints, while the connection's own
        // triangulation subdivides that same tip into a 10-point staircase --
        // the classic coastal/mountain-foot gap. Match it: subdivide the fan's
        // last row the same way, so every point on this edge lands exactly on
        // the neighbouring triangulation's own vertices instead of merely
        // sharing the two corners with it.
        if (leftCell.Elevation != rightCell.Elevation)
        {
            // Only the outer edge may be subdivided. The inner edge v3->v4 is
            // shared with the fan row above, which spans it in one segment, and
            // Perturb is a non-linear function of XZ: Perturb(lerp(v3, v4, t))
            // does not lie on the line between Perturb(v3) and Perturb(v4), so
            // splitting it here would just trade the outer crack for a thinner
            // inner one. Close the strip as two triangle fans that meet on a
            // single spanning triangle, which keeps v3->v4 whole.
            // Winding matches the canonical corner triangle (bottom, left,
            // right): apex first, then the leftward far vertex, then the
            // rightward one. Get this wrong and the triangles face down --
            // back-face culling then hides them, which reads as exactly the
            // hole this code exists to close.
            int mid = HexMetrics.TerraceSteps / 2;
            Vector3 qMid = HexMetrics.TerraceLerp(left, right, mid);
            ColorF cqMid = HexMetrics.TerraceLerp(Color2, Color3, mid);

            _terrain.AddTriangle(v3, qMid, v4);
            _terrain.AddTriangleCellData(indices, c3, cqMid, c4);

            for (int step = 0; step < HexMetrics.TerraceSteps; step++)
            {
                Vector3 qa = HexMetrics.TerraceLerp(left, right, step);
                Vector3 qb = HexMetrics.TerraceLerp(left, right, step + 1);
                ColorF cqa = HexMetrics.TerraceLerp(Color2, Color3, step);
                ColorF cqb = HexMetrics.TerraceLerp(Color2, Color3, step + 1);
                if (step < mid)
                {
                    _terrain.AddTriangle(v3, qa, qb);
                    _terrain.AddTriangleCellData(indices, c3, cqa, cqb);
                }
                else
                {
                    _terrain.AddTriangle(v4, qa, qb);
                    _terrain.AddTriangleCellData(indices, c4, cqa, cqb);
                }
            }
        }
        else
        {
            _terrain.AddQuad(v3, v4, left, right);
            _terrain.AddQuadCellData(indices, c3, c4, Color2, Color3);
        }
    }

    private void TriangulateEdgeFan(Vector3 center, EdgeVertices edge, float index)
    {
        _terrain.AddTriangle(center, edge.V1, edge.VA);
        _terrain.AddTriangle(center, edge.VA, edge.VA2);
        _terrain.AddTriangle(center, edge.VA2, edge.VA3);
        _terrain.AddTriangle(center, edge.VA3, edge.V2);
        _terrain.AddTriangle(center, edge.V2, edge.V3);
        _terrain.AddTriangle(center, edge.V3, edge.V4);
        _terrain.AddTriangle(center, edge.V4, edge.VB3);
        _terrain.AddTriangle(center, edge.VB3, edge.VB2);
        _terrain.AddTriangle(center, edge.VB2, edge.VB);
        _terrain.AddTriangle(center, edge.VB, edge.V5);

        var indices = new Vector3(index, index, index);
        ColorF wet = Color1 with { A = 1f - edge.Channel };
        for (int i = 0; i < 10; i++)
        {
            _terrain.AddTriangleCellData(indices, Color1,
                i is >= 4 and <= 6 ? wet : Color1, i is >= 3 and <= 5 ? wet : Color1);
        }
    }

    private void TriangulateEdgeStrip(
        EdgeVertices e1, ColorF w1, float index1,
        EdgeVertices e2, ColorF w2, float index2, bool hasRoad = false)
    {
        _terrain.AddQuad(e1.V1, e1.VA, e2.V1, e2.VA);
        _terrain.AddQuad(e1.VA, e1.VA2, e2.VA, e2.VA2);
        _terrain.AddQuad(e1.VA2, e1.VA3, e2.VA2, e2.VA3);
        _terrain.AddQuad(e1.VA3, e1.V2, e2.VA3, e2.V2);
        _terrain.AddQuad(e1.V2, e1.V3, e2.V2, e2.V3);
        _terrain.AddQuad(e1.V3, e1.V4, e2.V3, e2.V4);
        _terrain.AddQuad(e1.V4, e1.VB3, e2.V4, e2.VB3);
        _terrain.AddQuad(e1.VB3, e1.VB2, e2.VB3, e2.VB2);
        _terrain.AddQuad(e1.VB2, e1.VB, e2.VB2, e2.VB);
        _terrain.AddQuad(e1.VB, e1.V5, e2.VB, e2.V5);

        var indices = new Vector3(index1, index2, index1);
        ColorF wet1 = w1 with { A = 1f - e1.Channel }, wet2 = w2 with { A = 1f - e2.Channel };
        for (int i = 0; i < 10; i++)
        {
            // Only V2, V3 and V4 carry the wet-bank mask.
            bool left = i is >= 4 and <= 6, right = i is >= 3 and <= 5;
            _terrain.AddQuadCellData(indices, left ? wet1 : w1, right ? wet1 : w1,
                left ? wet2 : w2, right ? wet2 : w2);
        }

        if (hasRoad)
        {
            TriangulateRoadSegment(e1.V2, e1.V3, e1.V4, e2.V2, e2.V3, e2.V4, w1, w2, indices);
        }
    }

    // --- Roads --------------------------------------------------------------

    private void TriangulateRoadSegment(
        Vector3 v1, Vector3 v2, Vector3 v3,
        Vector3 v4, Vector3 v5, Vector3 v6,
        ColorF w1, ColorF w2, Vector3 indices)
    {
        _roads.AddQuad(v1, v2, v4, v5);
        _roads.AddQuad(v2, v3, v5, v6);
        _roads.AddQuadUV(0f, 1f, 0f, 0f);
        _roads.AddQuadUV(1f, 0f, 0f, 0f);
        _roads.AddQuadCellData(indices, w1, w2);
        _roads.AddQuadCellData(indices, w1, w2);
    }

    private void TriangulateRoad(
        Vector3 center, Vector3 mL, Vector3 mR, EdgeVertices e, bool hasRoadThroughCellEdge, float index)
    {
        if (hasRoadThroughCellEdge)
        {
            var indices = new Vector3(index, index, index);
            Vector3 mC = mL.Lerp(mR, 0.5f);
            TriangulateRoadSegment(mL, mC, mR, e.V2, e.V3, e.V4, Color1, Color1, indices);
            _roads.AddTriangle(center, mL, mC);
            _roads.AddTriangle(center, mC, mR);
            _roads.AddTriangleUV(new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(1f, 0f));
            _roads.AddTriangleUV(new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(0f, 0f));
            _roads.AddTriangleCellData(indices, Color1);
            _roads.AddTriangleCellData(indices, Color1);
        }
        else
        {
            TriangulateRoadEdge(center, mL, mR, index);
        }
    }

    private void TriangulateRoadEdge(Vector3 center, Vector3 mL, Vector3 mR, float index)
    {
        _roads.AddTriangle(center, mL, mR);
        _roads.AddTriangleUV(new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f));
        var indices = new Vector3(index, index, index);
        _roads.AddTriangleCellData(indices, Color1);
    }

    // --- River water --------------------------------------------------------

    /// <summary>
    /// How far a waterfall's plume spreads across the surface it lands on, in
    /// world units. Long enough to disperse rather than stop dead, short enough
    /// to stay a plume rather than a slick.
    /// </summary>
    private const float MouthSpread = 2.5f;

    /// <summary>
    /// 1 right where a river is about to meet standing water (sea, lake, or a
    /// waterfall dropping into one), fading to 0 a few cells upstream. Lets the
    /// river shader blend its freshwater palette into the sea's own colours as
    /// it nears the coast, instead of cutting from one look to the other right
    /// at the mouth.
    /// </summary>
    private static float RiverSeaBlend(HexCell cell, int maxSteps = 4)
    {
        HexCell current = cell;
        for (int step = 0; step <= maxSteps; step++)
        {
            if (!current.HasOutgoingRiver)
            {
                return 0f;
            }
            HexCell next = current.GetNeighbor(current.OutgoingRiver);
            if (next == null)
            {
                return 0f;
            }
            if (next.IsUnderwater)
            {
                return 1f - step / (float)maxSteps;
            }
            current = next;
        }
        return 0f;
    }

    /// <summary>
    /// A mouth fades out over standing water to hide its last straight edge.
    /// </summary>
    private void TriangulateRiverQuad(
        Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4,
        float y1, float y2, float v, bool reversed, Vector3 indices,
        float seaBlend1, float seaBlend2, bool mouth = false, float length = HexMetrics.BlendFactor)
    {
        v1.Y = v2.Y = y1;
        v3.Y = v4.Y = y2;
        _rivers.AddQuad(v1, v2, v3, v4);
        if (reversed)
        {
            _rivers.AddQuadUV(1f, 0f, -v, -v - length);
        }
        else
        {
            _rivers.AddQuadUV(0f, 1f, v, v + length);
        }
        _rivers.AddQuadCellData(indices, Color1, Color2);
        var start = new Vector2(seaBlend1, 0f);
        var end = new Vector2(seaBlend2, mouth ? 1f : 0f);
        _rivers.AddQuadUV2(start, start, end, end);
    }

    /// <summary>Sample the same rows and height curve as the banks.</summary>
    private void TriangulateRiverSlope(
        Vector3 a1, Vector3 a2, Vector3 b1, Vector3 b2,
        float y1, float y2, bool reversed, Vector3 indices,
        float seaBlend1, float seaBlend2)
    {
        a1.Y = a2.Y = y1;
        b1.Y = b2.Y = y2;
        Vector3 p1 = a1;
        Vector3 p2 = a2;
        float ph = 0f;
        for (int i = 1; i <= HexMetrics.TerraceSteps; i++)
        {
            Vector3 q1 = HexMetrics.TerraceLerp(a1, b1, i);
            Vector3 q2 = HexMetrics.TerraceLerp(a2, b2, i);
            float h = i * HexMetrics.HorizontalTerraceStepSize;
            _rivers.AddQuad(p1, p2, q1, q2);
            float v = RiverEdgeV + HexMetrics.BlendFactor * ph;
            float nextV = RiverEdgeV + HexMetrics.BlendFactor * h;
            if (reversed) _rivers.AddQuadUV(1f, 0f, -v, -nextV);
            else _rivers.AddQuadUV(0f, 1f, v, nextV);
            _rivers.AddQuadCellData(indices, Color1.Lerp(Color2, ph), Color1.Lerp(Color2, h));
            float pb = Mathf.Lerp(seaBlend1, seaBlend2, ph);
            float qb = Mathf.Lerp(seaBlend1, seaBlend2, h);
            _rivers.AddQuadUV2(
                new Vector2(pb, 0f), new Vector2(pb, 0f),
                new Vector2(qb, 0f), new Vector2(qb, 0f));
            p1 = q1;
            p2 = q2;
            ph = h;
        }
    }

    private void TriangulateWaterfallInWater(
        Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4,
        float y1, float y2, float waterY, Vector3 indices, float seaBlend1)
    {
        v1.Y = v2.Y = y1;
        v3.Y = v4.Y = y2;
        v1 = HexMetrics.Perturb(v1);
        v2 = HexMetrics.Perturb(v2);
        v3 = HexMetrics.Perturb(v3);
        v4 = HexMetrics.Perturb(v4);
        v1.Y += HexMetrics.GroundRelief(v1);
        v2.Y += HexMetrics.GroundRelief(v2);
        v3 = v3.Lerp(v1, (waterY - y2) / (v1.Y - y2));
        v4 = v4.Lerp(v2, (waterY - y2) / (v2.Y - y2));
        _rivers.AddQuadUnperturbed(v1, v2, v3, v4);
        _rivers.AddQuadUV(0f, 1f, 0.8f, 1f);
        _rivers.AddQuadCellData(indices, Color1, Color2);
        // The sheet is already at the coast by definition, so its foot always
        // reads as sea water; only the top, back toward the source cell, fades
        // toward the river's own colour.
        _rivers.AddQuadUV2(
            new Vector2(seaBlend1, 0f), new Vector2(seaBlend1, 0f),
            new Vector2(1f, 0f), new Vector2(1f, 0f));

        // Carry the falling water onto the receiving surface, fading out as it
        // goes. This both hides the crack where two separately perturbed meshes
        // meet and lets the plume disperse into the water instead of ending on a
        // straight edge.
        Vector3 flow = v3 - v1;
        flow.Y = 0f;
        flow = flow.Normalized() * MouthSpread;
        Vector3 end1 = v3 + flow;
        Vector3 end2 = v4 + flow;
        _rivers.AddQuadUnperturbed(v3, v4, end1, end2);
        _rivers.AddQuadUV(0f, 1f, 1f, 1.2f);
        _rivers.AddQuadCellData(indices, Color1, Color2);
        _rivers.AddQuadUV2(
            new Vector2(1f, 0f), new Vector2(1f, 0f),
            new Vector2(1f, 1f), new Vector2(1f, 1f));
    }

}
