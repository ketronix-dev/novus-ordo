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

    // Prefab meshes indexed [type][densityLevel][variant]. Types: urban, farm, plant.
    private static Mesh[][][] _prefabs;
    private static StandardMaterial3D _urbanMaterial;
    private static StandardMaterial3D _farmMaterial;
    private static StandardMaterial3D _plantMaterial;

    public void Clear()
    {
        _container?.QueueFree();
        _container = new Node3D();
        AddChild(_container);
        EnsurePrefabs();
    }

    public void Apply()
    {
    }

    public void AddFeature(HexCell cell, Vector3 position)
    {
        HexHash hash = HexMetrics.SampleHashGrid(position);

        (Mesh mesh, StandardMaterial3D material) = PickPrefab(0, cell.UrbanLevel, hash.A, hash.D);
        (Mesh otherMesh, StandardMaterial3D otherMat) = PickPrefab(1, cell.FarmLevel, hash.B, hash.D);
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

        (Mesh plantMesh, StandardMaterial3D plantMat) = PickPrefab(2, cell.PlantLevel, hash.C, hash.D);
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
    private static (Mesh, StandardMaterial3D) PickPrefab(int type, int level, float hash, float choice)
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

    private static StandardMaterial3D MaterialFor(int type)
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

        _urbanMaterial = new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.35f, 0.3f), Roughness = 0.8f };
        _farmMaterial = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.75f, 0.35f), Roughness = 0.9f };
        _plantMaterial = new StandardMaterial3D { AlbedoColor = new Color(0.15f, 0.45f, 0.2f), Roughness = 0.9f };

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
}
