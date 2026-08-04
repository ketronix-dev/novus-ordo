using Godot;

namespace NovusOrdo;

/// <summary>
/// Static geometric constants shared by all hex cells. Hexagons are pointy-top,
/// laid out on the XZ plane (Y is up). A solid inner region keeps each cell's
/// core a flat color, while the outer ring blends into neighbors.
/// </summary>
public static class HexMetrics
{
    public const float OuterToInner = 0.866025404f;
    public const float InnerToOuter = 1f / OuterToInner;

    public const float OuterRadius = 10f;

    // Inner radius = outer radius * sqrt(3)/2.
    public const float InnerRadius = OuterRadius * OuterToInner;

    /// <summary>Width of one cell; the natural unit for horizontal wrapping math.</summary>
    public const float InnerDiameter = InnerRadius * 2f;

    /// <summary>Map width in cells when the map wraps east-west, otherwise 0.</summary>
    public static int WrapSize;

    public static bool Wrapping => WrapSize > 0;

    // Fraction of the hexagon that stays a solid color; the rest is a blend ring.
    public const float SolidFactor = 0.65f;
    public const float BlendFactor = 1f - SolidFactor;

    // Vertical size of one elevation level.
    public const float ElevationStep = 3f;

    // Noise-based irregularity.
    public const float NoiseScale = 0.003f;
    public const float CellPerturbStrength = 4f;
    public const float ElevationPerturbStrength = 1.5f;

    // A chunk is a fixed-size block of cells with its own mesh.
    public const int ChunkSizeX = 5, ChunkSizeZ = 5;

    // --- Mountains ----------------------------------------------------------
    // The generator paints ranges as terrain types; the elevation grid only
    // lifts them three steps, which on a hex 17.3 units wide reads as a low
    // plateau rather than a mountain. These constants drive MountainRise, an
    // extra height field laid over the terrain to give ranges real peaks.

    /// <summary>Terrain type the generator paints along a mountain ridge.</summary>
    public const int RockTerrainType = 3;

    /// <summary>Terrain type for the enclosed core of a range.</summary>
    public const int SnowTerrainType = 4;

    public static bool IsMountainTerrain(int terrainType)
    {
        return terrainType == RockTerrainType || terrainType == SnowTerrainType;
    }

    /// <summary>
    /// How far one cell's peak reaches, in world units. Near a cell's width
    /// (InnerDiameter 17.32) so neighbouring peaks overlap into a continuous
    /// ridge instead of standing as separate cones.
    ///
    /// The ceiling is 20 minus <see cref="MountainApexJitter"/>: 20 is the
    /// closest a cell two rings away can come to any point inside this one, and
    /// staying under it is what lets MountainRise consider only a 3x3 window of
    /// cells and still be exact.
    /// </summary>
    public const float MountainRadius = 17f;

    /// <summary>
    /// How far a summit may sit from its cell's centre. Without this every peak
    /// lands on the hex lattice and a range reads as a row of evenly spaced
    /// identical cones.
    /// </summary>
    public const float MountainApexJitter = 2.5f;

    /// <summary>
    /// Peak profile exponent. Above 1 the cone meets flat ground tangentially
    /// (no crease at the foot) while keeping a corner at the apex (a sharp
    /// summit). Higher is a narrower spire and a deeper saddle between peaks.
    /// </summary>
    private const float MountainFalloff = 1.5f;

    /// <summary>Radius over which a river flattens the range into a pass.</summary>
    private const float MountainRiverCarve = 10f;

    private const float MountainNoiseScale = 0.013f;

    /// <summary>Share of a peak's height handed to the ridge noise.</summary>
    private const float MountainRidgeAmount = 0.34f;

    // Peak height per cell (0 = not a mountain), the cell's XZ centre, and
    // whether it carries a river. Flat arrays indexed like HexGrid's own cell
    // array; rebuilt by HexGrid whenever the map changes.
    private static float[] _mountainPeak;
    private static bool[] _mountainRiver;
    private static Vector2[] _mountainCenter;
    private static int _mountainCountX, _mountainCountZ;

    private static bool _mountainFieldDirty = true;

    /// <summary>Set by HexGrid so the field can be rebuilt on demand.</summary>
    public static System.Action MountainFieldBuilder;

    public static void InvalidateMountainField()
    {
        _mountainFieldDirty = true;
    }

    /// <summary>Rebuild the mountain field if a cell changed since it was built.</summary>
    public static void EnsureMountainField()
    {
        if (!_mountainFieldDirty)
        {
            return;
        }
        _mountainFieldDirty = false;
        MountainFieldBuilder?.Invoke();
    }

    public static void SetMountainField(
        float[] peak, bool[] river, Vector2[] center, int countX, int countZ)
    {
        _mountainPeak = peak;
        _mountainRiver = river;
        _mountainCenter = center;
        _mountainCountX = countX;
        _mountainCountZ = countZ;
    }

    /// <summary>
    /// Extra height at a world position from nearby mountain cells. A pure
    /// function of XZ -- that is the whole contract, and it is what keeps the
    /// terrain watertight: every mesh that emits a vertex at this position
    /// computes the same rise, so shared edges stay shared.
    /// </summary>
    public static float MountainRise(Vector3 position)
    {
        if (_mountainPeak == null)
        {
            return 0f;
        }

        HexCoordinates coords = HexCoordinates.FromPosition(position);
        int centerZ = coords.Z;
        int centerX = coords.X + centerZ / 2;

        float rise = 0f;
        float carve = 1f;

        // A 3x3 offset window covers all six hex neighbours at either row
        // parity, and by the MountainRadius bound above nothing further out can
        // reach this point.
        for (int dz = -1; dz <= 1; dz++)
        {
            int z = centerZ + dz;
            if (z < 0 || z >= _mountainCountZ)
            {
                continue;
            }
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = centerX + dx;
                if (x < 0 || x >= _mountainCountX)
                {
                    continue;
                }
                int i = x + z * _mountainCountX;

                Vector2 c = _mountainCenter[i];
                float distance = new Vector2(position.X - c.X, position.Z - c.Y).Length();

                float peak = _mountainPeak[i];
                if (peak > 0f && distance < MountainRadius)
                {
                    // Max, not sum: overlapping cones then meet along a crease
                    // rather than piling up, and that crease is the ridgeline.
                    float cone = peak * Mathf.Pow(1f - distance / MountainRadius, MountainFalloff);
                    if (cone > rise)
                    {
                        rise = cone;
                    }
                }

                if (_mountainRiver[i] && distance < MountainRiverCarve)
                {
                    // A river cannot climb the range it crosses, so hold the
                    // rise down along its channel and let the ridge resume
                    // beyond it -- the result reads as a mountain pass.
                    float t = distance / MountainRiverCarve;
                    float mask = t * t * (3f - 2f * t);
                    if (mask < carve)
                    {
                        carve = mask;
                    }
                }
            }
        }

        if (rise <= 0f)
        {
            return 0f;
        }

        // Ridged noise: 1 - |2n-1| peaks along the curve where the channel
        // crosses its midpoint, so it creases into lines rather than blobs.
        // That is what turns smooth cones into rock with sharp arêtes.
        Vector4 noise = SampleBilinear(
            position.X * MountainNoiseScale, position.Z * MountainNoiseScale);
        float ridge = 1f - Mathf.Abs(noise.X * 2f - 1f);
        float detail = 1f - MountainRidgeAmount + MountainRidgeAmount * ridge;

        return rise * detail * carve;
    }

    // Terrain type palette; cells store an index into this instead of a color.
    public static Color[] Colors =
    {
        new Color(0.9f, 0.85f, 0.4f),  // 0 sand / desert (default)
        new Color(0.3f, 0.7f, 0.35f),  // 1 grass
        new Color(0.4f, 0.55f, 0.85f), // 2 water/blue
        new Color(0.55f, 0.4f, 0.25f), // 3 mud/brown
        new Color(0.85f, 0.85f, 0.9f), // 4 snow/white
    };

    // Hash grid for reproducible, non-coherent feature placement/rotation.
    public const int HashGridSize = 256;
    public const float HashGridScale = 0.25f;
    private static HexHash[] _hashGrid;

    // Per-density thresholds for mixing prefab variants (high-to-low).
    private static readonly float[][] FeatureThresholds =
    {
        new[] { 0.0f, 0.0f, 0.4f },
        new[] { 0.0f, 0.4f, 0.6f },
        new[] { 0.4f, 0.6f, 0.8f },
    };

    public static void InitializeHashGrid(int seed)
    {
        _hashGrid = new HexHash[HashGridSize * HashGridSize];
        var rng = new RandomNumberGenerator { Seed = (ulong)seed };
        for (int i = 0; i < _hashGrid.Length; i++)
        {
            _hashGrid[i] = HexHash.Create(rng);
        }
    }

    public static HexHash SampleHashGrid(Vector3 position)
    {
        int x = (int)(position.X * HashGridScale) % HashGridSize;
        if (x < 0)
        {
            x += HashGridSize;
        }
        int z = (int)(position.Z * HashGridScale) % HashGridSize;
        if (z < 0)
        {
            z += HashGridSize;
        }
        return _hashGrid[x + z * HashGridSize];
    }

    public static float[] GetFeatureThresholds(int level)
    {
        return FeatureThresholds[level];
    }

    // River channel depth and water surface, expressed as elevation offsets.
    public const float StreamBedElevationOffset = -1.75f;
    public const float WaterElevationOffset = -0.5f;

    // Water hexagons are smaller than solid hexagons so shore strips are wide.
    public const float WaterFactor = 0.6f;
    public const float WaterBlendFactor = 1f - WaterFactor;

    // Slope triangulation: split slopes into smooth fine subdivisions.
    public const int TerracesPerSlope = 4;
    public const int TerraceSteps = TerracesPerSlope * 2 + 1;
    public const float HorizontalTerraceStepSize = 1f / TerraceSteps;
    public const float VerticalTerraceStepSize = 1f / (TerracesPerSlope + 1);

    // Walls placed between cells of different "walled" state.
    public const float WallHeight = 4f;
    public const float WallYOffset = -1f;
    public const float WallThickness = 0.75f;
    public const float WallElevationOffset = VerticalTerraceStepSize;
    public const float WallTowerThreshold = 0.5f;

    // Design length of the bridge prefab, used to scale it to fit.
    public const float BridgeDesignLength = 7f;

    // The six corners relative to the cell center, clockwise from the top (+Z).
    // The first corner is duplicated so corner[i + 1] never goes out of bounds.
    private static readonly Vector3[] Corners =
    {
        new Vector3(0f, 0f, OuterRadius),
        new Vector3(InnerRadius, 0f, 0.5f * OuterRadius),
        new Vector3(InnerRadius, 0f, -0.5f * OuterRadius),
        new Vector3(0f, 0f, -OuterRadius),
        new Vector3(-InnerRadius, 0f, -0.5f * OuterRadius),
        new Vector3(-InnerRadius, 0f, 0.5f * OuterRadius),
        new Vector3(0f, 0f, OuterRadius),
    };

    public static Vector3 GetFirstCorner(HexDirection direction)
    {
        return Corners[(int)direction];
    }

    public static Vector3 GetSecondCorner(HexDirection direction)
    {
        return Corners[(int)direction + 1];
    }

    public static Vector3 GetFirstSolidCorner(HexDirection direction)
    {
        return Corners[(int)direction] * SolidFactor;
    }

    public static Vector3 GetSecondSolidCorner(HexDirection direction)
    {
        return Corners[(int)direction + 1] * SolidFactor;
    }

    /// <summary>
    /// Offset from a cell's solid corner across the blend region to the shared
    /// edge with its neighbor (a full bridge reaches the neighbor's solid edge).
    /// </summary>
    public static Vector3 GetBridge(HexDirection direction)
    {
        return (Corners[(int)direction] + Corners[(int)direction + 1]) * BlendFactor;
    }

    /// <summary>Midpoint of a solid edge, used to position river center lines.</summary>
    public static Vector3 GetSolidEdgeMiddle(HexDirection direction)
    {
        return (Corners[(int)direction] + Corners[(int)direction + 1]) * (0.5f * SolidFactor);
    }

    public static Vector3 GetFirstWaterCorner(HexDirection direction)
    {
        return Corners[(int)direction] * WaterFactor;
    }

    public static Vector3 GetSecondWaterCorner(HexDirection direction)
    {
        return Corners[(int)direction + 1] * WaterFactor;
    }

    public static Vector3 GetWaterBridge(HexDirection direction)
    {
        return (Corners[(int)direction] + Corners[(int)direction + 1]) * WaterBlendFactor;
    }

    /// <summary>Horizontal offset (thickness/2) to pull wall faces apart, top kept flat.</summary>
    public static Vector3 WallThicknessOffset(Vector3 near, Vector3 far)
    {
        Vector3 offset;
        offset.X = far.X - near.X;
        offset.Y = 0f;
        offset.Z = far.Z - near.Z;
        return offset.Normalized() * (WallThickness * 0.5f);
    }

    /// <summary>Midpoint of a wall segment, lowered so it sits on the ground.</summary>
    public static Vector3 WallLerp(Vector3 near, Vector3 far)
    {
        near.X += (far.X - near.X) * 0.5f;
        near.Z += (far.Z - near.Z) * 0.5f;
        float v = near.Y < far.Y ? WallElevationOffset : (1f - WallElevationOffset);
        near.Y += (far.Y - near.Y) * v + WallYOffset;
        return near;
    }

    /// <summary>Perturb a point in the XZ plane using the noise source.</summary>
    public static Vector3 Perturb(Vector3 position)
    {
        Vector4 sample = SampleNoise(position);
        position.X += (sample.X * 2f - 1f) * CellPerturbStrength;
        position.Z += (sample.Z * 2f - 1f) * CellPerturbStrength;
        return position;
    }

    /// <summary>
    /// Interpolate along a slope smoothly using quintic C2 Smootherstep easing.
    /// </summary>
    public static Vector3 TerraceLerp(Vector3 a, Vector3 b, int step)
    {
        float h = step * HorizontalTerraceStepSize;
        float v = h * h * h * (h * (h * 6f - 15f) + 10f);
        a.X += (b.X - a.X) * h;
        a.Y += (b.Y - a.Y) * v;
        a.Z += (b.Z - a.Z) * h;
        return a;
    }

    public static Color TerraceLerp(Color a, Color b, int step)
    {
        float h = step * HorizontalTerraceStepSize;
        float v = h * h * h * (h * (h * 6f - 15f) + 10f);
        return a.Lerp(b, v);
    }

    public static HexEdgeType GetEdgeType(int elevation1, int elevation2)
    {
        if (elevation1 == elevation2)
        {
            return HexEdgeType.Flat;
        }
        return HexEdgeType.Slope;
    }

    // --- Noise --------------------------------------------------------------
    // A 4-channel tiling-friendly Perlin noise image, generated once. Sampled
    // bilinearly to perturb vertices reproducibly (same edit -> same result).

    private const int NoiseSize = 512;
    private static Color[] _noise;

    public static void InitializeNoise(int seed = 1337)
    {
        if (_noise != null)
        {
            return;
        }

        var generators = new FastNoiseLite[4];
        for (int c = 0; c < 4; c++)
        {
            // Low frequency, few octaves: this noise drives Perturb, whose
            // offsets reach CellPerturbStrength (4) while adjacent edge
            // vertices sit only ~1.6 world units (~2.5 texels) apart. The
            // offset *difference* between neighbours scales with the noise
            // gradient, and at 4 octaves of 0.02 that difference exceeded the
            // spacing -- adjacent vertices swapped places, folding slivers of
            // the surface face-down, which read as holes in the ground. The
            // gradient here is ~4x gentler: same organic look at the scale of
            // a cell, but neighbouring vertices move nearly together.
            generators[c] = new FastNoiseLite
            {
                NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin,
                Seed = seed + c * 131,
                Frequency = 0.01f,
                FractalType = FastNoiseLite.FractalTypeEnum.Fbm,
                FractalOctaves = 2,
            };
        }

        _noise = new Color[NoiseSize * NoiseSize];
        for (int y = 0; y < NoiseSize; y++)
        {
            for (int x = 0; x < NoiseSize; x++)
            {
                _noise[y * NoiseSize + x] = new Color(
                    generators[0].GetNoise2D(x, y) * 0.5f + 0.5f,
                    generators[1].GetNoise2D(x, y) * 0.5f + 0.5f,
                    generators[2].GetNoise2D(x, y) * 0.5f + 0.5f,
                    generators[3].GetNoise2D(x, y) * 0.5f + 0.5f);
            }
        }
    }

    /// <summary>Sample four noise channels at a world position (XZ plane).</summary>
    public static Vector4 SampleNoise(Vector3 position)
    {
        InitializeNoise();
        Vector4 sample = SampleBilinear(position.X * NoiseScale, position.Z * NoiseScale);

        // On a wrapping map the noise must agree across the seam. Rather than
        // forcing the noise to tile (which would need a much coarser scale), blend
        // into the west edge's sample across the width of one cell. Offset by half
        // a cell so the transition stays clear of negative X coordinates.
        if (Wrapping && position.X < InnerDiameter)
        {
            Vector4 sample2 = SampleBilinear(
                (position.X + WrapSize * InnerDiameter) * NoiseScale,
                position.Z * NoiseScale);
            sample = sample2.Lerp(sample, position.X * (1f / InnerDiameter) - 0.5f);
        }
        return sample;
    }

    private static Vector4 SampleBilinear(float u, float v)
    {
        u = Wrap01(u) * NoiseSize - 0.5f;
        v = Wrap01(v) * NoiseSize - 0.5f;
        int x0 = Mathf.FloorToInt(u);
        int y0 = Mathf.FloorToInt(v);
        float tx = u - x0;
        float ty = v - y0;

        Color c00 = Texel(x0, y0);
        Color c10 = Texel(x0 + 1, y0);
        Color c01 = Texel(x0, y0 + 1);
        Color c11 = Texel(x0 + 1, y0 + 1);
        Color top = c00.Lerp(c10, tx);
        Color bottom = c01.Lerp(c11, tx);
        Color c = top.Lerp(bottom, ty);
        return new Vector4(c.R, c.G, c.B, c.A);
    }

    private static Color Texel(int x, int y)
    {
        x = ((x % NoiseSize) + NoiseSize) % NoiseSize;
        y = ((y % NoiseSize) + NoiseSize) % NoiseSize;
        return _noise[y * NoiseSize + x];
    }

    private static float Wrap01(float value)
    {
        value %= 1f;
        return value < 0f ? value + 1f : value;
    }

    private static Texture2DArray _terrainTextures;

    /// <summary>
    /// A texture array of procedural terrain patterns (sand/grass/mud/stone/snow),
    /// generated once. Each layer is a tinted low-contrast noise so the abstract
    /// polygonal terrain reads as a terrain type without clashing.
    /// </summary>
    public static Texture2DArray GetTerrainTextures()
    {
        if (_terrainTextures != null)
        {
            return _terrainTextures;
        }

        var tints = new[]
        {
            new Color(0.85f, 0.78f, 0.5f),  // 0 sand
            new Color(0.32f, 0.6f, 0.3f),   // 1 grass
            new Color(0.5f, 0.38f, 0.26f),  // 2 mud
            new Color(0.55f, 0.55f, 0.58f), // 3 stone
            new Color(0.9f, 0.92f, 0.96f),  // 4 snow
        };

        const int texSize = 128;
        var images = new Godot.Collections.Array<Image>();
        for (int t = 0; t < tints.Length; t++)
        {
            var gen = new FastNoiseLite
            {
                NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth,
                Seed = 500 + t * 97,
                Frequency = 0.06f,
                FractalType = FastNoiseLite.FractalTypeEnum.Fbm,
                FractalOctaves = 3,
            };
            var img = Image.CreateEmpty(texSize, texSize, true, Image.Format.Rgb8);
            for (int y = 0; y < texSize; y++)
            {
                for (int x = 0; x < texSize; x++)
                {
                    float n = gen.GetNoise2D(x, y) * 0.5f + 0.5f;
                    float shade = 0.78f + 0.32f * n;
                    img.SetPixel(x, y, new Color(
                        tints[t].R * shade, tints[t].G * shade, tints[t].B * shade));
                }
            }
            img.GenerateMipmaps();
            images.Add(img);
        }

        _terrainTextures = new Texture2DArray();
        _terrainTextures.CreateFromImages(images);
        return _terrainTextures;
    }

    private static ImageTexture _noiseTexture;

    /// <summary>A GPU texture of the noise, for shaders (e.g. flowing water).</summary>
    public static Texture2D GetNoiseTexture()
    {
        InitializeNoise();
        if (_noiseTexture == null)
        {
            var data = new byte[NoiseSize * NoiseSize * 4];
            for (int i = 0; i < _noise.Length; i++)
            {
                Color c = _noise[i];
                data[i * 4 + 0] = (byte)(c.R * 255f);
                data[i * 4 + 1] = (byte)(c.G * 255f);
                data[i * 4 + 2] = (byte)(c.B * 255f);
                data[i * 4 + 3] = (byte)(c.A * 255f);
            }
            Image img = Image.CreateFromData(NoiseSize, NoiseSize, false, Image.Format.Rgba8, data);
            _noiseTexture = ImageTexture.CreateFromImage(img);
        }
        return _noiseTexture;
    }

    private static ImageTexture _gridCoordinatesTexture;

    /// <summary>
    /// A tiling texture that, for any position inside a 2×2-cell patch, encodes
    /// the containing cell's offset within that patch: red = x-offset*0.5,
    /// green = z-offset*0.5. Generated from the real <see cref="HexCoordinates.FromPosition"/>
    /// math so it aligns exactly with the grid. Feature shaders use it to look up
    /// per-cell visibility without cell indices in their mesh.
    /// </summary>
    public static Texture2D GetGridCoordinatesTexture()
    {
        if (_gridCoordinatesTexture == null)
        {
            const int size = 256;
            float tileX = 4f * InnerRadius;       // one grid-texture tile spans 2 cells in X
            float tileZ = 2f * (1.5f * OuterRadius); // and 2 rows in Z
            var data = new byte[size * size * 4];
            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    float u = (px + 0.5f) / size;
                    float v = (py + 0.5f) / size;
                    var pos = new Vector3(u * tileX, 0f, v * tileZ);
                    HexCoordinates c = HexCoordinates.FromPosition(pos);
                    int offsetX = c.X + c.Z / 2; // inverse of FromOffsetCoordinates
                    int offsetZ = c.Z;
                    int r = ((offsetX % 2) + 2) % 2; // positive modulo
                    int g = ((offsetZ % 2) + 2) % 2;
                    int i = (py * size + px) * 4;
                    data[i + 0] = (byte)(r * 128);   // 0 or 0.5 (*255 -> ~128)
                    data[i + 1] = (byte)(g * 128);
                    data[i + 2] = 0;
                    data[i + 3] = 255;
                }
            }
            Image img = Image.CreateFromData(size, size, false, Image.Format.Rgba8, data);
            _gridCoordinatesTexture = ImageTexture.CreateFromImage(img);
        }
        return _gridCoordinatesTexture;
    }
}
