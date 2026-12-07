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
    //
    // This is the single control over how tiled the ground reads. At 0.65 nearly
    // two thirds of every cell was one flat colour and the blending was squeezed
    // into a narrow ring, so the map came out as hexagonal plates with a visible
    // band between them -- which reads as a gap, as though the strip existed to
    // hold the cells apart. Widening the ring spreads each cell's colour into its
    // neighbours over a distance comparable to the cell itself, and the plates
    // dissolve into terrain.
    //
    // It is also what smooths the relief: the ring is where the connection
    // bridges and their terraces are built, so a wider ring is a longer, gentler
    // slope between two elevations rather than a short steep one.
    //
    // Contained by design -- only the three solid-corner helpers below read it,
    // and rivers, roads, walls and water all derive from those, so they follow
    // automatically instead of needing to be re-tuned alongside.
    public const float SolidFactor = 0.55f;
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
    private const float MountainFalloff = 3.0f;

    /// <summary>Radius over which a river flattens the range into a pass.</summary>
    private const float MountainRiverCarve = 10f;

    private const float MountainNoiseScale = 0.013f;

    /// <summary>Share of a peak's height handed to the ridge noise.</summary>
    private const float MountainRidgeAmount = 0.60f;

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

    /// <summary>
    /// How far the channel's shoulders follow its floor down, as a fraction of
    /// the full drop.
    ///
    /// An edge carries five vertices, and carving a river used to move only the
    /// middle one: the profile went bank, bank, floor, bank, bank, so the entire
    /// 5.25-unit descent happened across a single segment. That is a cliff, and a
    /// cliff announces exactly how deep the channel is and precisely where it
    /// starts -- the two things a riverbank should not do.
    ///
    /// Pulling the shoulders partway down turns that one segment into two, and
    /// because they move less than half the distance the descent starts gently
    /// and steepens toward the middle. The bank then has no edge to find: the
    /// ground tilts before there is anything to see.
    ///
    /// 0.5 makes V1-V2-V3 collinear in height, and that is precisely what is not
    /// wanted: a bank of constant gradient is a straight ramp, and it reads as
    /// one. A bank should be a curve, which means the gradient has to change
    /// along it.
    ///
    /// The value is set by where the waterline sits, and nothing else. The bed
    /// is StreamBedElevationOffset (-1.75) below the cell and the surface is
    /// WaterElevationOffset (-0.5), so the water meets the bank at
    ///
    ///     1.5 / 5.25 = 0.286
    ///
    /// of the way down. V2 is the only crease in the whole profile, and putting
    /// it near that fraction lays the crease exactly along the waterline: a
    /// shelf running to the water's edge and a wall dropping from it. That is
    /// what made the channel look cut with a chisel, and 0.28 -- which this was
    /// briefly set to -- is the worst available value for precisely that reason.
    ///
    /// The shoulder must therefore sit below the waterline -- but only just
    /// below, and that second half is what took longest to see. This was 0.55
    /// for a while, which buried the shoulder 2.89 units down. The bank's curve
    /// is drawn between the top and the shoulder, so pushing the shoulder deep
    /// stretched the curve over a range four times taller than the part anyone
    /// can see: the gentle head of it was spent in the first third, and the
    /// waterline landed on a segment falling at 64 degrees. The bank was curved
    /// exactly as specified and still looked cut, because the curve was scaled
    /// to the channel rather than to the visible face.
    ///
    /// With the river surface at RiverElevationOffset the water meets the bank
    /// 0.143 of the way down, so 0.2 puts the shoulder just under it. The curve
    /// then spans very nearly the visible face and nothing else, and its three
    /// segments fall at roughly 14, 37 and 52 degrees -- gentle at the top,
    /// steepening into the water, which is the shape asked for.
    ///
    /// The rule to keep: this should track RiverElevationOffset /
    /// StreamBedElevationOffset (the waterline's depth as a fraction of the
    /// channel), landing a little under it. Raising the water without lowering
    /// this puts the steep part back on show.
    ///
    /// Note this changes no X or Z: the water surface spans V2..V4 horizontally,
    /// so easing the shoulders reshapes the ground under and beside the channel
    /// while the river's width stays exactly what it was. Widening the bank
    /// further is not this constant's job -- the span V1..V3 is fixed by
    /// SolidFactor. That is what CarveRiverValleys does, by lowering the cells
    /// around the channel so the descent continues outward past V1.
    ///
    /// </summary>
    public const float StreamBankEase = 0.15f;

    /// <summary>
    /// Curvature of the riverbank. 1 is a straight ramp; above 1 the bank
    /// leaves the top gently and steepens towards the water (concave), below 1
    /// it bulges outward like a levee. 2 is a plain square law.
    /// </summary>
    public const float BankCurvePower = 2.6f;

    /// <summary>
    /// Half the channel's width, as a fraction of the solid edge: V2 sits here
    /// and V4 mirrors it, so the water spans 2x this and each bank gets the
    /// rest. Raising it narrows the river and widens the bank in one move, which
    /// is the only way to buy the bank more horizontal run without touching the
    /// hexagon itself.
    /// </summary>
    public const float ChannelHalfWidth = 0.3f;

    /// <summary>
    /// How far the bank has dropped at fraction <paramref name="s"/> of the way
    /// from the bank top to the shoulder. Every point on the bank is placed
    /// through this one function, so adding or moving points changes where the
    /// curve is sampled but never what curve it is.
    /// </summary>
    public static float BankDrop(float s) => Mathf.Pow(s, BankCurvePower);
    public const float WaterElevationOffset = -0.5f;

    /// <summary>
    /// How far below its cell a river's surface sits. Split from
    /// WaterElevationOffset, which still governs lakes and the sea.
    ///
    /// This is the control over how steep a riverbank looks, and it is the only
    /// one that is not fighting the hexagon. What the eye judges is the drop
    /// from the bank top to the waterline, not to the bed: everything under the
    /// water is invisible. That drop was WaterElevationOffset -- half a step,
    /// 1.5 units -- falling across the bank's 1.375 units of horizontal run,
    /// which is 47 degrees, and no reshaping of the bank could soften it because
    /// the run is fixed by the hexagon's geometry and the river's width.
    ///
    /// Raising the water instead shortens the exposed drop directly. At -0.25
    /// the visible face is 0.75 units over the same run: about 29 degrees, and
    /// the curved points added to the bank finally fall on ground that can be
    /// seen. The bed is untouched, so the channel is as deep as it ever was --
    /// the river simply sits higher in it, which is what a river in a worn
    /// valley does anyway.
    ///
    /// Kept separate from the sea deliberately: raising WaterElevationOffset
    /// would have done the same job and also lifted every coastline on the map.
    ///
    /// Must stay above StreamBedElevationOffset, or the surface drops beneath
    /// its own bed.
    /// </summary>
    public const float RiverElevationOffset = -0.35f;

    // Water hexagons are smaller than solid hexagons so shore strips are wide.
    public const float WaterFactor = 0.6f;
    public const float WaterBlendFactor = 1f - WaterFactor;

    // Slope triangulation: split slopes into smooth fine subdivisions.
    //
    // GetEdgeType never returns Cliff, so every height change between cells is
    // already a ramp rather than a wall, and TerraceLerp already bends that ramp
    // along a quintic. What was left was resolution: at 4 the ramp sampled that
    // curve at 9 points, and a curve drawn with 9 points is a series of facets.
    // Measured across the terrain, the steep end is not the problem -- only
    // 0.24% of triangles stand past 75 degrees, and those are the map rim and
    // the mountains. The hard look came from the 30-60 degree band, which is
    // 30% of the surface and was being faceted rather than curved.
    //
    // Raising this subdivides that band finer, which is the whole fix; the
    // gradient does not change, only how many points describe it. Chosen over
    // widening the blend band (SolidFactor), which would have flattened the same
    // slopes but scaled the solid edge with it -- and the river's width is that
    // edge, so the rivers would have narrowed.
    public const int TerracesPerSlope = 6;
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

    /// <summary>Broad roll of the ground, in world units.</summary>
    public const float ReliefStrength = 0.85f;

    private const float ReliefScale = 0.012f;
    private const float ReliefDetailScale = 0.031f;
    private const float ReliefDetailWeight = 0.34f;

    /// <summary>
    /// Vertical relief: the height that stops a cell from being a flat plate.
    ///
    /// Perturb only ever moved X and Z, so however irregular the hexes looked
    /// from above, every one of them was a perfectly level surface at exactly
    /// elevation * ElevationStep. That is the flatness the eye reads as
    /// artificial -- not the hex shape, which the XZ noise already disguises,
    /// but the fact that real ground is never level.
    ///
    /// Same contract as MountainRise, and for the same reason: a pure function
    /// of XZ. Every mesh emitting a vertex here computes the same offset, so
    /// shared edges stay shared and the surface stays watertight. It must never
    /// be given a per-cell input -- elevation, terrain type, distance to water --
    /// because two cells meeting at an edge would then disagree about a vertex
    /// they both own, and the seam would open.
    ///
    /// Two octaves. The broad one at 0.012 has a wavelength near five cells, so
    /// it tilts whole groups of hexes together and reads as landform rather than
    /// noise; the detail at 0.031 works within a cell and breaks up the plate
    /// itself. Weighted towards the broad one, because detail alone looks like
    /// crumpled foil.
    ///
    /// Amplitude is deliberately a fraction of ElevationStep (0.85 against 3).
    /// Past about half a step the relief starts competing with real elevation
    /// differences: slopes read ambiguously and the terraces stop lining up with
    /// the height they are supposed to represent.
    /// </summary>
    public static float GroundRelief(Vector3 position)
    {
        InitializeNoise();

        float n = ReliefSample(position.X, position.Z);

        // Same seam treatment SampleNoise uses, for the same reason.
        if (Wrapping && position.X < InnerDiameter)
        {
            float wrapped = ReliefSample(position.X + WrapSize * InnerDiameter, position.Z);
            n = Mathf.Lerp(wrapped, n, position.X * (1f / InnerDiameter) - 0.5f);
        }

        return n * ReliefStrength;
    }

    private static float ReliefSample(float x, float z)
    {
        Vector4 broad = SampleBilinear(x * ReliefScale, z * ReliefScale);
        Vector4 detail = SampleBilinear(x * ReliefDetailScale, z * ReliefDetailScale);
        return Mathf.Lerp(broad.Y * 2f - 1f, detail.W * 2f - 1f, ReliefDetailWeight);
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
            new Color(0.85f, 0.78f, 0.5f).SrgbToLinear(),  // 0 sand
            new Color(0.32f, 0.6f, 0.3f).SrgbToLinear(),   // 1 grass
            new Color(0.5f, 0.38f, 0.26f).SrgbToLinear(),  // 2 mud
            new Color(0.55f, 0.55f, 0.58f).SrgbToLinear(), // 3 stone
            new Color(0.9f, 0.92f, 0.96f).SrgbToLinear(),  // 4 snow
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

    /// <summary>
    /// A GPU texture of four independent noise channels, for shaders (waves,
    /// foam, caustics, river and road flow).
    ///
    /// Generated seamlessly instead of being copied out of <see cref="_noise"/>.
    /// Perlin takes its value from a hash of the integer lattice cell a sample
    /// falls in, so evaluating it across [0, NoiseSize) leaves the two edges
    /// completely uncorrelated -- the same fact <see cref="SampleNoise"/> already
    /// works around on the CPU by blending across the map's wrap seam. Nothing
    /// did that for the GPU copy: every shader declares this sampler
    /// `repeat_enable`, so the jump landed in the water as a hard line, and
    /// because those shaders scroll their UVs with TIME the line slid across the
    /// sea. A wrap in U is a line of constant world X, which is why it read as a
    /// vertical seam drifting over the water.
    ///
    /// Seamlessness comes from Godot's own <c>Noise.GetSeamlessImage</c>, which
    /// blends a skirt around the wrap rather than cross-fading the whole tile, so
    /// contrast stays flat across the bulk of the texture instead of sagging
    /// towards its centre -- a global fade would have traded the seam for an
    /// equally regular grid of alternately calm and choppy patches.
    ///
    /// The vertex-perturbing noise in <see cref="_noise"/> is deliberately left
    /// alone. It is sampled on the CPU and every cell's geometry derives from it,
    /// so regenerating it would move the entire map.
    /// </summary>
    public static Texture2D GetNoiseTexture()
    {
        if (_noiseTexture != null)
        {
            return _noiseTexture;
        }

        var data = new byte[NoiseSize * NoiseSize * 4];
        for (int c = 0; c < 4; c++)
        {
            // Matched to InitializeNoise's generators so the shader noise keeps
            // the character the water was tuned against.
            var generator = new FastNoiseLite
            {
                NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin,
                Seed = 1337 + c * 131,
                Frequency = 0.01f,
                FractalType = FastNoiseLite.FractalTypeEnum.Fbm,
                FractalOctaves = 2,
            };

            // normalize: false is load-bearing, not a default worth inheriting.
            // Godot's normalising path rescales the tile to span the full 0..1
            // range, which is a different distribution from the `noise * 0.5 +
            // 0.5` this texture has always carried -- and every threshold reading
            // it (crest 0.62/0.80, foam lace 0.48/0.78, caustics 0.34/0.60) was
            // picked against the old spread. Normalised, those thresholds sit far
            // lower in the range and the sea comes out solid whitecaps.
            Image layer = generator.GetSeamlessImage(
                NoiseSize, NoiseSize, invert: false, in3DSpace: false, skirt: 0.1f,
                normalize: false);
            layer.Convert(Image.Format.L8);
            byte[] gray = layer.GetData();
            for (int i = 0; i < NoiseSize * NoiseSize; i++)
            {
                data[i * 4 + c] = gray[i];
            }
        }

        Image img = Image.CreateFromData(NoiseSize, NoiseSize, false, Image.Format.Rgba8, data);
        // The water samples this well above one texel per pixel at range, and an
        // unmipped noise texture crawls when it falls under a pixel.
        img.GenerateMipmaps();
        _noiseTexture = ImageTexture.CreateFromImage(img);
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
