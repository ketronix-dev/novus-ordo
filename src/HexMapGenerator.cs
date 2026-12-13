using System.Collections.Generic;

namespace NovusOrdo;

/// <summary>
/// Procedurally fills a fresh map with land. The world starts as an ocean floor
/// at a fixed water level; chunks of the floor are then pushed up (and sometimes
/// down) until the requested share of the map sits above water. Overlapping
/// chunks stack, which is what produces hills, cliffs and mountain ranges.
/// Kept separate from <see cref="HexGrid"/> so the algorithm can be swapped out.
/// </summary>
public sealed class HexMapGenerator
{
    public HexGrid Grid { get; set; }

    /// <summary>Chance for a cell to be pushed back in the queue, roughening chunk outlines. 0.5 is maximally jittery.</summary>
    public float JitterProbability = 0.25f;

    public int ChunkSizeMin = 30;
    public int ChunkSizeMax = 100;

    /// <summary>How much of the map should end up above water.</summary>
    public int LandPercentage = 50;

    /// <summary>Higher water levels need more stacked chunks to form land, so terrain gets more erratic.</summary>
    public int WaterLevel = 3;

    /// <summary>Chance a chunk rises two levels at once, which creates cliffs.</summary>
    public float HighRiseProbability = 0.25f;

    /// <summary>Chance a chunk sinks instead of rising. Kept below the rise chance so generation terminates.</summary>
    public float SinkProbability = 0.2f;

    public int ElevationMinimum = -2;
    public int ElevationMaximum = 8;

    /// <summary>Cells kept clear of chunk centers along each map edge, so land rarely touches the border.</summary>
    public int MapBorderX = 5;
    public int MapBorderZ = 5;

    /// <summary>
    /// Rings of cells at the map edge forced under water, so land never touches
    /// the border at all. See <see cref="SinkMapEdge"/> for why "rarely", which
    /// is all MapBorderX/Z can promise, is not enough.
    /// </summary>
    public int MapEdgeWaterRings = 1;

    /// <summary>
    /// Minimum separation, in cells, between a lake and the open sea. Any lake
    /// closer than this is drained. 0 disables the pass. See
    /// <see cref="RemoveCoastalLakes"/>.
    /// </summary>
    public int MinLakeDistanceFromCoast = 3;

    /// <summary>
    /// No lake may live this close to the map's edge, measured as the lake's
    /// nearest cell's index distance to the rim. 6 keeps five cells of land
    /// between any lake and the border. Whole lakes are drained, never parts of
    /// them. 0 disables. See <see cref="RemoveEdgeLakes"/>.
    /// </summary>
    public int LakeFreeEdgeCells = 6;

    /// <summary>
    /// Land neighbours that make a sea cell a pocket worth filling in. 6 is fully
    /// enclosed, 4 leaves it a dead end or a one-cell-wide channel. See
    /// <see cref="FillCoastalPockets"/>.
    /// </summary>
    public int PocketLandNeighbors = 4;

    /// <summary>
    /// How many times to repeat the pocket fill. Filling one cell can expose the
    /// next one behind it, so a narrow inlet retracts a cell per pass; 0 disables
    /// the pass entirely.
    /// </summary>
    public int PocketFillPasses = 2;

    /// <summary>Spawn-free gap on each side of a region divide; regions end up twice this far apart.</summary>
    public int RegionBorder = 5;

    /// <summary>Separate landmasses to generate (continents).</summary>
    public int RegionCount = 2;

    /// <summary>Share of the initial cliffs to grind away. 100 removes them all.</summary>
    public int ErosionPercentage = 50;

    // --- Water cycle --------------------------------------------------------

    /// <summary>Moisture every land cell starts with, so maps aren't bone dry.</summary>
    public float StartingMoisture = 0.1f;

    /// <summary>Share of a cell's moisture that turns into clouds each cycle.</summary>
    public float EvaporationFactor = 0.5f;

    /// <summary>Share of a cell's clouds that falls as rain each cycle.</summary>
    public float PrecipitationFactor = 0.25f;

    /// <summary>Share of moisture draining to lower neighbors.</summary>
    public float RunoffFactor = 0.25f;

    /// <summary>Share of moisture spreading to equally high neighbors.</summary>
    public float SeepageFactor = 0.125f;

    /// <summary>Direction the prevailing wind blows *from*.</summary>
    public HexDirection WindDirection = HexDirection.NW;

    /// <summary>Cloud drift in the wind direction relative to the other five, creating rain shadows.</summary>
    public float WindStrength = 4f;

    // --- Rivers -------------------------------------------------------------

    /// <summary>
    /// Target share of land cells that should carry a river. This is a budget of
    /// river *cells*, not of rivers, so raising it buys longer rivers as readily
    /// as it buys more of them.
    /// </summary>
    public int RiverPercentage = 15;

    /// <summary>
    /// Keep new springs this many steps clear of every existing channel.
    /// </summary>
    public int RiverOriginSpacing = 3;

    /// <summary>
    /// Extra preference for a downhill step over a level one.
    /// </summary>
    public int RiverDownhillBias = 1;

    /// <summary>Chance a river carves a lake where the terrain allows it.</summary>
    public float ExtraLakeProbability = 0.08f;

    // --- Biome terracing ----------------------------------------------------

    /// <summary>
    /// Height of each biome's plateau, in steps above the water level, indexed by
    /// terrain type (0 sand, 1 grass, 2 mud, 3 stone, 4 snow). Terrain is flat
    /// within a biome and only steps between them.
    /// </summary>
    public int[] BiomeElevations = { 1, 1, 1, 3, 4 };

    /// <summary>Chance a land cell rises one step above its plateau, forming a hill.</summary>
    public float HillProbability = 0.07f;

    /// <summary>Chance a desert cell rises a step, forming a dune.</summary>
    public float DuneProbability = 0.12f;

    // --- Mountain ranges ----------------------------------------------------

    /// <summary>Share of land to cover with mountain ranges. The cap still applies on top.</summary>
    public int MountainPercentage = 11;

    /// <summary>
    /// Cells walked along a single range before it ends. Shorter ranges spend
    /// the same budget on more of them, which scatters mountains across the
    /// continents instead of banking them into one or two long spines.
    /// </summary>
    public int RangeLengthMin = 5;
    public int RangeLengthMax = 12;

    /// <summary>
    /// Cells across the range at its thickest point. Counted directly rather
    /// than as a radius, so even widths are reachable -- a radius can only ever
    /// paint 1, 3 or 5 cells across.
    /// </summary>
    public int RangeWidth = 1;

    /// <summary>
    /// Minimum hex distance between two ranges' start points. Independent random
    /// picks happily land two ranges next to each other and leave a whole shore
    /// bare by chance; enforcing spacing is what turns "randomly scattered" into
    /// "evenly scattered".
    /// </summary>
    public int RangeMinSpacing = 10;

    /// <summary>Chance per step that a range veers one direction off its heading.</summary>
    public float RangeWanderProbability = 0.45f;

    /// <summary>
    /// Ceiling on mountains — the rock and snow biomes — as a share of land, so a
    /// map stays navigable no matter how cold or dry the climate turned out.
    /// </summary>
    public int MountainMaxPercentage = 30;

    // --- Temperature --------------------------------------------------------

    /// <summary>Temperature at the poles.</summary>
    public float LowTemperature = 0f;

    /// <summary>Temperature at the equator.</summary>
    public float HighTemperature = 1f;

    public enum HemisphereMode { Both, North, South }

    /// <summary>Which hemisphere(s) the map spans, which decides where the equator falls.</summary>
    public HemisphereMode Hemisphere = HemisphereMode.Both;

    /// <summary>Random local temperature deviation, so the latitude gradient isn't obviously linear.</summary>
    public float TemperatureJitter = 0.1f;

    /// <summary>Reuse <see cref="Seed"/> instead of picking a new one, to regenerate the same map.</summary>
    public bool UseFixedSeed = false;

    /// <summary>Seed of the most recently generated map.</summary>
    public int Seed = 0;

    private int _cellCount;
    private HexCellPriorityQueue _searchFrontier;
    private int _searchFrontierPhase;
    private readonly Rng _rng = new();

    /// <summary>A rectangle of offset coordinates in which chunk centers may spawn.</summary>
    private struct MapRegion
    {
        public int XMin, XMax, ZMin, ZMax;
    }

    private List<MapRegion> _regions;

    /// <summary>Per-cell water state used only while generating.</summary>
    private struct ClimateData
    {
        public float Clouds;
        public float Moisture;
    }

    private List<ClimateData> _climate = new();
    private List<ClimateData> _nextClimate = new();

    /// <summary>Start coordinates of every range placed so far this generation.</summary>
    private readonly List<HexCoordinates> _rangeStarts = new();

    /// <summary>
    /// The land area split into a grid of sectors, and a shuffled visiting order
    /// over them, so consecutive ranges are handed out to different parts of the
    /// map instead of landing wherever independent random picks happen to fall.
    /// Rebuilt fresh at the start of every CreateMountainRanges call.
    /// </summary>
    private readonly List<MapRegion> _mountainSectors = new();
    private readonly List<int> _mountainSectorOrder = new();
    private int _mountainSectorCursor;

    private const int MountainSectorsX = 3;
    private const int MountainSectorsZ = 3;
    private int _landCells;
    private int _temperatureJitterChannel;

    // Band upper bounds; a value falls in the first band it is below.
    private static readonly float[] TemperatureBands = { 0.1f, 0.3f, 0.6f };

    /// <summary>
    /// Upper bounds of the moisture bands. The first one is the desert line: the
    /// drier a cell must be to escape it, the more desert appears.
    /// </summary>
    public float[] MoistureBands = { 0.2f, 0.42f, 0.85f };

    /// <summary>What a climate cell looks like: its terrain texture and plant density.</summary>
    private struct Biome
    {
        public int Terrain;
        public int Plant;

        public Biome(int terrain, int plant)
        {
            Terrain = terrain;
            Plant = plant;
        }
    }

    // Moisture across (dry -> wet), temperature down (cold -> hot). Dry is always
    // desert regardless of temperature; otherwise cold is snow, then tundra, then
    // grass, with plants thickening as it gets warmer and wetter.
    // Rock and snow are absent here on purpose: mountains are carved as ranges
    // rather than emerging wherever the climate happens to be cold, which is what
    // produced blotches. Climate decides desert versus grass and how much grows.
    // Trees only in the wettest band (sparse ones also in hot, moist land):
    // moisture saturates near water, so the bands barely separate wet cells and
    // the old table put trees on 60% of grassland. Now meadow is ~56% of it.
    private static readonly Biome[] Biomes =
    {
        new(0, 0), new(1, 0), new(1, 0), new(1, 0),
        new(0, 0), new(1, 0), new(1, 0), new(1, 1),
        new(0, 0), new(1, 0), new(1, 0), new(1, 2),
        new(0, 0), new(1, 0), new(1, 1), new(1, 3),
    };

    /// <summary>Smallest side the generator handles: at 10 cells no mountain sector fits and it fails.</summary>
    public const int MinSize = 15;

    public void GenerateMap(int x, int z)
    {
        GenerateMap(x, z, Grid?.Wrapping ?? false);
    }

    public void GenerateMap(int x, int z, bool wrapping)
    {
        if (Grid == null)
        {
            Console.Error.WriteLine("HexMapGenerator has no grid.");
            return;
        }

        if (!UseFixedSeed)
        {
            // Combine values that change constantly so repeated calls differ,
            // then clear the sign bit to keep the displayed seed positive.
            Seed = (int)DateTime.Now.Ticks ^ Environment.TickCount;
            Seed &= int.MaxValue;
        }
        _rng.Seed = (ulong)Seed;

        if (x < MinSize || z < MinSize)
        {
            Console.Error.WriteLine($"Maps smaller than {MinSize}x{MinSize} can't be generated.");
            return;
        }
        if (!Grid.CreateMap(x, z, wrapping))
        {
            return; // CreateMap said why; the old map stays
        }
        _cellCount = x * z;
        _searchFrontier ??= new HexCellPriorityQueue();

        for (int i = 0; i < _cellCount; i++)
        {
            Grid.GetCellByIndex(i).WaterLevel = WaterLevel;
        }

        CreateRegions();
        CreateLand();
        ErodeLand();
        CreateClimate();
        // Biomes first, then height from biome, and only then rivers: carving them
        // last means they run downhill across the finished terraces instead of
        // being invalidated when the ground moves under them.
        SetTerrainType();
        CreateMountainRanges();
        CapMountains();
        RestrictSnowPeaks();
        FlattenToBiomes();
        SmoothElevations();
        CreateRivers();

        // After every pass that can move ground, and immediately before
        // NormalizeSeabed, which repaints whatever ends up underwater as seabed.
        // Run earlier this was simply undone: FlattenToBiomes and SmoothElevations
        // set elevation from the biome afterwards and lifted the rim straight back
        // out of the water.
        SinkMapEdge();
        // Needs the rim already drowned: it tells lake from sea by flooding in
        // from the edge, and a rim that still had land in it would wall the flood
        // out and leave the ocean itself classified as a lake.
        // Pockets first: filling one can sever a channel and turn the water
        // behind it into a lake, which RemoveCoastalLakes then judges on its
        // distance from the sea like any other.
        FillCoastalPockets();
        int[] coastDistance = RemoveCoastalLakes();
        RemoveEdgeLakes();
        ClotheEmergedSeabed();
        // Last of the land passes: DrainCell repaints a biome onto every cell it
        // lifts, plant level included, so clearing the channels before the lake
        // work simply had the trees put back a moment later.
        // After the lake passes: draining a lake that a river ran through raises
        // its cells one at a time, and a link whose downstream cell rose first is
        // dropped as uphill, cutting the river in two.
        GrowLakes(coastDistance); // before JoinRiverEnds: draining a lake can cut a river through it
        JoinRiverEnds();
        CarveRiverValleys();
        ClearPlantsAlongRivers();
        NormalizeSeabed();
        CreateSwamps(); // After river routing and the pass that paints submerged beds sand.
        CreateResources();
        CreateTerritories(); // after resources: a capital only takes a bare or building-resource cell

        // Generation walks the same search fields the pathfinder uses, so rewind
        // them or unit pathfinding would see stale phases.
        for (int i = 0; i < _cellCount; i++)
        {
            Grid.GetCellByIndex(i).SearchPhase = 0;
        }
    }

    /// <summary>Minimum hex distance between two deposits of the same resource.</summary>
    public int ResourceSpacing = 5;

    /// <summary>
    /// Chance that a deposit of anything but food or building material grows
    /// one more hex, tried again for each further hex: multi-hex deposits of
    /// those resources are the exception.
    /// </summary>
    public float ResourceSpreadChance = 0.15f;

    /// <summary>
    /// Noise frequency of the zone kinds' amounts, per world unit: one rich or
    /// poor stretch spans roughly 4-6 cells.
    /// </summary>
    public float ResourceZoneFrequency = 0.012f;

    // Turns a coverage share into a noise cut; tuned by measurement (fish at 0.25 covers 27% of water).
    private const float ZoneNoiseSpread = 0.45f;

    /// <summary>
    /// Place every resource in <see cref="HexResources.Types"/>. Zone kinds
    /// (<see cref="ResourceType.Everywhere"/>) cover every cell that fits, the
    /// amount following a smooth noise field so rich and poor stretches read
    /// as areas; wood instead follows the trees standing on the cell. The rest
    /// are separate deposits, so many per land area by rarity, each seeded on
    /// a cell its rules accept and grown over neighbours that accept it too.
    /// Kinds never exclude each other, so a common one can't take a rare one's
    /// cell. Every hex keeps an amount of its own. Own random stream: the rest
    /// of the map stays as it was for a given seed.
    /// </summary>
    private void CreateResources()
    {
        var rng = new Rng { Seed = (ulong)Seed ^ 0x2E50ul };
        var temperature = new float[_cellCount];
        int land = 0;
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            cell.ClearResources();
            temperature[i] = DetermineTemperature(cell);
            land += cell.IsUnderwater ? 0 : 1;
        }

        ResourceType[] types = HexResources.Types;
        var candidates = new List<HexCell>();
        var seeds = new List<HexCell>();
        var frontier = new List<HexCell>();
        for (int t = 0; t < types.Length; t++)
        {
            ResourceType type = types[t];
            if (type.Produced)
            {
                continue;
            }
            bool Fits(HexCell c) => c.GetResource(t) == 0 && type.Fits(c, temperature[c.Index], _climate[c.Index].Moisture);
            (int amountMin, int amountMax) = HexResources.AmountRange(type.Rarity);

            if (type.Everywhere)
            {
                var noise = new FastNoiseLite(Seed ^ (t * 7919));
                noise.SetNoiseType(FastNoiseLite.NoiseType.OpenSimplex2);
                noise.SetFrequency(ResourceZoneFrequency);
                for (int i = 0; i < _cellCount; i++)
                {
                    HexCell cell = Grid.GetCellByIndex(i);
                    if (!Fits(cell))
                    {
                        continue;
                    }
                    float richness = 0.5f + 0.5f * noise.GetNoise(cell.Position.X, cell.Position.Z);
                    if (type.Coverage < 1f)
                    {
                        // Simplex noise bunches around 0.5, so the cut is set on its own spread, not the 0-1 range.
                        float cut = 0.5f + ZoneNoiseSpread * (1f - 2f * type.Coverage);
                        if (richness < cut)
                        {
                            continue;
                        }
                        richness = (richness - cut) / (1f - cut);
                    }
                    if (t == HexResources.Wood)
                    {
                        // The trees are the amount: sparse woods poor, dense ones rich.
                        richness = (cell.PlantLevel - 1 + richness) / 3f;
                    }
                    else if (t == HexResources.Stone && HexResources.IsMountain(cell))
                    {
                        richness = 0.6f + 0.4f * richness;
                    }
                    cell.SetResource(t, (int)Mathf.Lerp(amountMin * 0.5f, amountMax, richness));
                }
                continue;
            }

            candidates.Clear();
            for (int i = 0; i < _cellCount; i++)
            {
                HexCell cell = Grid.GetCellByIndex(i);
                if (Fits(cell))
                {
                    candidates.Add(cell);
                }
            }
            int deposits = Math.Max(1, (int)MathF.Round(land * HexResources.DepositsPerThousandLand(type.Rarity) / 1000f));
            seeds.Clear();
            while (seeds.Count < deposits && candidates.Count > 0)
            {
                int pick = rng.RandiRange(0, candidates.Count - 1);
                HexCell seed = candidates[pick];
                candidates[pick] = candidates[^1];
                candidates.RemoveAt(candidates.Count - 1);
                if (!Fits(seed) || seeds.Exists(s => s.Coordinates.DistanceTo(seed.Coordinates) < ResourceSpacing))
                {
                    continue;
                }
                seeds.Add(seed);

                int size = 1;
                if (type.Bulk)
                {
                    size = rng.RandiRange(type.SizeMin, type.SizeMax);
                }
                else
                {
                    while (size < type.SizeMax && rng.Randf() < ResourceSpreadChance)
                    {
                        size++;
                    }
                }

                frontier.Clear();
                frontier.Add(seed);
                for (int placed = 0; placed < size && frontier.Count > 0;)
                {
                    int f = rng.RandiRange(0, frontier.Count - 1);
                    HexCell cell = frontier[f];
                    frontier[f] = frontier[^1];
                    frontier.RemoveAt(frontier.Count - 1);
                    if (!Fits(cell))
                    {
                        continue;
                    }
                    cell.SetResource(t, rng.RandiRange(amountMin, amountMax));
                    placed++;
                    for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
                    {
                        HexCell next = cell.GetNeighbor(d);
                        if (next != null && Fits(next))
                        {
                            frontier.Add(next);
                        }
                    }
                }
            }
        }
    }

    /// <summary>One small swamp patch per this many land cells.</summary>
    public int LandCellsPerSwamp = 120;

    public int SwampSizeMin = 2;
    public int SwampSizeMax = 6;

    /// <summary>
    /// Flood wet, warm grassland on a level plain. Digging one step beside
    /// a hill would turn its gentle slope into a two-step cliff.
    /// </summary>
    private void CreateSwamps()
    {
        var rng = new Rng { Seed = (ulong)Seed ^ 0x5A3Bul };
        int level = WaterLevel + BiomeBaseStep(1);
        bool CanFlood(HexCell cell)
        {
            if (cell.TerrainTypeIndex != 1 || cell.Elevation != level || cell.IsUnderwater || cell.HasRiver ||
                _climate[cell.Index].Moisture < MoistureBands[1] || DetermineTemperature(cell) < TemperatureBands[0])
            {
                return false;
            }
            for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell n = cell.GetNeighbor(d);
                if (n == null || n.ViewElevation != level || HexMetrics.IsMountainTerrain(n.TerrainTypeIndex) ||
                    (n.IsUnderwater && !n.IsSwamp))
                {
                    return false;
                }
            }
            return true;
        }

        var candidates = new List<HexCell>();
        int land = 0;
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            land += cell.IsUnderwater ? 0 : 1;
            if (CanFlood(cell))
            {
                candidates.Add(cell);
            }
        }
        int patches = land / LandCellsPerSwamp;
        var frontier = new List<HexCell>();
        for (int p = 0; p < patches && candidates.Count > 0; p++)
        {
            int pick = rng.RandiRange(0, candidates.Count - 1);
            HexCell seed = candidates[pick];
            candidates[pick] = candidates[^1];
            candidates.RemoveAt(candidates.Count - 1);
            if (seed.IsSwamp)
            {
                continue; // already swallowed by an earlier patch
            }
            int size = rng.RandiRange(SwampSizeMin, SwampSizeMax);
            frontier.Clear();
            frontier.Add(seed);
            for (int n = 0; n < size && frontier.Count > 0; n++)
            {
                int f = rng.RandiRange(0, frontier.Count - 1);
                HexCell cell = frontier[f];
                frontier[f] = frontier[^1];
                frontier.RemoveAt(frontier.Count - 1);
                cell.TerrainTypeIndex = 2;
                cell.PlantLevel = 0;
                cell.IsHill = false;
                cell.WaterLevel = level;
                cell.Elevation = level - 1;
                System.Diagnostics.Debug.Assert(cell.IsSwamp && !cell.HasRiver);
                for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell next = cell.GetNeighbor(d);
                    System.Diagnostics.Debug.Assert(next != null && next.ViewElevation == level &&
                        !HexMetrics.IsMountainTerrain(next.TerrainTypeIndex));
                    if (CanFlood(next) && !frontier.Contains(next))
                    {
                        frontier.Add(next);
                    }
                }
            }
        }
    }

    /// <summary>
    /// SetTerrainType paints everything underwater as sand, and several later
    /// passes (smoothing, pocket filling) lift some of those cells out of the
    /// water without repainting them. That left a third of the land as sand on
    /// cells whose climate says grass, which read as desert along every coast.
    /// Clothe all sand on land by its climate; true desert maps back to sand.
    /// </summary>
    private void ClotheEmergedSeabed()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (!cell.IsUnderwater && cell.TerrainTypeIndex == 0)
            {
                ApplyBiome(cell, BiomeAt(DetermineTemperature(cell), _climate[i].Moisture));
            }
        }
    }

    /// <summary>Factions on a map of the default 105x75 size; scaled with map area.</summary>
    public int FactionsPerDefaultMap = 3;

    /// <summary>How many cells around its capital a faction starts with (sea and lakes included).</summary>
    public int CapitalRadius = 2;

    /// <summary>Random sites tried per capital; the one farthest from the others wins.</summary>
    public int CapitalCandidates = 8;

    /// <summary>Capitals keep this many cells from the map's edge.</summary>
    public int CapitalRimMargin = 6;

    /// <summary>Land cells a capital needs within its radius (19 cells in all at radius 2): no specks of islands.</summary>
    public int CapitalMinLand = 13;

    // A capital may stand on bare ground or on building material (wood, stone, clay, marble), nothing else.
    private static bool OnlyBuildingResources(HexCell cell)
    {
        for (int t = 0; t < HexResources.Types.Length; t++)
        {
            if (cell.GetResource(t) > 0 && HexResources.Types[t].Category != ResourceCategory.Building)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>No mountain (rock or snow) may lie within this many steps of a capital.</summary>
    public int CapitalMountainClearance = 2;

    private static bool MountainWithin(HexCell center, int radius)
    {
        foreach (HexCell cell in CellsWithin(center, radius))
        {
            if (!cell.IsUnderwater && HexMetrics.IsMountainTerrain(cell.TerrainTypeIndex))
            {
                return true;
            }
        }
        return false;
    }

    private static int LandWithin(HexCell center, int radius)
    {
        int land = 0;
        foreach (HexCell cell in CellsWithin(center, radius))
        {
            land += cell.IsUnderwater ? 0 : 1;
        }
        return land;
    }

    private static HashSet<HexCell> CellsWithin(HexCell center, int radius)
    {
        var seen = new HashSet<HexCell> { center };
        var ring = new List<HexCell> { center };
        for (int r = 0; r < radius; r++)
        {
            var next = new List<HexCell>();
            foreach (HexCell cell in ring)
            {
                for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell n = cell.GetNeighbor(d);
                    if (n != null && seen.Add(n))
                    {
                        next.Add(n);
                    }
                }
            }
            ring = next;
        }
        return seen;
    }

    /// <summary>
    /// Found each faction's capital, a house (<see cref="HexCell.CapitalSpecialIndex"/>)
    /// on dry ground clear of mountains, with no river and no resource but building material
    /// (which the capital then uses up), the capitals spread well apart; every cell
    /// within <see cref="CapitalRadius"/> steps of a capital becomes that
    /// faction's territory.
    /// </summary>
    private void CreateTerritories()
    {
        var sites = new List<HexCell>();
        // The full rim margin left no site at all on maps like 20x15: shrink it with the map.
        int margin = Math.Min(CapitalRimMargin, Math.Min(Grid.CellCountXValue, Grid.CellCountZValue) / 5);
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            cell.Owner = 0;
            if (cell.SpecialIndex == HexCell.CapitalSpecialIndex)
            {
                cell.SpecialIndex = 0;
            }
            // Grass or sand only: no mountains, swamps or water, and no river (a
            // special can't sit on one). Away from the map's rim, which the
            // farthest-apart rule would otherwise always pick, and on land big
            // enough that most of the starting territory is dry.
            int x = i % Grid.CellCountXValue, z = i / Grid.CellCountXValue;
            bool nearRim = z < margin || z >= Grid.CellCountZValue - margin ||
                (!Grid.Wrapping && (x < margin || x >= Grid.CellCountXValue - margin));
            if (!nearRim && !cell.IsUnderwater && !cell.HasRiver && !cell.IsSpecial && cell.TerrainTypeIndex is 0 or 1 &&
                OnlyBuildingResources(cell) && LandWithin(cell, CapitalRadius) >= CapitalMinLand &&
                !MountainWithin(cell, CapitalMountainClearance))
            {
                sites.Add(cell);
            }
        }
        int factions = Math.Clamp(_cellCount * FactionsPerDefaultMap / (105 * 75), 1, HexTerritory.MaxFactions);
        factions = Math.Min(factions, sites.Count);
        if (factions == 0)
        {
            return;
        }

        var capitals = new List<HexCell> { sites[_rng.RandiRange(0, sites.Count - 1)] };
        // Best of a few random candidates rather than the farthest of all sites:
        // still well apart, but not always pinned to opposite corners.
        while (capitals.Count < factions)
        {
            HexCell farthest = null;
            int best = -1;
            for (int k = 0; k < CapitalCandidates; k++)
            {
                HexCell cell = sites[_rng.RandiRange(0, sites.Count - 1)];
                int nearest = int.MaxValue;
                foreach (HexCell capital in capitals)
                {
                    nearest = Math.Min(nearest, cell.Coordinates.DistanceTo(capital.Coordinates));
                }
                if (nearest > 0 && nearest > best) // 0: a capital already stands there
                {
                    best = nearest;
                    farthest = cell;
                }
            }
            if (farthest == null)
            {
                break;
            }
            capitals.Add(farthest);
        }

        // Breadth-first out to the radius: follows wrapping, and where two
        // capitals' reach would overlap the first to arrive keeps the cell.
        var frontier = new Queue<(HexCell cell, int depth)>();
        for (int f = 0; f < capitals.Count; f++)
        {
            capitals[f].SpecialIndex = HexCell.CapitalSpecialIndex;
            capitals[f].ClearResources(); // the town is built on it: whatever lay there is used up
            capitals[f].Owner = f + 1;
            frontier.Enqueue((capitals[f], 0));
        }
        while (frontier.Count > 0)
        {
            (HexCell cell, int depth) = frontier.Dequeue();
            if (depth == CapitalRadius)
            {
                continue;
            }
            for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell n = cell.GetNeighbor(d);
                if (n != null && n.Owner == 0)
                {
                    n.Owner = cell.Owner;
                    frontier.Enqueue((n, depth + 1));
                }
            }
        }
    }

    /// <summary>
    /// Drain lakes that sit too close to the sea.
    ///
    /// A lake cut off from the ocean by a cell or two of land does not read as
    /// geography, it reads as a mistake: at this scale the strip between them is
    /// a sliver, and the eye sees two bodies of water that ought obviously to be
    /// one. The same lake further inland, with room around it, reads as
    /// deliberate. So the rule is about separation, not about position.
    ///
    /// "Lake" means standing water the ocean cannot reach, which is found by
    /// flooding inwards from the drowned rim -- so this has to run after
    /// SinkMapEdge, when the rim is guaranteed to be water. Distance is counted
    /// in cells from the ocean, so a lake one cell of land away from the sea is
    /// at distance 2.
    ///
    /// A river that ended by pooling into a drained lake is left ending on dry
    /// ground, which is a state the grid already supports (HasRiverBeginOrEnd);
    /// a river that merely flowed *through* one carries on unaffected.
    /// </summary>
    private int[] RemoveCoastalLakes()
    {
        if (MinLakeDistanceFromCoast <= 0)
        {
            return null;
        }

        bool[] isOcean = MarkOcean();
        var queue = new Queue<int>();

        // Step outwards from the ocean over everything, so each cell knows
        // how far it is from open sea.
        var toOcean = new int[_cellCount];
        for (int i = 0; i < _cellCount; i++)
        {
            toOcean[i] = int.MaxValue;
            if (isOcean[i])
            {
                toOcean[i] = 0;
                queue.Enqueue(i);
            }
        }
        while (queue.Count > 0)
        {
            int index = queue.Dequeue();
            HexCell cell = Grid.GetCellByIndex(index);
            for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                if (neighbor == null || toOcean[neighbor.Index] != int.MaxValue)
                {
                    continue;
                }
                toOcean[neighbor.Index] = toOcean[index] + 1;
                queue.Enqueue(neighbor.Index);
            }
        }

        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (isOcean[i] || !cell.IsUnderwater || toOcean[i] > MinLakeDistanceFromCoast)
            {
                continue;
            }

            DrainCell(i);
        }
        return toOcean;
    }

    /// <summary>
    /// Fill in pockets of sea that are walled in by land on nearly every side.
    ///
    /// RemoveCoastalLakes asks whether a body of water is *connected* to the
    /// ocean, and that turned out to be the wrong question on its own. A single
    /// water cell wedged into the coast with four land neighbours and two water
    /// ones is connected -- so it is ocean, and that pass spares it -- but it
    /// reads on screen as exactly the thing this is all meant to prevent: a lake
    /// sitting a hex from the shoreline. Connectivity is the engine's view of it;
    /// shape is the player's. This pass covers the second.
    ///
    /// Two guards that are easy to miss:
    ///
    /// Rim cells are never filled. Filling one would put land back on the map's
    /// boundary and undo SinkMapEdge, which the border shelf depends on to have
    /// nothing tall at the edge.
    ///
    /// A cell a river empties into is never filled either, or the mouth is
    /// plugged and the river is left running into a hillside.
    ///
    /// Enclosed *lakes* are untouched, because the pass only ever considers
    /// ocean-connected cells. That distinction is what keeps a proper inland lake
    /// -- which by definition has six land neighbours and would otherwise be the
    /// most pocket-like cell on the map -- from being filled in.
    /// </summary>
    private void FillCoastalPockets()
    {
        int cellCountX = Grid.CellCountXValue;
        int cellCountZ = Grid.CellCountZValue;

        for (int pass = 0; pass < PocketFillPasses; pass++)
        {
            bool[] isOcean = MarkOcean();
            var fill = new List<int>();

            for (int z = 0; z < cellCountZ; z++)
            {
                for (int x = 0; x < cellCountX; x++)
                {
                    int i = z * cellCountX + x;
                    if (!isOcean[i])
                    {
                        continue;
                    }
                    if (z == 0 || z == cellCountZ - 1 || x == 0 || x == cellCountX - 1)
                    {
                        continue;
                    }

                    HexCell cell = Grid.GetCellByIndex(i);
                    int land = 0;
                    bool riverMouth = false;
                    for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
                    {
                        HexCell neighbor = cell.GetNeighbor(d);
                        if (neighbor == null || neighbor.IsUnderwater)
                        {
                            continue;
                        }
                        land += 1;
                        if (neighbor.HasOutgoingRiver &&
                            neighbor.GetNeighbor(neighbor.OutgoingRiver) == cell)
                        {
                            riverMouth = true;
                        }
                    }

                    if (land >= PocketLandNeighbors && !riverMouth)
                    {
                        fill.Add(i);
                    }
                }
            }

            if (fill.Count == 0)
            {
                break;
            }
            foreach (int i in fill)
            {
                DrainCell(i);
            }
        }
    }

    /// <summary>
    /// Drain every lake that comes too close to the map's edge.
    ///
    /// RemoveCoastalLakes measures a lake's distance to the *sea*, and that is
    /// the wrong ruler out here: a lake can be a healthy six cells from the
    /// nearest coast yet sit right up against the border, where the frame is the
    /// dominant feature next to it. Against the sea, a sliver of land reads as an
    /// accident; against the border, any lake at all reads as one -- crowded into
    /// the margin of the page.
    ///
    /// Judged and drained per whole lake: if any of its cells is within
    /// LakeFreeEdgeCells of the rim, the entire body goes. Draining only the
    /// offending cells would leave the remainder as a smaller lake with a
    /// chewed-off edge, which looks worse than either keeping or removing it.
    ///
    /// On a wrapping map only the north and south rims count -- east and west
    /// are not edges there.
    /// </summary>
    private void RemoveEdgeLakes()
    {
        if (LakeFreeEdgeCells <= 0)
        {
            return;
        }

        bool[] isOcean = MarkOcean();
        int cellCountX = Grid.CellCountXValue;
        int cellCountZ = Grid.CellCountZValue;

        var visited = new bool[_cellCount];
        var body = new List<int>();
        var queue = new Queue<int>();

        for (int start = 0; start < _cellCount; start++)
        {
            HexCell startCell = Grid.GetCellByIndex(start);
            if (visited[start] || isOcean[start] || !startCell.IsUnderwater)
            {
                continue;
            }

            // Collect this lake and its closest approach to the rim.
            body.Clear();
            int rimDistance = int.MaxValue;
            visited[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int index = queue.Dequeue();
                body.Add(index);

                int x = index % cellCountX;
                int z = index / cellCountX;
                int d = Mathf.Min(z, cellCountZ - 1 - z);
                if (!Grid.Wrapping)
                {
                    d = Mathf.Min(d, Mathf.Min(x, cellCountX - 1 - x));
                }
                rimDistance = Mathf.Min(rimDistance, d);

                HexCell cell = Grid.GetCellByIndex(index);
                for (var dir = HexDirection.NE; dir <= HexDirection.NW; dir++)
                {
                    HexCell neighbor = cell.GetNeighbor(dir);
                    if (neighbor == null || visited[neighbor.Index] ||
                        !neighbor.IsUnderwater || isOcean[neighbor.Index])
                    {
                        continue;
                    }
                    visited[neighbor.Index] = true;
                    queue.Enqueue(neighbor.Index);
                }
            }

            if (rimDistance <= LakeFreeEdgeCells)
            {
                foreach (int index in body)
                {
                    DrainCell(index);
                }
            }
        }
    }

    /// <summary>
    /// Which standing water the ocean can actually reach, found by flooding
    /// inwards over water from the map's rim.
    ///
    /// Only meaningful once SinkMapEdge has drowned that rim. With land still
    /// sitting on the boundary the flood has nowhere to start along that stretch,
    /// and the sea behind it comes back classified as a lake.
    ///
    /// "Ocean" additionally means water standing at the world's base water level.
    /// CreateRivers builds pools with a *raised* WaterLevel (a pond the river
    /// pools into, or flows through, a step above its surroundings), and one of
    /// those can sit directly against open sea. Flooding on IsUnderwater alone
    /// walked straight into it, called it ocean, and thereby put it beyond the
    /// reach of every lake pass -- which is how a pond ended up perched on the
    /// coast one cell from the map's edge, its surface a step above the sea
    /// beside it, surviving every rule written to remove exactly that. Water
    /// higher than the sea is not the sea, whatever it touches.
    /// </summary>
    private bool[] MarkOcean()
    {
        var isOcean = new bool[_cellCount];
        var queue = new Queue<int>();
        int cellCountX = Grid.CellCountXValue;
        int cellCountZ = Grid.CellCountZValue;

        for (int z = 0; z < cellCountZ; z++)
        {
            for (int x = 0; x < cellCountX; x++)
            {
                if (z != 0 && z != cellCountZ - 1 && (Grid.Wrapping || (x != 0 && x != cellCountX - 1)))
                {
                    continue;
                }
                int i = z * cellCountX + x;
                HexCell cell = Grid.GetCellByIndex(i);
                if (cell.IsUnderwater && cell.WaterLevel == WaterLevel && !isOcean[i])
                {
                    isOcean[i] = true;
                    queue.Enqueue(i);
                }
            }
        }

        while (queue.Count > 0)
        {
            HexCell cell = Grid.GetCellByIndex(queue.Dequeue());
            for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                if (neighbor == null || !neighbor.IsUnderwater ||
                    neighbor.WaterLevel != WaterLevel || isOcean[neighbor.Index])
                {
                    continue;
                }
                isOcean[neighbor.Index] = true;
                queue.Enqueue(neighbor.Index);
            }
        }
        return isOcean;
    }

    /// <summary>Turn one water cell into the dry ground its neighbours imply.</summary>
    private void DrainCell(int index)
    {
        HexCell cell = Grid.GetCellByIndex(index);

        // Lift the bed to the lowest dry ground around it, never below sea level,
        // so the drained basin joins the land beside it instead of leaving a flat
        // plate at a level of its own.
        int target = int.MaxValue;
        for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell neighbor = cell.GetNeighbor(d);
            if (neighbor == null || neighbor.IsUnderwater)
            {
                continue;
            }
            target = Mathf.Min(target, neighbor.Elevation);
        }
        target = target == int.MaxValue ? WaterLevel : Mathf.Max(WaterLevel, target);

        // Undo any water level a river raised to pool here, or the cell floods
        // straight back the moment its elevation is set.
        cell.WaterLevel = WaterLevel;
        cell.Elevation = target;

        // SetTerrainType painted this sand while it was still a bed, so without
        // this the drained ground stays a desert blot in the grass.
        ApplyBiome(cell, BiomeAt(DetermineTemperature(cell), _climate[index].Moisture));
    }

    /// <summary>
    /// Force the outermost rings of cells under water, so land never reaches the
    /// map's boundary.
    ///
    /// The border shelf laps over the very edge of the grid and stands only just
    /// above the sea -- that is what lets it read as open ocean carrying on
    /// rather than as a wall around a box. It only works while nothing at the
    /// edge is taller than it. A land cell out there sits at
    /// elevation * ElevationStep, so from elevation 3 up it climbs straight
    /// through the shelf and hangs over it, showing the grid's raw sawtooth
    /// outline and the underside of the terrain mesh.
    ///
    /// MapBorderX/Z do not cover this. They inset the *region rectangles*, which
    /// only keeps the chunk centres that seed land away from the boundary; the
    /// land grown from those centres still spreads outwards to it. That is why
    /// their own summary promises land "rarely" touches the border. This makes it
    /// never, which is the property the shelf actually depends on.
    ///
    /// A wrapping map has no east or west edge to protect, so only the north and
    /// south rims are drowned there.
    /// </summary>
    private void SinkMapEdge()
    {
        if (MapEdgeWaterRings <= 0)
        {
            return;
        }

        int cellCountX = Grid.CellCountXValue;
        int cellCountZ = Grid.CellCountZValue;
        for (int z = 0; z < cellCountZ; z++)
        {
            bool edgeRow = z < MapEdgeWaterRings || z >= cellCountZ - MapEdgeWaterRings;
            for (int x = 0; x < cellCountX; x++)
            {
                bool edge = edgeRow;
                if (!Grid.Wrapping)
                {
                    edge |= x < MapEdgeWaterRings || x >= cellCountX - MapEdgeWaterRings;
                }
                if (!edge)
                {
                    continue;
                }

                HexCell cell = Grid.GetCellByIndex(z * cellCountX + x);
                // Always normalise the rim's water level, even on cells already
                // underwater: a river-raised pool on the rim would otherwise keep
                // standing above the sea, and MarkOcean -- which rightly refuses
                // to call raised water "ocean" -- could not start its flood there.
                cell.WaterLevel = WaterLevel;
                if (cell.Elevation < cell.WaterLevel)
                {
                    continue;
                }

                cell.Elevation = cell.WaterLevel - 1;
                // Whatever the cell had grown while it was land would otherwise be
                // left standing in the sea. NormalizeSeabed clears plants and
                // repaints the terrain, but not these.
                cell.UrbanLevel = 0;
                cell.FarmLevel = 0;
                cell.SpecialIndex = 0;
            }
        }
    }

    /// <summary>
    /// Carve the map into the requested number of spawn rectangles. Splitting
    /// along straight lines is obvious but keeps the landmasses comparable in
    /// size; a single region gives the most organic result.
    /// </summary>
    private void CreateRegions()
    {
        if (_regions == null)
        {
            _regions = new List<MapRegion>();
        }
        else
        {
            _regions.Clear();
        }

        int cellCountX = Grid.CellCountXValue;
        int cellCountZ = Grid.CellCountZValue;

        // A wrapping map has no east/west edge to keep land away from, so the
        // X border only exists to hold neighbouring regions apart.
        int borderX = Grid.Wrapping ? RegionBorder : MapBorderX;
        MapRegion region;

        switch (RegionCount)
        {
            default:
                // One region spans the whole cylinder, so land may cross the seam.
                if (Grid.Wrapping)
                {
                    borderX = 0;
                }
                region.XMin = borderX;
                region.XMax = cellCountX - borderX;
                region.ZMin = MapBorderZ;
                region.ZMax = cellCountZ - MapBorderZ;
                _regions.Add(region);
                break;

            case 2:
                if (_rng.Randf() < 0.5f)
                {
                    region.XMin = borderX;
                    region.XMax = cellCountX / 2 - RegionBorder;
                    region.ZMin = MapBorderZ;
                    region.ZMax = cellCountZ - MapBorderZ;
                    _regions.Add(region);
                    region.XMin = cellCountX / 2 + RegionBorder;
                    region.XMax = cellCountX - borderX;
                    _regions.Add(region);
                }
                else
                {
                    // Split north/south: nothing divides east from west, so land
                    // may wrap across the seam here too.
                    if (Grid.Wrapping)
                    {
                        borderX = 0;
                    }
                    region.XMin = borderX;
                    region.XMax = cellCountX - borderX;
                    region.ZMin = MapBorderZ;
                    region.ZMax = cellCountZ / 2 - RegionBorder;
                    _regions.Add(region);
                    region.ZMin = cellCountZ / 2 + RegionBorder;
                    region.ZMax = cellCountZ - MapBorderZ;
                    _regions.Add(region);
                }
                break;

            case 3:
                // A horizontal split would make these too narrow, so go vertical.
                region.XMin = borderX;
                region.XMax = cellCountX / 3 - RegionBorder;
                region.ZMin = MapBorderZ;
                region.ZMax = cellCountZ - MapBorderZ;
                _regions.Add(region);
                region.XMin = cellCountX / 3 + RegionBorder;
                region.XMax = cellCountX * 2 / 3 - RegionBorder;
                _regions.Add(region);
                region.XMin = cellCountX * 2 / 3 + RegionBorder;
                region.XMax = cellCountX - borderX;
                _regions.Add(region);
                break;

            case 4:
                // One region per map corner.
                region.XMin = borderX;
                region.XMax = cellCountX / 2 - RegionBorder;
                region.ZMin = MapBorderZ;
                region.ZMax = cellCountZ / 2 - RegionBorder;
                _regions.Add(region);
                region.XMin = cellCountX / 2 + RegionBorder;
                region.XMax = cellCountX - borderX;
                _regions.Add(region);
                region.ZMin = cellCountZ / 2 + RegionBorder;
                region.ZMax = cellCountZ - MapBorderZ;
                _regions.Add(region);
                region.XMin = borderX;
                region.XMax = cellCountX / 2 - RegionBorder;
                _regions.Add(region);
                break;
        }
    }

    private void CreateLand()
    {
        int landBudget = Mathf.RoundToInt(_cellCount * LandPercentage * 0.01f);
        _landCells = landBudget;

        // A high land percentage combined with large borders can be impossible to
        // satisfy, so cap the attempts rather than looping forever.
        for (int guard = 0; guard < 10000; guard++)
        {
            // Decide to sink once per pass so all regions stay balanced.
            bool sink = _rng.Randf() < SinkProbability;
            for (int i = 0; i < _regions.Count; i++)
            {
                MapRegion region = _regions[i];
                int chunkSize = _rng.RandiRange(ChunkSizeMin, ChunkSizeMax);
                if (sink)
                {
                    landBudget = SinkTerrain(chunkSize, landBudget, region);
                }
                else
                {
                    landBudget = RaiseTerrain(chunkSize, landBudget, region);
                    if (landBudget == 0)
                    {
                        return;
                    }
                }
            }
        }

        if (landBudget > 0)
        {
            Console.Error.WriteLine($"Failed to use up {landBudget} land budget.");
            _landCells -= landBudget;
        }
    }

    /// <summary>Push a blob of cells up, spending budget for every cell that breaches the surface.</summary>
    private int RaiseTerrain(int chunkSize, int budget, MapRegion region)
    {
        _searchFrontierPhase += 1;
        HexCell firstCell = GetRandomCell(region);
        firstCell.SearchPhase = _searchFrontierPhase;
        firstCell.Distance = 0;
        firstCell.SearchHeuristic = 0;
        _searchFrontier.Enqueue(firstCell);

        HexCoordinates center = firstCell.Coordinates;
        int rise = _rng.Randf() < HighRiseProbability ? 2 : 1;
        int size = 0;

        while (size < chunkSize && _searchFrontier.Count > 0)
        {
            HexCell current = _searchFrontier.Dequeue();
            int originalElevation = current.Elevation;
            int newElevation = originalElevation + rise;
            if (newElevation > ElevationMaximum)
            {
                // Grow around areas that already peaked instead of over them.
                continue;
            }
            current.Elevation = newElevation;

            if (originalElevation < WaterLevel && newElevation >= WaterLevel && --budget == 0)
            {
                break;
            }
            size += 1;

            EnqueueNeighbors(current, center);
        }

        _searchFrontier.Clear();
        return budget;
    }

    /// <summary>Pull a blob of cells down; land lost below the surface refunds budget.</summary>
    private int SinkTerrain(int chunkSize, int budget, MapRegion region)
    {
        _searchFrontierPhase += 1;
        HexCell firstCell = GetRandomCell(region);
        firstCell.SearchPhase = _searchFrontierPhase;
        firstCell.Distance = 0;
        firstCell.SearchHeuristic = 0;
        _searchFrontier.Enqueue(firstCell);

        HexCoordinates center = firstCell.Coordinates;
        int sink = _rng.Randf() < HighRiseProbability ? 2 : 1;
        int size = 0;

        while (size < chunkSize && _searchFrontier.Count > 0)
        {
            HexCell current = _searchFrontier.Dequeue();
            int originalElevation = current.Elevation;
            int newElevation = originalElevation - sink;
            if (newElevation < ElevationMinimum)
            {
                continue;
            }
            current.Elevation = newElevation;

            if (originalElevation >= WaterLevel && newElevation < WaterLevel)
            {
                budget += 1;
            }
            size += 1;

            EnqueueNeighbors(current, center);
        }

        _searchFrontier.Clear();
        return budget;
    }

    /// <summary>
    /// Queue every not-yet-visited neighbor, prioritized by distance from the
    /// chunk's center so it grows as a blob rather than a line. The jittered
    /// heuristic delays some cells, roughening the outline.
    /// </summary>
    private void EnqueueNeighbors(HexCell current, HexCoordinates center)
    {
        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell neighbor = current.GetNeighbor(d);
            if (neighbor != null && neighbor.SearchPhase < _searchFrontierPhase)
            {
                neighbor.SearchPhase = _searchFrontierPhase;
                neighbor.Distance = neighbor.Coordinates.DistanceTo(center);
                neighbor.SearchHeuristic = _rng.Randf() < JitterProbability ? 1 : 0;
                _searchFrontier.Enqueue(neighbor);
            }
        }
    }

    /// <summary>
    /// Grind down cliffs until only the configured share of them remains. Eroded
    /// material is not destroyed but deposited on a neighbor at the cliff's foot,
    /// so the total landmass is roughly conserved while the terrain smooths out.
    /// </summary>
    private void ErodeLand()
    {
        List<HexCell> erodibleCells = ListPool<HexCell>.Get();
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (IsErodible(cell))
            {
                erodibleCells.Add(cell);
            }
        }

        int targetErodibleCount = (int)(erodibleCells.Count * (100 - ErosionPercentage) * 0.01f);

        while (erodibleCells.Count > targetErodibleCount)
        {
            int index = _rng.RandiRange(0, erodibleCells.Count - 1);
            HexCell cell = erodibleCells[index];
            HexCell targetCell = GetErosionTarget(cell);

            cell.Elevation -= 1;
            targetCell.Elevation += 1;

            if (!IsErodible(cell))
            {
                // Order is irrelevant, so swap in the tail instead of shifting.
                erodibleCells[index] = erodibleCells[^1];
                erodibleCells.RemoveAt(erodibleCells.Count - 1);
            }

            // Lowering the cell can expose new cliffs around it. A neighbor exactly
            // two steps above it is necessarily erodible now.
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                if (neighbor != null &&
                    neighbor.Elevation == cell.Elevation + 2 &&
                    !erodibleCells.Contains(neighbor))
                {
                    erodibleCells.Add(neighbor);
                }
            }

            if (IsErodible(targetCell) && !erodibleCells.Contains(targetCell))
            {
                erodibleCells.Add(targetCell);
            }

            // Raising the target can retire cliffs around it. Only a neighbor now
            // exactly one step above it can have stopped being erodible, and such a
            // cell was certainly in the list already.
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = targetCell.GetNeighbor(d);
                if (neighbor != null && neighbor != cell &&
                    neighbor.Elevation == targetCell.Elevation + 1 &&
                    !IsErodible(neighbor))
                {
                    erodibleCells.Remove(neighbor);
                }
            }
        }

        ListPool<HexCell>.Add(erodibleCells);
    }

    /// <summary>A cell is erodible when it tops a cliff: some neighbor sits 2+ steps below.</summary>
    private static bool IsErodible(HexCell cell)
    {
        int erodibleElevation = cell.Elevation - 2;
        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell neighbor = cell.GetNeighbor(d);
            if (neighbor != null && neighbor.Elevation <= erodibleElevation)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Pick a random cell at the foot of one of this cell's cliffs.</summary>
    private HexCell GetErosionTarget(HexCell cell)
    {
        List<HexCell> candidates = ListPool<HexCell>.Get();
        int erodibleElevation = cell.Elevation - 2;
        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell neighbor = cell.GetNeighbor(d);
            if (neighbor != null && neighbor.Elevation <= erodibleElevation)
            {
                candidates.Add(neighbor);
            }
        }
        HexCell target = candidates[_rng.RandiRange(0, candidates.Count - 1)];
        ListPool<HexCell>.Add(candidates);
        return target;
    }

    /// <summary>
    /// Run a simplified water cycle: water evaporates into clouds, clouds drift
    /// (biased by the prevailing wind) and rain out, and the resulting moisture
    /// drains downhill and seeps sideways. Only a partial cycle — waterbodies are
    /// an infinite source — but it produces believable wet and arid regions.
    /// </summary>
    private void CreateClimate()
    {
        _climate.Clear();
        _nextClimate.Clear();

        var initialData = new ClimateData { Moisture = StartingMoisture };
        var clearData = new ClimateData();
        for (int i = 0; i < _cellCount; i++)
        {
            _climate.Add(initialData);
            _nextClimate.Add(clearData);
        }

        // Enough cycles for moisture to reach deep inland.
        for (int cycle = 0; cycle < 40; cycle++)
        {
            for (int i = 0; i < _cellCount; i++)
            {
                EvolveClimate(i);
            }
            // Cells are evolved into a second buffer and swapped, so the whole map
            // advances in lockstep instead of leaking a cycle's changes westward.
            (_climate, _nextClimate) = (_nextClimate, _climate);
        }
    }

    private void EvolveClimate(int cellIndex)
    {
        HexCell cell = Grid.GetCellByIndex(cellIndex);
        ClimateData cellClimate = _climate[cellIndex];

        if (cell.IsUnderwater)
        {
            cellClimate.Moisture = 1f;
            cellClimate.Clouds += EvaporationFactor;
        }
        else
        {
            float evaporation = cellClimate.Moisture * EvaporationFactor;
            cellClimate.Moisture -= evaporation;
            cellClimate.Clouds += evaporation;
        }

        float precipitation = cellClimate.Clouds * PrecipitationFactor;
        cellClimate.Clouds -= precipitation;
        cellClimate.Moisture += precipitation;

        // Air holds less water the higher it goes, so tall cells force the excess
        // to rain out before clouds can pass — this is what casts rain shadows.
        float cloudMaximum = 1f - cell.ViewElevation / (ElevationMaximum + 1f);
        if (cellClimate.Clouds > cloudMaximum)
        {
            cellClimate.Moisture += cellClimate.Clouds - cloudMaximum;
            cellClimate.Clouds = cloudMaximum;
        }

        HexDirection mainDispersalDirection = WindDirection.Opposite();
        float cloudDispersal = cellClimate.Clouds * (1f / (5f + WindStrength));
        float runoff = cellClimate.Moisture * RunoffFactor * (1f / 6f);
        float seepage = cellClimate.Moisture * SeepageFactor * (1f / 6f);

        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell neighbor = cell.GetNeighbor(d);
            if (neighbor == null)
            {
                continue;
            }

            ClimateData neighborClimate = _nextClimate[neighbor.Index];
            neighborClimate.Clouds += d == mainDispersalDirection
                ? cloudDispersal * WindStrength
                : cloudDispersal;

            // Water flows downhill, and spreads across flat ground.
            int elevationDelta = neighbor.ViewElevation - cell.ViewElevation;
            if (elevationDelta < 0)
            {
                cellClimate.Moisture -= runoff;
                neighborClimate.Moisture += runoff;
            }
            else if (elevationDelta == 0)
            {
                cellClimate.Moisture -= seepage;
                neighborClimate.Moisture += seepage;
            }

            _nextClimate[neighbor.Index] = neighborClimate;
        }

        ClimateData nextCellClimate = _nextClimate[cellIndex];
        nextCellClimate.Moisture += cellClimate.Moisture;
        if (nextCellClimate.Moisture > 1f)
        {
            nextCellClimate.Moisture = 1f;
        }
        _nextClimate[cellIndex] = nextCellClimate;
        _climate[cellIndex] = new ClimateData();
    }

    /// <summary>
    /// Lay mountains down as ranges rather than letting them emerge from climate.
    /// Each range walks from a random inland cell along a heading that only ever
    /// veers one step at a time, which is what produces a continuous ridge instead
    /// of a blotch, and its width swells in the middle and tapers at both ends so
    /// the range reads as a spine with foothills.
    /// </summary>
    private void CreateMountainRanges()
    {
        int landCells = 0;
        for (int i = 0; i < _cellCount; i++)
        {
            if (!Grid.GetCellByIndex(i).IsUnderwater)
            {
                landCells++;
            }
        }
        if (landCells == 0 || _regions.Count == 0)
        {
            return;
        }

        int target = Mathf.RoundToInt(landCells * MountainPercentage * 0.01f);
        int placed = 0;
        _rangeStarts.Clear();
        BuildMountainSectors();

        // A range can fail to start (open sea, or already mountainous), so cap the
        // attempts instead of looping until the target is met. Shorter, thinner
        // ranges each place fewer cells, so the budget needs more of them.
        int attempts = 500;
        while (placed < target && attempts-- > 0)
        {
            HexCell start = FindRangeStart();
            if (start == null)
            {
                continue;
            }
            var heading = (HexDirection)_rng.RandiRange(0, 5);
            int length = _rng.RandiRange(RangeLengthMin, RangeLengthMax);
            placed += CarveRange(start, heading, length, target - placed);
        }
    }

    /// <summary>
    /// Split the union of every land region into a MountainSectorsX x
    /// MountainSectorsZ grid, and prepare a shuffled cyclic order to visit them
    /// in. A sector this coarse gives it a real chance of holding a whole range,
    /// while still being fine enough that a handful of ranges cover most of the
    /// map's breadth rather than a handful of its cells.
    /// </summary>
    private void BuildMountainSectors()
    {
        _mountainSectors.Clear();
        _mountainSectorOrder.Clear();
        _mountainSectorCursor = 0;

        int xMin = int.MaxValue, xMax = int.MinValue, zMin = int.MaxValue, zMax = int.MinValue;
        foreach (MapRegion r in _regions)
        {
            xMin = Mathf.Min(xMin, r.XMin);
            xMax = Mathf.Max(xMax, r.XMax);
            zMin = Mathf.Min(zMin, r.ZMin);
            zMax = Mathf.Max(zMax, r.ZMax);
        }

        for (int sz = 0; sz < MountainSectorsZ; sz++)
        {
            int z0 = zMin + (zMax - zMin) * sz / MountainSectorsZ;
            int z1 = zMin + (zMax - zMin) * (sz + 1) / MountainSectorsZ;
            for (int sx = 0; sx < MountainSectorsX; sx++)
            {
                int x0 = xMin + (xMax - xMin) * sx / MountainSectorsX;
                int x1 = xMin + (xMax - xMin) * (sx + 1) / MountainSectorsX;
                if (x1 > x0 && z1 > z0)
                {
                    _mountainSectors.Add(new MapRegion { XMin = x0, XMax = x1, ZMin = z0, ZMax = z1 });
                }
            }
        }

        for (int i = 0; i < _mountainSectors.Count; i++)
        {
            _mountainSectorOrder.Add(i);
        }
        ShuffleInPlace(_mountainSectorOrder);
    }

    private void ShuffleInPlace(List<int> values)
    {
        for (int i = values.Count - 1; i > 0; i--)
        {
            int j = _rng.RandiRange(0, i);
            (values[i], values[j]) = (values[j], values[i]);
        }
    }

    /// <summary>The next sector in the shuffled visiting order, reshuffling once a full lap completes.</summary>
    private MapRegion NextMountainSector()
    {
        if (_mountainSectorCursor >= _mountainSectorOrder.Count)
        {
            ShuffleInPlace(_mountainSectorOrder);
            _mountainSectorCursor = 0;
        }
        return _mountainSectors[_mountainSectorOrder[_mountainSectorCursor++]];
    }

    /// <summary>
    /// A land cell that isn't mountain yet, to anchor a range on, at least
    /// RangeMinSpacing away from every earlier range's start.
    ///
    /// Tries the next sector in the shuffled visiting order first, so
    /// consecutive ranges are steered to different parts of the map rather than
    /// landing wherever independent random picks happen to fall -- that alone is
    /// what used to leave whole quarters of the map bare while others got three
    /// ranges. Only once that sector turns up nothing legal does the search
    /// widen to the full region, so a sector that is mostly ocean or already
    /// full doesn't stall the whole pass.
    /// </summary>
    private HexCell FindRangeStart()
    {
        HexCell fallback = null;
        MapRegion sector = NextMountainSector();

        for (int pass = 0; pass < 2; pass++)
        {
            // Pass 0 searches the assigned sector; pass 1 falls back to the
            // whole map only if the sector had nothing usable.
            MapRegion region = pass == 0 ? sector : _regions[_rng.RandiRange(0, _regions.Count - 1)];
            int tries = pass == 0 ? 30 : 40;

            for (int i = 0; i < tries; i++)
            {
                HexCell cell = GetRandomCell(region);
                if (cell.IsUnderwater || IsMountain(cell.TerrainTypeIndex))
                {
                    continue;
                }
                fallback ??= cell;

                bool farEnough = true;
                foreach (HexCoordinates start in _rangeStarts)
                {
                    if (cell.Coordinates.DistanceTo(start) < RangeMinSpacing)
                    {
                        farEnough = false;
                        break;
                    }
                }
                if (farEnough)
                {
                    _rangeStarts.Add(cell.Coordinates);
                    return cell;
                }
            }
        }

        if (fallback != null)
        {
            _rangeStarts.Add(fallback.Coordinates);
        }
        return fallback;
    }

    /// <summary>Walk one ridge, painting its cross-section. Returns cells converted.</summary>
    private int CarveRange(HexCell start, HexDirection heading, int length, int budget)
    {
        HexCell cell = start;
        int placed = 0;

        for (int step = 0; step < length && cell != null && placed < budget; step++)
        {
            // Swell towards the middle, taper to a single cell at either end.
            float along = length > 1 ? (float)step / (length - 1) : 0.5f;
            int width = Mathf.Max(1, Mathf.RoundToInt(RangeWidth * Mathf.Sin(along * Mathf.Pi)));
            placed += PaintRidge(cell, heading, width, budget - placed);

            // Veer at most one direction per step; sharper turns would break the
            // ridge into disconnected clumps.
            if (_rng.Randf() < RangeWanderProbability)
            {
                heading = _rng.Randf() < 0.5f ? heading.Previous() : heading.Next();
            }

            HexCell next = cell.GetNeighbor(heading);
            if (next == null || next.IsUnderwater)
            {
                break; // ranges stop at the coast
            }
            cell = next;
        }
        return placed;
    }

    /// <summary>
    /// Paint one cross-section of a ridge: <paramref name="width"/> cells laid
    /// across the walk, not a ring around it. A ring flood can only produce odd
    /// widths — 1, 3, 5 — because it always takes whole rings, which is why the
    /// range used to be three cells thick with no way to ask for two.
    ///
    /// Cells are added to alternating sides of the walked line, stepping along
    /// the two headings closest to perpendicular so the section stays square to
    /// the ridge rather than trailing behind it.
    /// </summary>
    private int PaintRidge(HexCell center, HexDirection heading, int width, int budget)
    {
        int placed = PaintMountainCell(center, budget);

        HexCell left = center;
        HexCell right = center;
        HexDirection leftward = heading.Next().Next();
        HexDirection rightward = heading.Previous().Previous();

        for (int i = 1; i < width && placed < budget; i++)
        {
            if ((i & 1) == 1)
            {
                left = left?.GetNeighbor(leftward);
                placed += PaintMountainCell(left, budget - placed);
            }
            else
            {
                right = right?.GetNeighbor(rightward);
                placed += PaintMountainCell(right, budget - placed);
            }
        }
        return placed;
    }

    /// <summary>Turn one land cell into rock. Returns 1 if it converted.</summary>
    private int PaintMountainCell(HexCell cell, int budget)
    {
        if (cell == null || budget <= 0 || cell.IsUnderwater || IsMountain(cell.TerrainTypeIndex))
        {
            return 0;
        }
        cell.TerrainTypeIndex = 3; // rock
        cell.PlantLevel = 0;
        return 1;
    }

    /// <summary>
    /// Snow marks the interior of a range and nothing else: a mountain cell ends
    /// up white exactly when every neighbour is also mountain, and rock otherwise.
    ///
    /// This both strips snow that would show against grass, sand or water and
    /// grants it to enclosed rock, because climate alone almost never places snow
    /// precisely at a range's core — left to itself the rule erased snow entirely.
    /// </summary>
    private void RestrictSnowPeaks()
    {
        // Decide from the original layout, then apply, so one cell's change can't
        // disqualify the cell beside it within the same pass.
        var toSnow = new List<HexCell>();
        var toRock = new List<HexCell>();

        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (cell.IsUnderwater || !IsMountain(cell.TerrainTypeIndex))
            {
                continue;
            }

            bool enclosed = true;
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                if (neighbor == null || neighbor.IsUnderwater ||
                    !IsMountain(neighbor.TerrainTypeIndex))
                {
                    enclosed = false;
                    break;
                }
            }

            if (enclosed && cell.TerrainTypeIndex != 4)
            {
                toSnow.Add(cell);
            }
            else if (!enclosed && cell.TerrainTypeIndex == 4)
            {
                toRock.Add(cell);
            }
        }

        foreach (HexCell cell in toSnow)
        {
            cell.TerrainTypeIndex = 4;
            cell.PlantLevel = 0; // nothing grows on snow
        }
        foreach (HexCell cell in toRock)
        {
            cell.TerrainTypeIndex = 3;
        }
    }

    /// <summary>
    /// Hold mountains (rock and snow) to a share of the land. Excess is trimmed
    /// from the edges of the ranges inward, each cell taking on the commonest
    /// non-mountain biome beside it, so ranges shrink naturally instead of
    /// developing holes in the middle.
    /// </summary>
    private void CapMountains()
    {
        int landCells = 0;
        var mountains = new List<HexCell>();
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (cell.IsUnderwater)
            {
                continue;
            }
            landCells++;
            if (IsMountain(cell.TerrainTypeIndex))
            {
                mountains.Add(cell);
            }
        }

        int limit = Mathf.RoundToInt(landCells * MountainMaxPercentage * 0.01f);
        if (mountains.Count <= limit)
        {
            return;
        }

        // Each pass demotes the current outer rim; repeat until under the cap.
        int guard = mountains.Count + 1;
        while (mountains.Count > limit && guard-- > 0)
        {
            var rim = new List<HexCell>();
            foreach (HexCell cell in mountains)
            {
                if (HasNonMountainNeighbor(cell))
                {
                    rim.Add(cell);
                }
            }
            if (rim.Count == 0)
            {
                break; // fully enclosed by other mountains, nothing to erode
            }

            foreach (HexCell cell in rim)
            {
                if (mountains.Count <= limit)
                {
                    break;
                }
                DemoteToNeighborBiome(cell);
                mountains.Remove(cell);
            }
        }
    }

    private static bool IsMountain(int terrainType)
    {
        return terrainType == 3 || terrainType == 4; // rock, snow
    }

    private static bool HasNonMountainNeighbor(HexCell cell)
    {
        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell neighbor = cell.GetNeighbor(d);
            if (neighbor != null && !neighbor.IsUnderwater && !IsMountain(neighbor.TerrainTypeIndex))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Take on the commonest non-mountain biome next door, plants included.</summary>
    private void DemoteToNeighborBiome(HexCell cell)
    {
        var tally = new System.Collections.Generic.Dictionary<int, int>();
        int bestTerrain = 1; // grassland, if nothing better presents itself
        int bestCount = 0;
        int plant = 0;

        for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
        {
            HexCell neighbor = cell.GetNeighbor(d);
            if (neighbor == null || neighbor.IsUnderwater || IsMountain(neighbor.TerrainTypeIndex))
            {
                continue;
            }
            int terrain = neighbor.TerrainTypeIndex;
            tally.TryGetValue(terrain, out int count);
            tally[terrain] = ++count;
            if (count > bestCount)
            {
                bestCount = count;
                bestTerrain = terrain;
                plant = neighbor.PlantLevel;
            }
        }

        cell.TerrainTypeIndex = bestTerrain;
        cell.PlantLevel = plant;
    }

    /// <summary>
    /// Replace the generated relief with one flat plateau per biome, so height
    /// reads as "which biome is this" rather than as noise, with the occasional
    /// cell raised a single step to break the monotony as a hill.
    /// </summary>
    private void FlattenToBiomes()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            cell.IsHill = false;

            // Lakes carved by an earlier run have their own water level; leave
            // their basins alone or they stop being lakes.
            if (cell.WaterLevel != WaterLevel)
            {
                continue;
            }

            if (cell.IsUnderwater)
            {
                // A single shelf: there is no deep water, so the sea sits at one
                // depth and takes its colour from the shader rather than from
                // how far down the floor is.
                cell.Elevation = WaterLevel - 1;
                continue;
            }

            int baseElevation = WaterLevel + BiomeBaseStep(cell.TerrainTypeIndex);
            // Deserts get dunes at their own rate; everything else gets hills.
            float riseChance = cell.TerrainTypeIndex == 0 ? DuneProbability : HillProbability;
            if (_rng.Randf() < riseChance)
            {
                cell.Elevation = baseElevation + 1;
                cell.IsHill = true;
            }
            else
            {
                cell.Elevation = baseElevation;
            }
        }
    }

    /// <summary>
    /// Smooth land elevation transitions across neighboring cells so that mountains
    /// slope down gradually through foothills rather than dropping sharply.
    /// </summary>
    private void SmoothElevations()
    {
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < _cellCount; i++)
            {
                HexCell cell = Grid.GetCellByIndex(i);
                if (cell.IsUnderwater)
                {
                    continue;
                }

                for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell neighbor = cell.GetNeighbor(d);
                    if (neighbor == null)
                    {
                        continue;
                    }

                    if (cell.Elevation - neighbor.Elevation > 1)
                    {
                        neighbor.Elevation = cell.Elevation - 1;
                        if (neighbor.TerrainTypeIndex == 1) // grass
                        {
                            neighbor.IsHill = true;
                        }
                    }
                }
            }
        }
    }

    /// <summary>Steps above water for a biome, guarding against a short config array.</summary>
    private int BiomeBaseStep(int terrainType)
    {
        if (BiomeElevations == null || BiomeElevations.Length == 0)
        {
            return 1;
        }
        return BiomeElevations[Mathf.Clamp(terrainType, 0, BiomeElevations.Length - 1)];
    }

    /// <summary>
    /// Everything below water is sand, with nothing growing on it. Runs last
    /// because river-carved lakes submerge cells after their biome was chosen,
    /// which would otherwise leave grass sitting on a lake bed.
    ///
    /// Sand throughout, rather than rock in the deeps, is a rendering decision as
    /// much as a terrain one: the water shaders read the seabed through the
    /// shallows, and a pale uniform floor is what lets the depth gradient show as
    /// a change in the water rather than as a change in what lies under it.
    /// </summary>
    private void NormalizeSeabed()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (!cell.IsUnderwater)
            {
                continue;
            }

            cell.TerrainTypeIndex = 0; // sand
            cell.PlantLevel = 0;
        }
    }

    /// <summary>How many cells out from a river its valley is graded.</summary>
    public int ValleyWidth = 2;

    /// <summary>Elevation steps taken off the cells immediately beside a river.</summary>
    public int ValleyDepth = 2;

    /// <summary>
    /// Grade the ground around each river so the bank keeps descending past the
    /// cell the water is in.
    ///
    /// CarveStreamBed shapes the channel's own cross-section, but it can only
    /// work within the span V1..V3 -- half a solid edge, fixed by SolidFactor.
    /// A bank confined to that span is as wide as the constant can make it, and
    /// the descent still has to arrive at full terrain height by V1, because V1
    /// is shared with the neighbouring cell and the corner triangulation and
    /// cannot be moved from the mesh side without tearing the surface.
    ///
    /// So the widening is done here instead, as terrain rather than geometry:
    /// lower the neighbours themselves and V1 comes down with them, legitimately
    /// and on both sides of the shared edge at once. The mesh is never touched,
    /// so nothing about the watertightness argument changes.
    ///
    /// The drop follows a smoothstep falloff with distance rather than a flat
    /// amount per ring. A constant drop would terrace the valley -- each ring a
    /// step, with a visible rim where the grading stops. Smoothstep leaves both
    /// ends of the profile tangent: it departs the riverside cells gently and
    /// arrives at untouched terrain gently, so the valley has no rim to find.
    /// That curve across the rings, plus the concave channel from
    /// CarveStreamBed, is the whole bank shape.
    ///
    /// Mountain ridges and cells carrying a river keep their elevation,
    /// because the river's course was solved against those heights and the water
    /// must still run downhill. And no cell is taken below the river it is being
    /// graded towards, nor below its own water level -- otherwise the grading
    /// digs pits beside the channel and floods them, which is how you get lakes
    /// that the lake passes have already run and cannot clean up.
    /// </summary>
    private void CarveRiverValleys()
    {
        if (ValleyWidth < 1 || ValleyDepth < 1)
        {
            return;
        }

        var distance = new int[_cellCount];
        var floor = new int[_cellCount];
        var frontier = ListPool<HexCell>.Get();

        for (int i = 0; i < _cellCount; i++)
        {
            distance[i] = -1;
            HexCell cell = Grid.GetCellByIndex(i);
            if (!cell.IsUnderwater && cell.HasRiver)
            {
                distance[i] = 0;
                floor[i] = cell.Elevation;
                frontier.Add(cell);
            }
        }

        for (int head = 0; head < frontier.Count; head++)
        {
            HexCell cell = frontier[head];
            int d = distance[cell.Index];
            if (d >= ValleyWidth)
            {
                continue;
            }

            for (var dir = HexDirection.NE; dir <= HexDirection.NW; dir++)
            {
                HexCell neighbor = cell.GetNeighbor(dir);
                if (neighbor == null || neighbor.IsUnderwater || neighbor.HasRiver ||
                    HexMetrics.IsMountainTerrain(neighbor.TerrainTypeIndex))
                {
                    continue;
                }

                // A cell can touch several rivers at different heights, and the
                // one BFS happens to reach it from first is not necessarily the
                // highest. Take the highest, always: clamping to a lower river
                // would let the grading drop this cell below a different river
                // running right beside it, leaving that water perched above the
                // ground next to it with nothing holding it in.
                if (distance[neighbor.Index] != -1)
                {
                    floor[neighbor.Index] = Mathf.Max(floor[neighbor.Index], floor[cell.Index]);
                    continue;
                }

                distance[neighbor.Index] = d + 1;
                floor[neighbor.Index] = floor[cell.Index];
                frontier.Add(neighbor);
            }
        }

        for (int i = 0; i < _cellCount; i++)
        {
            int d = distance[i];
            if (d < 1)
            {
                continue;
            }

            HexCell cell = Grid.GetCellByIndex(i);
            float t = (float)(d - 1) / ValleyWidth;
            float falloff = 1f - t * t * (3f - 2f * t);
            int drop = Mathf.RoundToInt(ValleyDepth * falloff);
            if (drop < 1)
            {
                continue;
            }

            int limit = Mathf.Max(floor[i], cell.WaterLevel);
            for (HexDirection dir = HexDirection.NE; dir <= HexDirection.NW; dir++)
            {
                HexCell bankWater = cell.GetNeighbor(dir);
                if (bankWater != null && bankWater.IsUnderwater)
                {
                    limit = Mathf.Max(limit, bankWater.WaterLevel);
                }
            }
            int target = Mathf.Max(cell.Elevation - drop, limit);
            if (target < cell.Elevation)
            {
                cell.Elevation = target;
            }
        }

        ListPool<HexCell>.Add(frontier);
    }

    /// <summary>
    /// Keep a river's corridor clear of vegetation.
    ///
    /// This used to do the opposite -- riverbanks were made lusher, on the sound
    /// enough reasoning that water grows things. It reads badly here for a reason
    /// that has nothing to do with ecology: a river is cut into the ground, and
    /// the shape of that cut is the most sculpted thing on the map. Standing
    /// trees along it hide the bank exactly where the eye would otherwise read
    /// the valley, and a channel whose descent has been carefully eased is worth
    /// nothing if it is behind a hedge.
    ///
    /// Scoped to the cells the water actually crosses. Clearing the neighbours
    /// too was tried and stripped the valley bare -- a river through open ground
    /// reads as a canal, and the trees on the surrounding slopes are what give
    /// the eye the height to judge the cut against.
    ///
    /// Applied after the rivers exist, since the biome pass runs before them.
    /// </summary>
    private void ClearPlantsAlongRivers()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (cell.IsUnderwater || !cell.HasRiver)
            {
                continue;
            }

            cell.PlantLevel = 0;
        }
    }

    /// <summary>
    /// Trace drainage inland from open water, then seed the wet high ground.
    /// </summary>
    private void CreateRivers()
    {
        var drainage = new int[_cellCount];
        var clearance = new int[_cellCount];
        Array.Fill(drainage, _cellCount);
        Array.Fill(clearance, _cellCount);
        var queue = new Queue<HexCell>();
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (cell.IsUnderwater)
            {
                drainage[i] = 0;
                queue.Enqueue(cell);
            }
        }
        Spread(drainage, uphillOnly: true);

        var origins = new List<(HexCell cell, float score)>();
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            float weight = _climate[i].Moisture * (cell.Elevation - WaterLevel);
            if (weight > 0.8f && drainage[i] >= 2)
            {
                // Prefer long runs inland, but don't reward closed basins for having no outlet.
                int run = drainage[i] == _cellCount ? 2 : Math.Min(drainage[i], 10);
                origins.Add((cell, weight * _rng.RandfRange(0.5f, 1.5f) * run));
            }
        }
        origins.Sort((a, b) => b.score.CompareTo(a.score));

        int totalBudget = Mathf.RoundToInt(_landCells * RiverPercentage * 0.01f);
        int riverBudget = totalBudget;
        // Give empty regions their first river before filling smaller gaps.
        for (int pass = 2; pass >= 1 && riverBudget > 0; pass--)
        {
            foreach (var (origin, _) in origins)
            {
                if (riverBudget <= 0) break;
                if (drainage[origin.Index] < 2 * pass || clearance[origin.Index] <= pass * RiverOriginSpacing)
                {
                    continue;
                }
                riverBudget -= CreateRiver(origin, drainage, clearance);
                for (HexCell c = origin; c.HasRiver && clearance[c.Index] > 0; c = c.GetNeighbor(c.OutgoingRiver))
                {
                    clearance[c.Index] = 0;
                    queue.Enqueue(c);
                    if (!c.HasOutgoingRiver) break;
                }
                Spread(clearance, uphillOnly: false);
            }
        }

        void Spread(int[] distance, bool uphillOnly)
        {
            while (queue.TryDequeue(out HexCell cell))
            {
                int next = distance[cell.Index] + 1;
                if (!uphillOnly && next > Math.Max(3, 2 * RiverOriginSpacing)) continue;
                for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell n = cell.GetNeighbor(d);
                    if (n == null || distance[n.Index] <= next || (uphillOnly && n.Elevation < cell.ViewElevation))
                    {
                        continue;
                    }
                    distance[n.Index] = next;
                    queue.Enqueue(n);
                }
            }
        }

        // Some shortfall is normal and not worth reporting: RiverOriginSpacing
        // and the budget pull against each other, so the map usually runs out of
        // legal sources before it runs out of budget. Only say something when the
        // settings are so far apart that the map is nothing like what was asked
        // for, and name the knob that is actually binding.
        if (riverBudget * 2 > totalBudget)
        {
            Console.Error.WriteLine(
                $"Rivers cover {totalBudget - riverBudget} of the {totalBudget} cells " +
                $"RiverPercentage asked for; RiverOriginSpacing ({RiverOriginSpacing}) " +
                "left too few legal sources. Lower it or lower RiverPercentage.");
        }
    }

    /// <summary>Fewest cells a lake may have; smaller ones are grown, or drained if they cannot grow.</summary>
    public int MinLakeCells = 3;

    /// <summary>
    /// Grow every lake smaller than <see cref="MinLakeCells"/> to 3-4 cells.
    ///
    /// A river stuck in a hollow pools into that one cell, and so does the
    /// lake a river occasionally widens on its way, so every lake came out a
    /// single hex: a round pond once the shore is smoothed. Each small lake
    /// floods shore cells one at a time, always one touching the most cells
    /// of the lake already, so it grows into a compact cluster rather than a
    /// cross or a chain. A shore cell floods only when it stands exactly at
    /// the water level (its bed then drops one step, no pit) and every
    /// neighbour either belongs to this lake or stands at least that high, so
    /// the water never meets the sea or a lake at another level and never
    /// spills; mountains stay dry. A river through a flooded cell keeps
    /// flowing: lowering a cell never makes its links run uphill. A lake with
    /// no room to reach the minimum is drained. Own random stream, so the rest
    /// of a seeded map stays as it was.
    /// </summary>
    private void GrowLakes(int[] coastDistance)
    {
        var rng = new Rng { Seed = (ulong)Seed ^ 0x1A4Eul };
        var lake = new List<HexCell>();
        var shore = new List<HexCell>();
        var seen = new bool[_cellCount];
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell start = Grid.GetCellByIndex(i);
            if (seen[i] || !start.IsUnderwater)
            {
                continue;
            }

            int level = start.WaterLevel;
            lake.Clear();
            lake.Add(start);
            seen[i] = true;
            for (int head = 0; head < lake.Count; head++)
            {
                for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell n = lake[head].GetNeighbor(d);
                    if (n != null && !seen[n.Index] && n.IsUnderwater && n.WaterLevel == level)
                    {
                        seen[n.Index] = true;
                        lake.Add(n);
                    }
                }
            }
            int target = lake.Count < MinLakeCells ? MinLakeCells + rng.RandiRange(0, 1) : 0;
            while (lake.Count < target)
            {
                shore.Clear();
                int most = 0;
                foreach (HexCell cell in lake)
                {
                    for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                    {
                        HexCell n = cell.GetNeighbor(d);
                        if (n == null || shore.Contains(n) || !CanFlood(n, level))
                        {
                            continue;
                        }
                        int touching = 0;
                        for (HexDirection e = HexDirection.NE; e <= HexDirection.NW; e++)
                        {
                            HexCell m = n.GetNeighbor(e);
                            if (m != null && m.IsUnderwater && m.WaterLevel == level)
                            {
                                touching++;
                            }
                        }
                        if (touching > most)
                        {
                            most = touching;
                            shore.Clear();
                        }
                        if (touching == most)
                        {
                            shore.Add(n);
                        }
                    }
                }
                if (shore.Count == 0)
                {
                    break;
                }

                HexCell flooded = shore[rng.RandiRange(0, shore.Count - 1)];
                flooded.WaterLevel = level;
                flooded.Elevation = level - 1;
                seen[flooded.Index] = true;
                lake.Add(flooded);
            }

            if (lake.Count < MinLakeCells)
            {
                foreach (HexCell cell in lake)
                {
                    DrainCell(cell.Index);
                }
            }
            else if (level != WaterLevel)
            {
                LowerLakeBanks(lake, level);
            }
        }

        // A hill on the shore (or a foothill) stood two steps over the lake
        // bed, so the lake looked sunk into a pit. Bring every bank above the
        // water down to it, one step over the bed. Land behind a lowered bank
        // follows, a step per ring, so no cliff opens behind it; mountains
        // stay (their own rise covers the step). A bank is left as it was if
        // that would make any river run uphill.
        static void LowerLakeBanks(List<HexCell> lake, int level)
        {
            var plan = new Dictionary<HexCell, int>();
            var queue = new Queue<HexCell>();
            int Height(HexCell c) => plan.TryGetValue(c, out int e) ? e : c.Elevation;
            foreach (HexCell cell in lake)
            {
                for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell bank = cell.GetNeighbor(d);
                    if (bank == null || bank.IsUnderwater || bank.Elevation <= level ||
                        HexMetrics.IsMountainTerrain(bank.TerrainTypeIndex))
                    {
                        continue;
                    }
                    plan.Clear();
                    plan[bank] = level;
                    queue.Enqueue(bank);
                    while (queue.Count > 0)
                    {
                        HexCell c = queue.Dequeue();
                        for (HexDirection e = HexDirection.NE; e <= HexDirection.NW; e++)
                        {
                            HexCell n = c.GetNeighbor(e);
                            if (n != null && !n.IsUnderwater && !HexMetrics.IsMountainTerrain(n.TerrainTypeIndex) &&
                                Height(n) > plan[c] + 1)
                            {
                                plan[n] = plan[c] + 1;
                                queue.Enqueue(n);
                            }
                        }
                    }
                    bool rivers = true;
                    foreach ((HexCell c, int e) in plan)
                    {
                        if (c.HasOutgoingRiver)
                        {
                            HexCell to = c.GetNeighbor(c.OutgoingRiver);
                            rivers &= e >= Height(to) || c.WaterLevel == Height(to);
                        }
                        if (c.HasIncomingRiver)
                        {
                            HexCell from = c.GetNeighbor(c.IncomingRiver);
                            rivers &= Height(from) >= e || from.WaterLevel == e;
                        }
                    }
                    if (!rivers)
                    {
                        continue;
                    }
                    foreach ((HexCell c, int e) in plan)
                    {
                        c.Elevation = e;
                        c.IsHill = false;
                    }
                }
            }
        }

        bool CanFlood(HexCell cell, int level)
        {
            int x = cell.Index % Grid.CellCountXValue, z = cell.Index / Grid.CellCountXValue;
            if (coastDistance?[cell.Index] <= MinLakeDistanceFromCoast ||
                z <= LakeFreeEdgeCells || z >= Grid.CellCountZValue - 1 - LakeFreeEdgeCells ||
                (!Grid.Wrapping && (x <= LakeFreeEdgeCells || x >= Grid.CellCountXValue - 1 - LakeFreeEdgeCells)))
            {
                return false;
            }
            if (cell.IsUnderwater || cell.Elevation != level ||
                HexMetrics.IsMountainTerrain(cell.TerrainTypeIndex))
            {
                return false;
            }
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell n = cell.GetNeighbor(d);
                if (n == null)
                {
                    return false;
                }
                bool sameLake = n.IsUnderwater && lake.Contains(n);
                if (!sameLake && (n.IsUnderwater || n.Elevation < level))
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Join a river that ends on dry land to a river that starts in the cell next
    /// to it, so the map shows one long river instead of two with a one-hex gap.
    ///
    /// CreateRiver already flows into a neighbouring source when it can, but only
    /// downhill: a river stuck in a cell whose way down is taken (the lower
    /// neighbour already has the other river's incoming link) ends there, beside
    /// that river's source one step up. Lowering the source to the end's level
    /// opens the link; it is done only when the source's own outflow stays valid
    /// (its next cell is no higher than the end), and by at most one step, so no
    /// pit or cliff appears. A source that is the stuck river's own origin is
    /// skipped: linking it would close the river into a loop.
    ///
    /// Two ends or two sources side by side are left apart: a cell holds one
    /// incoming and one outgoing link, so joining them would mean reversing a
    /// whole river, uphill.
    /// </summary>
    private void JoinRiverEnds()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell end = Grid.GetCellByIndex(i);
            if (end.IsUnderwater || !end.HasIncomingRiver || end.HasOutgoingRiver)
            {
                continue;
            }

            HexCell origin = end;
            while (origin.HasIncomingRiver)
            {
                origin = origin.GetNeighbor(origin.IncomingRiver);
            }

            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell source = end.GetNeighbor(d);
                if (source == null || source.IsUnderwater || source.HasIncomingRiver || !source.HasOutgoingRiver)
                {
                    continue;
                }
                if (source == origin)
                {
                    continue;
                }

                if (source.Elevation > end.Elevation)
                {
                    HexCell next = source.GetNeighbor(source.OutgoingRiver);
                    bool outflowStays = next.Elevation <= end.Elevation || source.WaterLevel == next.Elevation;
                    if (source.Elevation - end.Elevation > 1 || !outflowStays)
                    {
                        continue;
                    }
                    source.Elevation = end.Elevation;
                }

                end.SetOutgoingRiver(d);
                break;
            }
        }
    }

    /// <summary>Run a river downhill from its origin. Returns how many cells it covers.</summary>
    private int CreateRiver(HexCell origin, int[] drainage, int[] clearance)
    {
        int length = 1;
        HexCell cell = origin;
        HexDirection direction = HexDirection.NE;
        bool justTurned = false;

        while (!cell.IsUnderwater)
        {
            int minNeighborElevation = int.MaxValue;
            float best = float.NegativeInfinity;
            HexDirection heading = direction;

            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                if (neighbor == null)
                {
                    continue;
                }
                if (neighbor.Elevation < minNeighborElevation)
                {
                    minNeighborElevation = neighbor.Elevation;
                }
                if (neighbor == origin || neighbor.HasIncomingRiver)
                {
                    continue;
                }
                int delta = neighbor.Elevation - cell.Elevation;
                if (delta > 0)
                {
                    continue; // rivers never flow uphill
                }

                // Running into the source of an existing river merges the two,
                // giving one long river instead of two short neighbours.
                if (neighbor.HasOutgoingRiver)
                {
                    cell.SetOutgoingRiver(d);
                    return length;
                }

                // The shortest downhill route guides the current across flats.
                // Allow lateral steps but avoid curling back along the last reach.
                if (length > 1 && (d == direction.Next2() || d == direction.Previous2()))
                {
                    continue;
                }
                int space = clearance[neighbor.Index];
                if (!neighbor.IsUnderwater && !HasRoom(neighbor))
                {
                    continue;
                }
                float score = _rng.RandfRange(0f, 4f)
                    + Math.Clamp(drainage[cell.Index] - drainage[neighbor.Index], -2, 1) * 0.95f
                    + (delta < 0 ? RiverDownhillBias : 0)
                    + (justTurned && d == direction ? 2f : 0f)
                    - Math.Max(0, 4 - space);
                if (score > best)
                {
                    best = score;
                    heading = d;
                }
            }

            if (float.IsNegativeInfinity(best))
            {
                if (length == 1)
                {
                    return 0; // never even left the origin
                }

                // Stuck in a hollow: pool into a lake rather than stopping dead.
                if (minNeighborElevation >= cell.Elevation)
                {
                    cell.WaterLevel = minNeighborElevation;
                    if (minNeighborElevation == cell.Elevation)
                    {
                        cell.Elevation = minNeighborElevation - 1;
                    }
                }
                break;
            }

            // Carry the new heading out of a bend instead of tracing a staircase.
            justTurned = length > 1 && direction != heading;
            direction = heading;
            cell.SetOutgoingRiver(direction);
            length += 1;

            // Occasionally widen the valley into a lake the river flows through.
            if (minNeighborElevation >= cell.Elevation &&
                _rng.Randf() < ExtraLakeProbability)
            {
                cell.WaterLevel = cell.Elevation;
                cell.Elevation -= 1;
            }

            cell = cell.GetNeighbor(direction);
        }

        return length;

        // Also check the unfinished river: it isn't in the clearance field yet.
        // Leave a dry hex between channels, except when flowing into another spring.
        bool HasRoom(HexCell candidate)
        {
            for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell n = candidate.GetNeighbor(d);
                if (n == null || n == cell || !n.HasRiver) continue;
                if (n == origin || n.HasIncomingRiver || n.Elevation > candidate.Elevation) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Temperature from latitude, cooled by altitude and roughened by noise.
    /// </summary>
    private float DetermineTemperature(HexCell cell)
    {
        float latitude = (float)cell.Coordinates.Z / Grid.CellCountZValue;
        if (Hemisphere == HemisphereMode.Both)
        {
            // Poles at both map edges, equator through the middle.
            latitude *= 2f;
            if (latitude > 1f)
            {
                latitude = 2f - latitude;
            }
        }
        else if (Hemisphere == HemisphereMode.North)
        {
            latitude = 1f - latitude;
        }

        float temperature = Mathf.Lerp(LowTemperature, HighTemperature, latitude);

        // Higher is colder. The +1 keeps even peaks from hitting absolute zero.
        temperature *= 1f - (cell.ViewElevation - WaterLevel) /
            (ElevationMaximum - WaterLevel + 1f);

        float jitter = HexMetrics.SampleNoise(cell.Position * 0.1f)[_temperatureJitterChannel];
        temperature += (jitter * 2f - 1f) * TemperatureJitter;
        return temperature;
    }

    /// <summary>
    /// Assign each cell a biome by cross-referencing its temperature and moisture
    /// in the biome matrix, then apply elevation- and coast-based tweaks that the
    /// matrix alone can't express.
    /// </summary>
    private void SetTerrainType()
    {
        _temperatureJitterChannel = _rng.RandiRange(0, 3);

        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            float temperature = DetermineTemperature(cell);
            float moisture = _climate[i].Moisture;

            if (!cell.IsUnderwater)
            {
                // Rivers don't exist yet at this point; BoostPlantsAlongRivers
                // thickens their banks once they've been carved.
                ApplyBiome(cell, BiomeAt(temperature, moisture));
            }
            else
            {
                // The seabed is sand everywhere, at every depth. NormalizeSeabed
                // enforces that again at the end of generation, once river-carved
                // lakes have submerged whatever else they were going to.
                cell.TerrainTypeIndex = 0;
            }
        }
    }

    /// <summary>
    /// The biome a temperature/moisture pair falls into. Split out of
    /// SetTerrainType so that ground uncovered afterwards -- a drained lake bed --
    /// is clothed by the same lookup rather than by a copy of it that can drift.
    /// </summary>
    private Biome BiomeAt(float temperature, float moisture)
    {
        int t = 0;
        for (; t < TemperatureBands.Length; t++)
        {
            if (temperature < TemperatureBands[t])
            {
                break;
            }
        }
        int m = 0;
        for (; m < MoistureBands.Length; m++)
        {
            if (moisture < MoistureBands[m])
            {
                break;
            }
        }
        return Biomes[t * 4 + m];
    }

    /// <summary>Paint a biome onto a cell, leaving mountain rock and snow alone.</summary>
    private static void ApplyBiome(HexCell cell, Biome biome)
    {
        if (!IsMountain(cell.TerrainTypeIndex))
        {
            cell.TerrainTypeIndex = biome.Terrain;
        }
        cell.PlantLevel = biome.Plant;
    }

    /// <summary>A random cell inside the region, used as a chunk's center.</summary>
    private HexCell GetRandomCell(MapRegion region)
    {
        return Grid.GetCellByOffset(
            _rng.RandiRange(region.XMin, region.XMax - 1),
            _rng.RandiRange(region.ZMin, region.ZMax - 1));
    }
}
