using Godot;

namespace NovusOrdo;

/// <summary>
/// Places terrain feature objects (buildings, farms, plants) for one chunk.
/// Density levels per cell + a deterministic hash grid decide which prefab, if
/// any, appears at each candidate position. Features are rebuilt on refresh.
/// </summary>
public partial class HexFeatureManager : Node3D
{
    private Node3D _container;
    private HexMesh _walls;

    // Prefab meshes indexed [type][densityLevel][variant]. Types: urban, farm, plant.
    private static Mesh[][][] _prefabs;
    private static ShaderMaterial _urbanMaterial;
    private static ShaderMaterial _farmMaterial;
    private static ShaderMaterial _plantMaterial;
    private static ShaderMaterial _wallMaterial;

    // Cell-data texture + texel size, published by HexGridChunk. The Feature
    // shader samples these (plus the grid-coordinates texture) for fog of war.
    private static Texture2D _cellDataTexture;
    private static Vector4 _cellDataTexel;

    private static bool _editMode;

    public static void SetCellData(Texture2D texture, Vector4 texel)
    {
        _cellDataTexture = texture;
        _cellDataTexel = texel;
        ApplyFeatureCellData();
    }

    private static Color _backgroundColor = new(0.3f, 0.3f, 0.3f);

    /// <summary>Background color that unexplored features fade into.</summary>
    public static void SetBackgroundColor(Color color)
    {
        _backgroundColor = color;
        foreach (ShaderMaterial m in new[]
        {
            _urbanMaterial, _farmMaterial, _plantMaterial, _wallMaterial,
        })
        {
            m?.SetShaderParameter("background_color", _backgroundColor);
        }
    }

    /// <summary>Mirror of <see cref="HexGridChunk.SetEditMode"/> for feature materials.</summary>
    public static void SetEditMode(bool editMode)
    {
        _editMode = editMode;
        foreach (ShaderMaterial m in new[]
        {
            _urbanMaterial, _farmMaterial, _plantMaterial, _wallMaterial,
        })
        {
            m?.SetShaderParameter("hex_map_edit_mode", _editMode);
        }
    }

    private static void ApplyFeatureCellData()
    {
        if (_cellDataTexture == null)
        {
            return;
        }
        Texture2D gridCoords = HexMetrics.GetGridCoordinatesTexture();
        foreach (ShaderMaterial m in new[]
        {
            _urbanMaterial, _farmMaterial, _plantMaterial, _wallMaterial,
        })
        {
            if (m != null)
            {
                m.SetShaderParameter("hex_cell_data", _cellDataTexture);
                m.SetShaderParameter("hex_cell_data_texel_size", _cellDataTexel);
                m.SetShaderParameter("grid_coordinates", gridCoords);
            }
        }
    }

    private static ShaderMaterial FeatureMaterial(Color color, float roughness = 0.9f)
    {
        var m = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/Feature.gdshader") };
        m.SetShaderParameter("albedo_color", color);
        m.SetShaderParameter("roughness", roughness);
        return m;
    }

    public override void _Ready()
    {
        _walls = new HexMesh { UseCollider = false, UseUv = false };
        AddChild(_walls);
    }

    public void Clear()
    {
        _container?.QueueFree();
        _container = new Node3D();
        AddChild(_container);
        EnsurePrefabs();
        _walls.MaterialOverride ??= _wallMaterial;
        _walls.Clear();
    }

    public void Apply()
    {
        _walls.Apply();
    }

    public void AddFeature(HexCell cell, Vector3 position)
    {
        if (cell.IsSpecial)
        {
            return;
        }

        HexHash hash = HexMetrics.SampleHashGrid(position);

        (Mesh mesh, ShaderMaterial material) = PickPrefab(0, cell.UrbanLevel, hash.A, hash.D);
        (Mesh otherMesh, ShaderMaterial otherMat) = PickPrefab(1, cell.FarmLevel, hash.B, hash.D);
        float usedHash = hash.A;

        if (mesh != null)
        {
            if (otherMesh != null && hash.B < usedHash)
            {
                mesh = otherMesh;
                material = otherMat;
                usedHash = hash.B;
            }
        }
        else if (otherMesh != null)
        {
            mesh = otherMesh;
            material = otherMat;
            usedHash = hash.B;
        }

        (Mesh plantMesh, ShaderMaterial plantMat) = PickPrefab(2, cell.PlantLevel, hash.C, hash.D);
        if (mesh != null)
        {
            if (plantMesh != null && hash.C < usedHash)
            {
                mesh = plantMesh;
                material = plantMat;
            }
        }
        else if (plantMesh != null)
        {
            mesh = plantMesh;
            material = plantMat;
        }
        else
        {
            return;
        }

        var instance = new MeshInstance3D { Mesh = mesh, MaterialOverride = material };
        Vector3 p = HexMetrics.Perturb(position);
        p.Y += ((BoxMesh)mesh).Size.Y * 0.5f; // origin at bottom
        instance.Position = p;
        instance.RotationDegrees = new Vector3(0f, 360f * hash.E, 0f);
        _container.AddChild(instance);
    }

    /// <summary>Choose a prefab mesh for a feature type by density level + hashes.</summary>
    private static (Mesh, ShaderMaterial) PickPrefab(int type, int level, float hash, float choice)
    {
        if (level > 0)
        {
            float[] thresholds = HexMetrics.GetFeatureThresholds(level - 1);
            for (int i = 0; i < thresholds.Length; i++)
            {
                if (hash < thresholds[i])
                {
                    Mesh[] variants = _prefabs[type][i];
                    Mesh mesh = variants[(int)(choice * variants.Length)];
                    return (mesh, MaterialFor(type));
                }
            }
        }
        return (null, null);
    }

    private static ShaderMaterial MaterialFor(int type)
    {
        return type switch
        {
            0 => _urbanMaterial,
            1 => _farmMaterial,
            _ => _plantMaterial,
        };
    }

    private static void EnsurePrefabs()
    {
        if (_prefabs != null)
        {
            return;
        }

        _urbanMaterial = FeatureMaterial(new Color(0.75f, 0.35f, 0.3f), 0.8f);
        _farmMaterial = FeatureMaterial(new Color(0.55f, 0.75f, 0.35f), 0.9f);
        _plantMaterial = FeatureMaterial(new Color(0.15f, 0.45f, 0.2f), 0.9f);
        _wallMaterial = FeatureMaterial(new Color(0.55f, 0.45f, 0.4f), 0.95f);
        ApplyFeatureCellData();
        SetEditMode(_editMode);
        SetBackgroundColor(_backgroundColor);

        // [type][level 0..2 low->high][variants]. Buildings grow taller with level;
        // farms are flat plots; plants are tall boxes suggesting trees/shrubs.
        _prefabs = new[]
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
    }

    private static BoxMesh Box(float x, float y, float z)
    {
        return new BoxMesh { Size = new Vector3(x, y, z) };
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
        _walls.AddQuadUnperturbed(v1, v2, v3, v4);

        Vector3 t1 = v3, t2 = v4;

        v1 = v3 = left + leftThicknessOffset;
        v2 = v4 = right + rightThicknessOffset;
        v3.Y = leftTop;
        v4.Y = rightTop;
        _walls.AddQuadUnperturbed(v2, v1, v4, v3);

        _walls.AddQuadUnperturbed(t1, t2, v3, v4);

        if (addTower)
        {
            Node3D tower = BuildTower();
            tower.Position = (left + right) * 0.5f;
            Vector3 rightDirection = right - left;
            rightDirection.Y = 0f;
            // Align tower's local +X (right) with the wall direction.
            tower.Basis = AlignRight(rightDirection);
            _container.AddChild(tower);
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
        _walls.AddQuadUnperturbed(v1, v2, v3, v4);
    }

    // --- Bridges & special features ----------------------------------------

    public void AddBridge(Vector3 roadCenter1, Vector3 roadCenter2)
    {
        roadCenter1 = HexMetrics.Perturb(roadCenter1);
        roadCenter2 = HexMetrics.Perturb(roadCenter2);

        Node3D bridge = BuildBridge();
        bridge.Position = (roadCenter1 + roadCenter2) * 0.5f;

        Vector3 forward = roadCenter2 - roadCenter1;
        float length = forward.Length();
        bridge.Basis = AlignForward(forward) * Basis.FromScale(new Vector3(1f, 1f, length / HexMetrics.BridgeDesignLength));
        _container.AddChild(bridge);
    }

    public void AddSpecialFeature(HexCell cell, Vector3 position)
    {
        Node3D instance = BuildSpecial(cell.SpecialIndex - 1);
        Vector3 p = HexMetrics.Perturb(position);
        instance.Position = p;
        HexHash hash = HexMetrics.SampleHashGrid(position);
        instance.RotationDegrees = new Vector3(0f, 360f * hash.E, 0f);
        _container.AddChild(instance);
    }

    // --- Procedural prefab builders -----------------------------------------

    private static Basis AlignRight(Vector3 right)
    {
        // Build an orthonormal basis whose +X points along `right` (on the XZ plane).
        Vector3 x = right.Normalized();
        Vector3 z = x.Cross(Vector3.Up).Normalized();
        return new Basis(x, Vector3.Up, z);
    }

    private static Basis AlignForward(Vector3 forward)
    {
        // Godot's -Z is forward; build a basis whose -Z points along `forward`.
        Vector3 z = (-forward).Normalized();
        Vector3 x = Vector3.Up.Cross(z).Normalized();
        return new Basis(x, Vector3.Up, z);
    }

    private static MeshInstance3D Part(Mesh mesh, ShaderMaterial mat, Vector3 pos)
    {
        return new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos };
    }

    private Node3D BuildTower()
    {
        var root = new Node3D();
        root.AddChild(Part(Box(2f, 5f, 2f), _urbanMaterial, new Vector3(0f, 2.5f, 0f)));
        root.AddChild(Part(Box(2.6f, 1f, 2.6f), _urbanMaterial, new Vector3(0f, 5.5f, 0f)));
        return root;
    }

    private Node3D BuildBridge()
    {
        // A crude arch bridge: a flat deck plus a raised middle span.
        var root = new Node3D();
        root.AddChild(Part(Box(3f, 0.6f, 7f), _urbanMaterial, new Vector3(0f, 0.3f, 0f)));
        root.AddChild(Part(Box(3.4f, 0.4f, 2.4f), _urbanMaterial, new Vector3(0f, 0.9f, 0f)));
        return root;
    }

    private Node3D BuildSpecial(int index)
    {
        var root = new Node3D();
        switch (index)
        {
            case 0: // castle
                root.AddChild(Part(Box(6f, 4f, 6f), _urbanMaterial, new Vector3(0f, 2f, 0f)));
                foreach (Vector3 c in new[] { new Vector3(3f, 0f, 3f), new Vector3(-3f, 0f, 3f), new Vector3(3f, 0f, -3f), new Vector3(-3f, 0f, -3f) })
                {
                    root.AddChild(Part(Box(2f, 6f, 2f), _urbanMaterial, new Vector3(c.X, 3f, c.Z)));
                }
                break;
            case 1: // ziggurat: three stacked shrinking cubes
                root.AddChild(Part(Box(8f, 2.5f, 8f), _urbanMaterial, new Vector3(0f, 1.25f, 0f)));
                root.AddChild(Part(Box(5.5f, 2.5f, 5.5f), _urbanMaterial, new Vector3(0f, 3.75f, 0f)));
                root.AddChild(Part(Box(3f, 2.5f, 3f), _urbanMaterial, new Vector3(0f, 6.25f, 0f)));
                break;
            default: // megaflora: a cluster of tall trees
                foreach (var t in new[] { (0f, 10f, 0f, 2f), (2.5f, 7f, 1.5f, 1.5f), (-2f, 8f, -2f, 1.75f), (1.5f, 6f, -2.5f, 1.25f) })
                {
                    root.AddChild(Part(Box(t.Item4, t.Item2, t.Item4), _plantMaterial, new Vector3(t.Item1, t.Item2 * 0.5f, t.Item3)));
                }
                break;
        }
        return root;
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

        _walls.AddQuadUnperturbed(v1, v2, v3, v4);
        _walls.AddQuadUnperturbed(v1, point, v3, pointTop);
        _walls.AddQuadUnperturbed(point, v2, pointTop, v4);
        _walls.AddTriangleUnperturbed(pointTop, v3, v4);
    }
}
