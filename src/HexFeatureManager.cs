namespace NovusOrdo;

/// <summary>
/// Places terrain feature objects (buildings, farms, plants) for one chunk.
/// Density levels per cell + a deterministic hash grid decide which prefab, if
/// any, appears at each candidate position. Features are rebuilt on refresh.
///
/// Everything a chunk places -- boxes, walls, bridges, specials -- is baked into
/// a single mesh. Each vertex carries its material in the cell-weights slot
/// (albedo, linear) and the uv slot (roughness), so one draw call covers the
/// lot; the Feature shader looks up fog of war from world position.
/// </summary>
public sealed class HexFeatureManager
{
    private readonly HexMesh _mesh = new() { UseCellData = true, UseUv = true };
    private readonly List<(Vector3 Position, Vector3 Size, float Yaw, Material Material)> _props = new();

    private readonly struct Material
    {
        public readonly ColorF Albedo;
        public readonly float Roughness;

        public Material(ColorF srgb, float roughness)
        {
            Albedo = srgb.SrgbToLinear();
            Roughness = roughness;
        }
    }

    private static readonly Material UrbanMaterial = new(new ColorF(0.75f, 0.35f, 0.3f), 0.8f);
    private static readonly Material FarmMaterial = new(new ColorF(0.55f, 0.75f, 0.35f), 0.9f);
    private static readonly Material PlantMaterial = new(new ColorF(0.15f, 0.45f, 0.2f), 0.9f);
    private static readonly Material WallMaterial = new(new ColorF(0.55f, 0.45f, 0.4f), 0.95f);
    private static readonly Material PlasterMaterial = new(new ColorF(0.86f, 0.80f, 0.66f), 0.85f);
    private static readonly Material RoofMaterial = new(new ColorF(0.58f, 0.20f, 0.13f), 0.75f);
    private static readonly Material TimberMaterial = new(new ColorF(0.32f, 0.21f, 0.13f), 0.9f);
    // Herds and cotton fields shown on the land itself, like trees show wood.
    private static readonly Material HorsesMaterial = new(new ColorF(0.42f, 0.26f, 0.14f), 0.9f);
    private static readonly Material CottonMaterial = new(new ColorF(0.93f, 0.93f, 0.90f), 0.9f);
    private const float ResourceCubeSize = 0.9f;

    // Prefab box sizes indexed [type][densityLevel][variant]. Types: urban, farm,
    // plant. Buildings grow taller with level; farms are flat plots; plants are
    // tall boxes suggesting trees/shrubs.
    private static readonly Vector3[][][] Prefabs =
    {
        new[] // urban
        {
            new[] { Box(1.75f, 1f, 1f), Box(1f, 1f, 1f) },
            new[] { Box(2.75f, 1.5f, 1.5f), Box(1.5f, 2f, 1.5f) },
            new[] { Box(3.5f, 3f, 2f), Box(2f, 5f, 2f) },
        },
        new[] // farm
        {
            new[] { Box(1f, 0.1f, 1f), Box(1.5f, 0.1f, 0.75f) },
            new[] { Box(1.75f, 0.1f, 1.75f), Box(2.5f, 0.1f, 1.25f) },
            new[] { Box(2.5f, 0.1f, 2.5f), Box(3.5f, 0.1f, 2f) },
        },
        new[] // plant
        {
            new[] { Box(0.5f, 1.5f, 0.5f), Box(0.75f, 1f, 0.75f) },
            new[] { Box(0.75f, 3f, 0.75f), Box(1f, 1.5f, 1f) },
            new[] { Box(1.25f, 4.5f, 1.25f), Box(1.5f, 3f, 1.5f) },
        },
    };

    public HexMesh Mesh => _mesh;

    public void Clear() => _mesh.Clear();

    public void Apply(HexMesh terrain)
    {
        // The shore and river banks only have their final heights after terrain.Apply().
        foreach (var (p, size, yaw, material) in _props)
        {
            if (terrain.HeightAt(p.X, p.Z) is not float ground) continue;
            (Vector3 right, Vector3 back) = YawAxes(yaw);
            float bottom = ground;
            for (int i = -1; i <= 1; i += 2)
            for (int j = -1; j <= 1; j += 2)
            {
                Vector3 corner = p + right * (i * size.X * 0.5f) + back * (j * size.Z * 0.5f);
                bottom = MathF.Min(bottom, terrain.HeightAt(corner.X, corner.Z) ?? ground);
            }
            // Extend the downhill side into the slope without lowering the crown.
            float top = ground + size.Y;
            AddBox(new Vector3(p.X, (bottom + top) * 0.5f, p.Z),
                Box(size.X, top - bottom, size.Z), right, back, material);
        }
        _props.Clear();
        _mesh.Apply();
    }

    public void Release() => _mesh.Release();

    public void AddFeature(HexCell cell, Vector3 position)
    {
        if (cell.IsSpecial || cell.HasFarmBuilding)
        {
            return;
        }

        HexHash hash = HexMetrics.SampleHashGrid(position);

        Vector3? mesh = PickPrefab(0, cell.UrbanLevel, hash.A, hash.D);
        Vector3? otherMesh = PickPrefab(1, cell.FarmLevel, hash.B, hash.D);
        Material material = UrbanMaterial;
        float usedHash = hash.A;

        if (mesh != null)
        {
            if (otherMesh != null && hash.B < usedHash)
            {
                mesh = otherMesh;
                material = FarmMaterial;
                usedHash = hash.B;
            }
        }
        else if (otherMesh != null)
        {
            mesh = otherMesh;
            material = FarmMaterial;
            usedHash = hash.B;
        }

        Vector3? plantMesh = PickPrefab(2, cell.PlantLevel, hash.C, hash.D);
        if (mesh != null)
        {
            if (plantMesh != null && hash.C < usedHash)
            {
                mesh = plantMesh;
                material = PlantMaterial;
            }
        }
        else if (plantMesh != null)
        {
            mesh = plantMesh;
            material = PlantMaterial;
        }
        else if (ResourceCube(cell, hash.C) is Material cube)
        {
            mesh = Box(ResourceCubeSize, ResourceCubeSize, ResourceCubeSize);
            material = cube;
        }
        else
        {
            return;
        }

        Vector3 p = HexMetrics.Perturb(position);
        if (LakeShapes.Sample(p.X, p.Z, out _, out _) < 2.5f)
        {
            return; // in a lake, or on the bank sloping into one
        }
        _props.Add((p, mesh.Value, 360f * hash.E, material));
    }

    /// <summary>
    /// The basic house: plastered walls, a gabled tile roof with its ridge along
    /// local X, a door and a chimney. <paramref name="at"/> maps local
    /// (x, y up, z) to world, y from the ground.
    /// </summary>
    private void AddHouse(Func<float, float, float, Vector3> at)
    {
        const float w = 5f, d = 3.6f, h = 2.8f, ridge = 2.2f, eave = 0.35f;
        Vector3 right = Vector3.Normalize(at(1f, 0f, 0f) - at(0f, 0f, 0f));
        Vector3 back = Vector3.Normalize(at(0f, 0f, 1f) - at(0f, 0f, 0f));
        AddBox(at(0f, h * 0.5f, 0f), Box(w, h, d), right, back, PlasterMaterial);

        // Gables: triangles closing the walls' ends up to the ridge.
        float hx = w * 0.5f, hz = d * 0.5f, top = h + ridge;
        AddFacing(at(-hx, h, -hz), at(-hx, h, hz), at(-hx, top, 0f), at(-hx, top, 0f), -right, PlasterMaterial);
        AddFacing(at(hx, h, hz), at(hx, h, -hz), at(hx, top, 0f), at(hx, top, 0f), right, PlasterMaterial);

        // Roof slopes, overhanging the walls a little on every side; the
        // eaves hang lower by the overhang times the slope.
        float ex = hx + eave, ez = hz + eave, drop = h - eave * ridge / hz;
        AddFacing(at(-ex, drop, -ez), at(ex, drop, -ez), at(-ex, top, 0f), at(ex, top, 0f), -back + Vector3.UnitY, RoofMaterial);
        AddFacing(at(ex, drop, ez), at(-ex, drop, ez), at(ex, top, 0f), at(-ex, top, 0f), back + Vector3.UnitY, RoofMaterial);

        AddBox(at(0.6f, 0.75f, -hz - 0.02f), Box(0.9f, 1.5f, 0.1f), right, back, TimberMaterial); // door
        AddBox(at(-1.4f, top - 0.2f, 0.5f), Box(0.55f, 1.6f, 0.55f), right, back, TimberMaterial); // chimney
    }

    /// <summary>A quad (v3 == v4 for a triangle) turned to face <paramref name="outward"/>.</summary>
    private void AddFacing(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4, Vector3 outward, Material material)
    {
        // The mesh builder's quads face along (v3 - v1) x (v2 - v1).
        if (Vector3.Dot(Vector3.Cross(v3 - v1, v2 - v1), outward) < 0f)
        {
            (v1, v2, v3, v4) = (v2, v1, v4, v3);
        }
        Quad(v1, v2, v3, v4, material);
    }

    /// <summary>
    /// A cube for a horse herd or cotton on a spot nothing else took, more
    /// likely the richer the hex, so the count of cubes hints at the amount.
    /// </summary>
    private static Material? ResourceCube(HexCell cell, float hash)
    {
        foreach ((int type, Material material) in new[] { (HexResources.Horses, HorsesMaterial), (HexResources.Cotton, CottonMaterial) })
        {
            int amount = cell.GetResource(type);
            if (amount > 0 && hash < 0.3f + 0.6f * Mathf.Min(1f, amount / (float)HexResources.MaxAmount(type)))
            {
                return material;
            }
        }
        return null;
    }

    /// <summary>Choose a prefab size for a feature type by density level + hashes.</summary>
    private static Vector3? PickPrefab(int type, int level, float hash, float choice)
    {
        if (level > 0)
        {
            float[] thresholds = HexMetrics.GetFeatureThresholds(level - 1);
            for (int i = 0; i < thresholds.Length; i++)
            {
                if (hash < thresholds[i])
                {
                    Vector3[] variants = Prefabs[type][i];
                    return variants[(int)(choice * variants.Length)];
                }
            }
        }
        return null;
    }

    private static Vector3 Box(float x, float y, float z) => new(x, y, z);

    /// <summary>Local +X and +Z axes after turning <paramref name="degrees"/> about +Y.</summary>
    private static (Vector3 right, Vector3 back) YawAxes(float degrees)
    {
        float r = Mathf.DegToRad(degrees);
        float c = Mathf.Cos(r), s = Mathf.Sin(r);
        return (new Vector3(c, 0f, -s), new Vector3(s, 0f, c));
    }

    private void AddBox(Vector3 center, Vector3 size, Vector3 right, Vector3 back, Material material) =>
        LitGeometry.AddBox(_mesh, center, size, right, back, material.Albedo, material.Roughness);

    private void Quad(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4, Material material) =>
        LitGeometry.AddQuad(_mesh, v1, v2, v3, v4, material.Albedo, material.Roughness);

    private void WallQuad(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4) => Quad(v1, v2, v3, v4, WallMaterial);

    private void WallTriangle(Vector3 v1, Vector3 v2, Vector3 v3)
    {
        _mesh.AddTriangleUnperturbed(v1, v2, v3);
        _mesh.AddTriangleCellData(Vector3.Zero, WallMaterial.Albedo);
        var uv = new Vector2(WallMaterial.Roughness, 0f);
        _mesh.AddTriangleUV(uv, uv, uv);
    }

    // --- Walls --------------------------------------------------------------

    /// <summary>Add a wall along an edge between two cells of different walled state.</summary>
    public void AddWall(EdgeVertices near, HexCell nearCell, EdgeVertices far, HexCell farCell, bool hasRiver, bool hasRoad)
    {
        if (nearCell.Walled != farCell.Walled &&
            !nearCell.IsUnderwater && !farCell.IsUnderwater &&
            nearCell.GetEdgeType(farCell) != HexEdgeType.Cliff)
        {
            AddWallSegment(near.V1, far.V1, near.V2, far.V2);
            if (hasRiver || hasRoad)
            {
                AddWallCap(near.V2, far.V2);
                AddWallCap(far.V4, near.V4);
            }
            else
            {
                AddWallSegment(near.V2, far.V2, near.V3, far.V3);
                AddWallSegment(near.V3, far.V3, near.V4, far.V4);
            }
            AddWallSegment(near.V4, far.V4, near.V5, far.V5);
        }
    }

    /// <summary>Add a wall at a corner where three cells meet; find the pivot cell.</summary>
    public void AddWall(
        Vector3 c1, HexCell cell1,
        Vector3 c2, HexCell cell2,
        Vector3 c3, HexCell cell3)
    {
        if (cell1.Walled)
        {
            if (cell2.Walled)
            {
                if (!cell3.Walled)
                {
                    AddWallSegment(c3, cell3, c1, cell1, c2, cell2);
                }
            }
            else if (cell3.Walled)
            {
                AddWallSegment(c2, cell2, c3, cell3, c1, cell1);
            }
            else
            {
                AddWallSegment(c1, cell1, c2, cell2, c3, cell3);
            }
        }
        else if (cell2.Walled)
        {
            if (cell3.Walled)
            {
                AddWallSegment(c1, cell1, c2, cell2, c3, cell3);
            }
            else
            {
                AddWallSegment(c2, cell2, c3, cell3, c1, cell1);
            }
        }
        else if (cell3.Walled)
        {
            AddWallSegment(c3, cell3, c1, cell1, c2, cell2);
        }
    }

    private void AddWallSegment(
        Vector3 nearLeft, Vector3 farLeft, Vector3 nearRight, Vector3 farRight,
        bool addTower = false)
    {
        // Position with perturbed vertices, then add unperturbed quads for even thickness.
        nearLeft = HexMetrics.Perturb(nearLeft);
        farLeft = HexMetrics.Perturb(farLeft);
        nearRight = HexMetrics.Perturb(nearRight);
        farRight = HexMetrics.Perturb(farRight);

        Vector3 left = HexMetrics.WallLerp(nearLeft, farLeft);
        Vector3 right = HexMetrics.WallLerp(nearRight, farRight);

        Vector3 leftThicknessOffset = HexMetrics.WallThicknessOffset(nearLeft, farLeft);
        Vector3 rightThicknessOffset = HexMetrics.WallThicknessOffset(nearRight, farRight);

        float leftTop = left.Y + HexMetrics.WallHeight;
        float rightTop = right.Y + HexMetrics.WallHeight;

        Vector3 v1, v2, v3, v4;
        v1 = v3 = left - leftThicknessOffset;
        v2 = v4 = right - rightThicknessOffset;
        v3.Y = leftTop;
        v4.Y = rightTop;
        WallQuad(v1, v2, v3, v4);

        Vector3 t1 = v3, t2 = v4;

        v1 = v3 = left + leftThicknessOffset;
        v2 = v4 = right + rightThicknessOffset;
        v3.Y = leftTop;
        v4.Y = rightTop;
        WallQuad(v2, v1, v4, v3);

        WallQuad(t1, t2, v3, v4);

        if (addTower)
        {
            Vector3 towerPosition = (left + right) * 0.5f;
            Vector3 rightDirection = right - left;
            rightDirection.Y = 0f;
            // Align tower's local +X (right) with the wall direction.
            AddTower(towerPosition, rightDirection.Normalized());
        }
    }

    private void AddWallSegment(
        Vector3 pivot, HexCell pivotCell,
        Vector3 left, HexCell leftCell,
        Vector3 right, HexCell rightCell)
    {
        if (pivotCell.IsUnderwater)
        {
            return;
        }

        bool hasLeftWall = !leftCell.IsUnderwater &&
            pivotCell.GetEdgeType(leftCell) != HexEdgeType.Cliff;
        bool hasRightWall = !rightCell.IsUnderwater &&
            pivotCell.GetEdgeType(rightCell) != HexEdgeType.Cliff;

        if (hasLeftWall)
        {
            if (hasRightWall)
            {
                bool hasTower = false;
                if (leftCell.Elevation == rightCell.Elevation)
                {
                    HexHash hash = HexMetrics.SampleHashGrid((pivot + left + right) * (1f / 3f));
                    hasTower = hash.E < HexMetrics.WallTowerThreshold;
                }
                AddWallSegment(pivot, left, pivot, right, hasTower);
            }
            else if (leftCell.Elevation < rightCell.Elevation)
            {
                AddWallWedge(pivot, left, right);
            }
            else
            {
                AddWallCap(pivot, left);
            }
        }
        else if (hasRightWall)
        {
            if (rightCell.Elevation < leftCell.Elevation)
            {
                AddWallWedge(right, pivot, left);
            }
            else
            {
                AddWallCap(right, pivot);
            }
        }
    }

    private void AddWallCap(Vector3 near, Vector3 far)
    {
        near = HexMetrics.Perturb(near);
        far = HexMetrics.Perturb(far);

        Vector3 center = HexMetrics.WallLerp(near, far);
        Vector3 thickness = HexMetrics.WallThicknessOffset(near, far);

        Vector3 v1, v2, v3, v4;
        v1 = v3 = center - thickness;
        v2 = v4 = center + thickness;
        v3.Y = v4.Y = center.Y + HexMetrics.WallHeight;
        WallQuad(v1, v2, v3, v4);
    }

    // --- Bridges & special features ----------------------------------------

    public void AddBridge(Vector3 roadCenter1, Vector3 roadCenter2)
    {
        roadCenter1 = HexMetrics.Perturb(roadCenter1);
        roadCenter2 = HexMetrics.Perturb(roadCenter2);
        Vector3 position = (roadCenter1 + roadCenter2) * 0.5f;

        Vector3 forward = roadCenter2 - roadCenter1;
        float length = forward.Length();
        // Local -Z points along the road; Z is stretched to span the gap.
        Vector3 back = (-forward).Normalized();
        Vector3 right = Vector3.Up.Cross(back).Normalized();
        back *= length / HexMetrics.BridgeDesignLength;

        // A crude arch bridge: a flat deck plus a raised middle span.
        AddBox(position + new Vector3(0f, 0.3f, 0f), Box(3f, 0.6f, 7f), right, back, UrbanMaterial);
        AddBox(position + new Vector3(0f, 0.9f, 0f), Box(3.4f, 0.4f, 2.4f), right, back, UrbanMaterial);
    }

    public void AddSpecialFeature(HexCell cell, Vector3 position)
    {
        Vector3 p = HexMetrics.Perturb(position);
        HexHash hash = HexMetrics.SampleHashGrid(position);
        (Vector3 right, Vector3 back) = YawAxes(360f * hash.E);
        Vector3 At(float x, float y, float z) => p + right * x + Vector3.Up * y + back * z;

        switch (cell.SpecialIndex - 1)
        {
            case 0: // castle
                AddBox(At(0f, 2f, 0f), Box(6f, 4f, 6f), right, back, UrbanMaterial);
                foreach (Vector2 c in new[] { new Vector2(3f, 3f), new Vector2(-3f, 3f), new Vector2(3f, -3f), new Vector2(-3f, -3f) })
                {
                    AddBox(At(c.X, 3f, c.Y), Box(2f, 6f, 2f), right, back, UrbanMaterial);
                }
                break;
            case HexCell.CapitalSpecialIndex - 1:
                AddHouse(At);
                break;
            case 1: // ziggurat: three stacked shrinking cubes
                AddBox(At(0f, 1.25f, 0f), Box(8f, 2.5f, 8f), right, back, UrbanMaterial);
                AddBox(At(0f, 3.75f, 0f), Box(5.5f, 2.5f, 5.5f), right, back, UrbanMaterial);
                AddBox(At(0f, 6.25f, 0f), Box(3f, 2.5f, 3f), right, back, UrbanMaterial);
                break;
            default: // megaflora: a cluster of tall trees
                foreach (var t in new[] { (0f, 10f, 0f, 2f), (2.5f, 7f, 1.5f, 1.5f), (-2f, 8f, -2f, 1.75f), (1.5f, 6f, -2.5f, 1.25f) })
                {
                    _props.Add((At(t.Item1, 0f, t.Item3), Box(t.Item4, t.Item2, t.Item4), 360f * hash.E, PlantMaterial));
                }
                break;
        }
    }

    /// <summary>A wall tower: a tall block with a wider cap, +X along the wall.</summary>
    private void AddTower(Vector3 position, Vector3 right)
    {
        Vector3 back = right.Cross(Vector3.Up).Normalized();
        AddBox(position + new Vector3(0f, 2.5f, 0f), Box(2f, 5f, 2f), right, back, UrbanMaterial);
        AddBox(position + new Vector3(0f, 5.5f, 0f), Box(2.6f, 1f, 2.6f), right, back, UrbanMaterial);
    }

    private void AddWallWedge(Vector3 near, Vector3 far, Vector3 point)
    {
        near = HexMetrics.Perturb(near);
        far = HexMetrics.Perturb(far);
        point = HexMetrics.Perturb(point);

        Vector3 center = HexMetrics.WallLerp(near, far);
        Vector3 thickness = HexMetrics.WallThicknessOffset(near, far);

        Vector3 v1, v2, v3, v4;
        Vector3 pointTop = point;
        point.Y = center.Y;

        v1 = v3 = center - thickness;
        v2 = v4 = center + thickness;
        v3.Y = v4.Y = pointTop.Y = center.Y + HexMetrics.WallHeight;

        WallQuad(v1, v2, v3, v4);
        WallQuad(v1, point, v3, pointTop);
        WallQuad(point, v2, pointTop, v4);
        WallTriangle(pointTop, v3, v4);
    }
}
