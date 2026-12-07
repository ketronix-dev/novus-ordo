using Godot;

namespace NovusOrdo;

/// <summary>
/// A fixed-size block of cells. Owns a terrain mesh and a river-water mesh, and
/// performs all triangulation. Changes mark the chunk dirty and it re-builds
/// once per frame.
/// </summary>
public partial class HexGridChunk : Node3D
{
    private HexCell[] _cells;
    private HexMesh _terrain;
    private HexMesh _rivers;
    private HexMesh _roads;
    private HexMesh _water;
    private HexMesh _waterShore;
    private HexMesh _estuaries;
    private HexFeatureManager _features;
    private bool _dirty;

    // Splat-map colors: each channel weights one of the three blended textures.
    private static readonly Color Color1 = new(1f, 0f, 0f);
    private static readonly Color Color2 = new(0f, 1f, 0f);
    private static readonly Color Color3 = new(0f, 0f, 1f);

    private static ShaderMaterial _terrainMaterial;
    private static ShaderMaterial _riverMaterial;
    private static ShaderMaterial _roadMaterial;
    private static ShaderMaterial _waterMaterial;
    private static ShaderMaterial _waterShoreMaterial;
    private static ShaderMaterial _estuaryMaterial;

    // The shared per-cell data texture (terrain type + visibility), published by
    // HexCellShaderData. Stored statically so materials created later can pick it up.
    private static Texture2D _cellDataTexture;
    private static Vector4 _cellDataTexel;
    private static bool _editMode;

    /// <summary>Publish the cell-data texture to every terrain/water material.</summary>
    public static void SetCellData(Texture2D texture, Vector4 texel)
    {
        _cellDataTexture = texture;
        _cellDataTexel = texel;
        ApplyCellDataToMaterials();
    }

    /// <summary>
    /// While editing, shaders ignore visibility/exploration so the whole map is
    /// visible. Godot has no global shader keywords, so this is a uniform pushed
    /// to every material.
    /// </summary>
    public static void SetEditMode(bool editMode)
    {
        _editMode = editMode;
        ApplyEditModeToMaterials();
    }

    private static void ApplyEditModeToMaterials()
    {
        foreach (ShaderMaterial m in new[]
        {
            _terrainMaterial, _riverMaterial, _roadMaterial,
            _waterMaterial, _waterShoreMaterial, _estuaryMaterial,
        })
        {
            m?.SetShaderParameter("hex_map_edit_mode", _editMode);
        }
        HexFeatureManager.SetEditMode(_editMode);
    }

    private static void ApplyCellDataToMaterials()
    {
        if (_cellDataTexture == null)
        {
            return;
        }
        foreach (ShaderMaterial m in new[]
        {
            _terrainMaterial, _riverMaterial, _roadMaterial,
            _waterMaterial, _waterShoreMaterial, _estuaryMaterial,
        })
        {
            if (m != null)
            {
                m.SetShaderParameter("hex_cell_data", _cellDataTexture);
                m.SetShaderParameter("hex_cell_data_texel_size", _cellDataTexel);
            }
        }
        HexFeatureManager.SetCellData(_cellDataTexture, _cellDataTexel);
    }

    public override void _Ready()
    {
        _cells = new HexCell[HexMetrics.ChunkSizeX * HexMetrics.ChunkSizeZ];

        EnsureMaterials();

        _terrain = new HexMesh
        {
            UseCollider = true, UseCellData = true, SmoothNormals = true, ApplyMountainRise = true,
            ApplyGroundRelief = true,
        };
        AddChild(_terrain);
        _terrain.MaterialOverride = _terrainMaterial;

        _rivers = new HexMesh
        {
            UseCollider = false, UseCellData = true, UseUv = true, UseUv2 = true,
            ApplyMountainRise = true, ApplyGroundRelief = true,
        };
        AddChild(_rivers);
        _rivers.MaterialOverride = _riverMaterial;

        _roads = new HexMesh
        {
            UseCollider = false, UseCellData = true, UseUv = true, ApplyMountainRise = true,
            ApplyGroundRelief = true,
        };
        AddChild(_roads);
        _roads.MaterialOverride = _roadMaterial;

        _water = new HexMesh { UseCollider = false, UseCellData = true, UseUv = false };
        AddChild(_water);
        _water.MaterialOverride = _waterMaterial;

        _waterShore = new HexMesh { UseCollider = false, UseCellData = true, UseUv = true };
        AddChild(_waterShore);
        _waterShore.MaterialOverride = _waterShoreMaterial;

        _estuaries = new HexMesh { UseCollider = false, UseCellData = true, UseUv = true, UseUv2 = true };
        AddChild(_estuaries);
        _estuaries.MaterialOverride = _estuaryMaterial;

        _features = new HexFeatureManager();
        AddChild(_features);

        SetProcess(false);
    }

    private static void EnsureMaterials()
    {
        if (_terrainMaterial == null)
        {
            _terrainMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/Terrain.gdshader") };
            _terrainMaterial.SetShaderParameter("terrain_textures", HexMetrics.GetTerrainTextures());
            _terrainMaterial.SetShaderParameter("grid_tex", GD.Load<Texture2D>("res://textures/grid.png"));
        }

        if (_riverMaterial == null)
        {
            var shader = GD.Load<Shader>("res://shaders/River.gdshader");
            _riverMaterial = new ShaderMaterial { Shader = shader };
            _riverMaterial.SetShaderParameter("noise_tex", HexMetrics.GetNoiseTexture());
            _riverMaterial.SetShaderParameter("water_color", new Color(0.1f, 0.4f, 0.9f, 0.55f));
        }

        if (_roadMaterial == null)
        {
            var shader = GD.Load<Shader>("res://shaders/Road.gdshader");
            _roadMaterial = new ShaderMaterial { Shader = shader, RenderPriority = 1 };
            _roadMaterial.SetShaderParameter("noise_tex", HexMetrics.GetNoiseTexture());
            _roadMaterial.SetShaderParameter("road_color", new Color(0.42f, 0.3f, 0.22f, 1f));
        }

        Texture2D noise = HexMetrics.GetNoiseTexture();
        var waterColor = new Color(0.12f, 0.52f, 0.60f, 1.0f);

        if (_waterMaterial == null)
        {
            _waterMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/Water.gdshader") };
            _waterMaterial.SetShaderParameter("noise_tex", noise);
            _waterMaterial.SetShaderParameter("water_color", waterColor);
        }

        if (_waterShoreMaterial == null)
        {
            _waterShoreMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/WaterShore.gdshader") };
            _waterShoreMaterial.SetShaderParameter("noise_tex", noise);
            _waterShoreMaterial.SetShaderParameter("water_color", waterColor);
        }

        if (_estuaryMaterial == null)
        {
            _estuaryMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/Estuary.gdshader") };
            _estuaryMaterial.SetShaderParameter("noise_tex", noise);
            _estuaryMaterial.SetShaderParameter("water_color", waterColor);
        }

        // Rivers should draw on top of the water surface (for waterfalls).
        _riverMaterial.RenderPriority = 2;

        // Materials may be created after the cell-data texture / edit mode was set.
        ApplyCellDataToMaterials();
        ApplyEditModeToMaterials();

        // Unexplored terrain emits the viewport's clear color so it blends into
        // the background instead of reading as black terrain.
        Color background = RenderingServer.GetDefaultClearColor();
        _terrainMaterial.SetShaderParameter("background_color", background);
        HexFeatureManager.SetBackgroundColor(background);
    }

    /// <summary>Toggle the terrain shader's raw-data debug view.</summary>
    public static void SetShowMapData(bool show)
    {
        _terrainMaterial?.SetShaderParameter("show_map_data", show);
    }

    public static void SetShowGrid(bool show)
    {
        _terrainMaterial?.SetShaderParameter("show_grid", show);
    }

    public void AddCell(int index, HexCell cell)
    {
        _cells[index] = cell;
        cell.Chunk = this;
        AddChild(cell);
    }

    public void Refresh()
    {
        _dirty = true;
        // Any cell edit can move a mountain, a river or a coastline, all of
        // which feed the mountain height field. Marking it stale is a single
        // bool; the rebuild happens once, on the first chunk to triangulate.
        HexMetrics.InvalidateMountainField();
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        if (_dirty)
        {
            Triangulate();
            _dirty = false;
        }
        SetProcess(false);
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
            e.V1.Y = CornerY(cell, direction, e.V1.Y);
            e.V5.Y = CornerY(cell, direction.Next(), e.V5.Y);
            if (cell.HasRiverThroughEdge(direction))
            {
                e.CarveStreamBed(cell.StreamBedY, cell.RiverSurfaceY);
                if (cell.HasRiverBeginOrEnd)
                {
                    TriangulateWithRiverBeginOrEnd(direction, cell, center, e);
                }
                else
                {
                    TriangulateWithRiver(direction, cell, center, e);
                }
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

        if (cell.IsUnderwater)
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
        var e2 = new EdgeVertices(
            center2 + HexMetrics.GetSecondSolidCorner(direction.Opposite()),
            center2 + HexMetrics.GetFirstSolidCorner(direction.Opposite()));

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
                : HexMetrics.GetFirstSolidCorner(direction.Previous()));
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
        TriangulateEdgeFan(center, e, cell.Index);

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

    private void TriangulateWithRiver(HexDirection direction, HexCell cell, Vector3 center, EdgeVertices e)
    {
        Vector3 centerL, centerR;
        if (cell.HasRiverThroughEdge(direction.Opposite()))
        {
            centerL = center + HexMetrics.GetFirstSolidCorner(direction.Previous()) * 0.25f;
            centerR = center + HexMetrics.GetSecondSolidCorner(direction.Next()) * 0.25f;
        }
        else if (cell.HasRiverThroughEdge(direction.Next()))
        {
            centerL = center;
            centerR = center.Lerp(e.V5, 2f / 3f);
        }
        else if (cell.HasRiverThroughEdge(direction.Previous()))
        {
            centerL = center.Lerp(e.V1, 2f / 3f);
            centerR = center;
        }
        else if (cell.HasRiverThroughEdge(direction.Next2()))
        {
            centerL = center;
            centerR = center + HexMetrics.GetSolidEdgeMiddle(direction.Next()) * (0.5f * HexMetrics.InnerToOuter);
        }
        else
        {
            centerL = center + HexMetrics.GetSolidEdgeMiddle(direction.Previous()) * (0.5f * HexMetrics.InnerToOuter);
            centerR = center;
        }
        center = centerL.Lerp(centerR, 0.5f);
        centerL.Y = centerR.Y = cell.RiverSurfaceY - 0.3f;

        var m = new EdgeVertices(
            centerL.Lerp(e.V1, 0.5f),
            centerR.Lerp(e.V5, 0.5f),
            (8f * HexMetrics.ChannelHalfWidth - 1f) / 6f);
        // The inner ring needs the same eased profile as the edge, or the bank is
        // smoothed only on its outer half and re-forms a crease further in.
        center.Y = e.V3.Y;
        m.CarveStreamBed(e.V3.Y, cell.RiverSurfaceY);

        var indices = new Vector3(cell.Index, cell.Index, cell.Index);
        TriangulateEdgeStrip(m, Color1, cell.Index, e, Color1, cell.Index);

        // This fan walks the m ring by hand instead of going through
        // TriangulateEdgeFan, because the channel splits it around centerL and
        // centerR. That means it has to be kept in step with the edge helpers by
        // hand too: the strip above joins this ring to e across all seven
        // points, so leaving VA and VB out here would hand the same ring seven
        // vertices on one side and five on the other, and the bank would split
        // along its whole length.
        _terrain.AddTriangle(centerL, m.V1, m.VA);
        _terrain.AddTriangle(centerL, m.VA, m.VA2);
        _terrain.AddTriangle(centerL, m.VA2, m.VA3);
        _terrain.AddTriangle(centerL, m.VA3, m.V2);
        _terrain.AddQuad(centerL, center, m.V2, m.V3);
        _terrain.AddQuad(center, centerR, m.V3, m.V4);
        _terrain.AddTriangle(centerR, m.V4, m.VB3);
        _terrain.AddTriangle(centerR, m.VB3, m.VB2);
        _terrain.AddTriangle(centerR, m.VB2, m.VB);
        _terrain.AddTriangle(centerR, m.VB, m.V5);
        for (int i = 0; i < 4; i++)
        {
            _terrain.AddTriangleCellData(indices, Color1);
        }
        _terrain.AddQuadCellData(indices, Color1);
        _terrain.AddQuadCellData(indices, Color1);
        for (int i = 0; i < 4; i++)
        {
            _terrain.AddTriangleCellData(indices, Color1);
        }

        if (!cell.IsUnderwater)
        {
            bool reversed = cell.IncomingRiver == direction;
            float seaBlend = RiverSeaBlend(cell);
            TriangulateRiverQuad(centerL, centerR, m.V2, m.V4, cell.RiverSurfaceY, 0.4f, reversed, indices, seaBlend);
            TriangulateRiverQuad(m.V2, m.V4, e.V2, e.V4, cell.RiverSurfaceY, 0.6f, reversed, indices, seaBlend);
        }
    }

    private void TriangulateWithRiverBeginOrEnd(HexDirection direction, HexCell cell, Vector3 center, EdgeVertices e)
    {
        center.Y = cell.RiverSurfaceY - 0.3f;
        var m = new EdgeVertices(
            center.Lerp(e.V1, 0.5f),
            center.Lerp(e.V5, 0.5f));
        // Eased like every other channel cross-section; see CarveStreamBed. The
        // river-surface pass below overwrites V2/V4 with RiverSurfaceY for its own
        // quad, so easing them here only shapes the terrain.
        m.CarveStreamBed(e.V3.Y, cell.RiverSurfaceY);

        TriangulateEdgeStrip(m, Color1, cell.Index, e, Color1, cell.Index);
        TriangulateEdgeFan(center, m, cell.Index);

        if (!cell.IsUnderwater)
        {
            bool reversed = cell.HasIncomingRiver;
            var indices = new Vector3(cell.Index, cell.Index, cell.Index);
            float seaBlend = RiverSeaBlend(cell);
            TriangulateRiverQuad(m.V2, m.V4, e.V2, e.V4, cell.RiverSurfaceY, 0.6f, reversed, indices, seaBlend);

            center.Y = m.V2.Y = m.V4.Y = cell.RiverSurfaceY;
            _rivers.AddTriangle(center, m.V2, m.V4);
            if (reversed)
            {
                _rivers.AddTriangleUV(
                    new Vector2(0.5f, 0.4f), new Vector2(1f, 0.2f), new Vector2(0f, 0.2f));
            }
            else
            {
                _rivers.AddTriangleUV(
                    new Vector2(0.5f, 0.4f), new Vector2(0f, 0.6f), new Vector2(1f, 0.6f));
            }
            _rivers.AddTriangleCellData(indices, Color1);
            _rivers.AddTriangleUV2(
                new Vector2(seaBlend, 0f), new Vector2(seaBlend, 0f), new Vector2(seaBlend, 0f));
        }
    }

    private void TriangulateAdjacentToRiver(HexDirection direction, HexCell cell, Vector3 center, EdgeVertices e)
    {
        center.Y = cell.RiverSurfaceY - 0.3f;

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

        var m = new EdgeVertices(
            center.Lerp(e.V1, 0.5f),
            center.Lerp(e.V5, 0.5f));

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
            roadCenter += HexMetrics.GetSolidEdgeMiddle(cell.RiverBeginOrEndDirection.Opposite()) * (1f / 3f);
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

        Vector3 bridge = HexMetrics.GetBridge(direction);
        bridge.Y = neighbor.Position.Y - cell.Position.Y;
        var e2 = new EdgeVertices(e1.V1 + bridge, e1.V5 + bridge);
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
                e2.CarveStreamBed(neighbor.StreamBedY, neighbor.RiverSurfaceY);
            }
            var riverIndices = new Vector3(cell.Index, neighbor.Index, cell.Index);

            if (!cell.IsUnderwater)
            {
                if (!neighbor.IsUnderwater)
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
                        cell.RiverSurfaceY, neighbor.WaterSurfaceY, 0.8f,
                        cell.HasIncomingRiver && cell.IncomingRiver == direction,
                        riverIndices, RiverSeaBlend(cell), 1f, 0f, 1f);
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
                    neighbor.RiverSurfaceY, cell.WaterSurfaceY, 0.8f,
                    cell.HasIncomingRiver && cell.IncomingRiver == direction,
                    riverIndices, RiverSeaBlend(neighbor), 1f, 0f, 1f);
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
        Color c2 = HexMetrics.TerraceLerp(Color1, Color2, 1);
        float i1 = beginCell.Index;
        float i2 = endCell.Index;

        TriangulateEdgeStrip(begin, Color1, i1, e2, c2, i2, hasRoad);

        for (int i = 2; i < HexMetrics.TerraceSteps; i++)
        {
            EdgeVertices e1 = e2;
            Color c1 = c2;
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
        Color c3 = HexMetrics.TerraceLerp(Color1, Color2, 1);
        Color c4 = HexMetrics.TerraceLerp(Color1, Color3, 1);
        var indices = new Vector3(beginCell.Index, leftCell.Index, rightCell.Index);

        _terrain.AddTriangle(begin, v3, v4);
        _terrain.AddTriangleCellData(indices, Color1, c3, c4);

        for (int i = 2; i < HexMetrics.TerraceSteps; i++)
        {
            Vector3 v1 = v3;
            Vector3 v2 = v4;
            Color c1 = c3;
            Color c2 = c4;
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
            Color cqMid = HexMetrics.TerraceLerp(Color2, Color3, mid);

            _terrain.AddTriangle(v3, qMid, v4);
            _terrain.AddTriangleCellData(indices, c3, cqMid, c4);

            for (int step = 0; step < HexMetrics.TerraceSteps; step++)
            {
                Vector3 qa = HexMetrics.TerraceLerp(left, right, step);
                Vector3 qb = HexMetrics.TerraceLerp(left, right, step + 1);
                Color cqa = HexMetrics.TerraceLerp(Color2, Color3, step);
                Color cqb = HexMetrics.TerraceLerp(Color2, Color3, step + 1);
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
        for (int i = 0; i < 10; i++)
        {
            _terrain.AddTriangleCellData(indices, Color1);
        }
    }

    private void TriangulateEdgeStrip(
        EdgeVertices e1, Color w1, float index1,
        EdgeVertices e2, Color w2, float index2, bool hasRoad = false)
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
        for (int i = 0; i < 10; i++)
        {
            _terrain.AddQuadCellData(indices, w1, w2);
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
        Color w1, Color w2, Vector3 indices)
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

    private void TriangulateRiverQuad(
        Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4,
        float y, float v, bool reversed, Vector3 indices, float seaBlend)
    {
        TriangulateRiverQuad(v1, v2, v3, v4, y, y, v, reversed, indices, seaBlend, seaBlend);
    }

    /// <summary>
    /// One stretch of river surface. <paramref name="mouthFade1"/> /
    /// <paramref name="mouthFade2"/> run 0 (channel) to 1 (open standing water)
    /// and are handed to the shader, which dissolves the channel away as it
    /// crosses into a lake or the sea. Without that, the quad simply stops in
    /// the middle of open water and its straight end edge — bank foam and all —
    /// reads as the river mesh being cut off.
    /// </summary>
    private void TriangulateRiverQuad(
        Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4,
        float y1, float y2, float v, bool reversed, Vector3 indices,
        float seaBlend1, float seaBlend2, float mouthFade1 = 0f, float mouthFade2 = 0f)
    {
        v1.Y = v2.Y = y1;
        v3.Y = v4.Y = y2;
        _rivers.AddQuad(v1, v2, v3, v4);
        if (reversed)
        {
            _rivers.AddQuadUV(1f, 0f, 0.8f - v, 0.6f - v);
        }
        else
        {
            _rivers.AddQuadUV(0f, 1f, v, v + 0.2f);
        }
        _rivers.AddQuadCellData(indices, Color1, Color2);
        _rivers.AddQuadUV2(
            new Vector2(seaBlend1, mouthFade1), new Vector2(seaBlend1, mouthFade1),
            new Vector2(seaBlend2, mouthFade2), new Vector2(seaBlend2, mouthFade2));
    }

    /// <summary>A waterfall clipped to end exactly at the water surface it drops into.</summary>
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
            if (reversed)
            {
                _rivers.AddQuadUV(1f, 0f, 0f - 0.2f * ph, 0f - 0.2f * h);
            }
            else
            {
                _rivers.AddQuadUV(0f, 1f, 0.8f + 0.2f * ph, 0.8f + 0.2f * h);
            }
            _rivers.AddQuadCellData(indices, Color1, Color2);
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
