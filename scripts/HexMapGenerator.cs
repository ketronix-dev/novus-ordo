using System.Collections.Generic;
using Godot;

namespace NovusOrdo;

/// <summary>
/// Procedurally fills a fresh map with land. The world starts as an ocean floor
/// at a fixed water level; chunks of the floor are then pushed up (and sometimes
/// down) until the requested share of the map sits above water. Overlapping
/// chunks stack, which is what produces hills, cliffs and mountain ranges.
/// Kept separate from <see cref="HexGrid"/> so the algorithm can be swapped out.
/// </summary>
public partial class HexMapGenerator : Node
{
    public HexGrid Grid { get; set; }

    /// <summary>Chance for a cell to be pushed back in the queue, roughening chunk outlines. 0.5 is maximally jittery.</summary>
    [Export(PropertyHint.Range, "0,0.5")] public float JitterProbability = 0.25f;

    [Export(PropertyHint.Range, "20,200")] public int ChunkSizeMin = 30;
    [Export(PropertyHint.Range, "20,200")] public int ChunkSizeMax = 100;

    /// <summary>How much of the map should end up above water.</summary>
    [Export(PropertyHint.Range, "5,95")] public int LandPercentage = 50;

    /// <summary>Higher water levels need more stacked chunks to form land, so terrain gets more erratic.</summary>
    [Export(PropertyHint.Range, "1,5")] public int WaterLevel = 3;

    /// <summary>Chance a chunk rises two levels at once, which creates cliffs.</summary>
    [Export(PropertyHint.Range, "0,1")] public float HighRiseProbability = 0.25f;

    /// <summary>Chance a chunk sinks instead of rising. Kept below the rise chance so generation terminates.</summary>
    [Export(PropertyHint.Range, "0,0.4")] public float SinkProbability = 0.2f;

    [Export(PropertyHint.Range, "-4,0")] public int ElevationMinimum = -2;
    [Export(PropertyHint.Range, "6,10")] public int ElevationMaximum = 8;

    /// <summary>Cells kept clear of chunk centers along each map edge, so land rarely touches the border.</summary>
    [Export(PropertyHint.Range, "0,10")] public int MapBorderX = 5;
    [Export(PropertyHint.Range, "0,10")] public int MapBorderZ = 5;

    /// <summary>Spawn-free gap on each side of a region divide; regions end up twice this far apart.</summary>
    [Export(PropertyHint.Range, "0,10")] public int RegionBorder = 5;

    /// <summary>Separate landmasses to generate (continents).</summary>
    [Export(PropertyHint.Range, "1,4")] public int RegionCount = 1;

    /// <summary>Share of the initial cliffs to grind away. 100 removes them all.</summary>
    [Export(PropertyHint.Range, "0,100")] public int ErosionPercentage = 50;

    // --- Water cycle --------------------------------------------------------

    /// <summary>Moisture every land cell starts with, so maps aren't bone dry.</summary>
    [Export(PropertyHint.Range, "0,1")] public float StartingMoisture = 0.1f;

    /// <summary>Share of a cell's moisture that turns into clouds each cycle.</summary>
    [Export(PropertyHint.Range, "0,1")] public float EvaporationFactor = 0.5f;

    /// <summary>Share of a cell's clouds that falls as rain each cycle.</summary>
    [Export(PropertyHint.Range, "0,1")] public float PrecipitationFactor = 0.25f;

    /// <summary>Share of moisture draining to lower neighbors.</summary>
    [Export(PropertyHint.Range, "0,1")] public float RunoffFactor = 0.25f;

    /// <summary>Share of moisture spreading to equally high neighbors.</summary>
    [Export(PropertyHint.Range, "0,1")] public float SeepageFactor = 0.125f;

    /// <summary>Direction the prevailing wind blows *from*.</summary>
    [Export] public HexDirection WindDirection = HexDirection.NW;

    /// <summary>Cloud drift in the wind direction relative to the other five, creating rain shadows.</summary>
    [Export(PropertyHint.Range, "1,10")] public float WindStrength = 4f;

    // --- Rivers -------------------------------------------------------------

    /// <summary>Target share of land cells that should carry a river.</summary>
    [Export(PropertyHint.Range, "0,20")] public int RiverPercentage = 10;

    /// <summary>Chance a river carves a lake where the terrain allows it.</summary>
    [Export(PropertyHint.Range, "0,1")] public float ExtraLakeProbability = 0.25f;

    // --- Biome terracing ----------------------------------------------------

    /// <summary>
    /// Height of each biome's plateau, in steps above the water level, indexed by
    /// terrain type (0 sand, 1 grass, 2 mud, 3 stone, 4 snow). Terrain is flat
    /// within a biome and only steps between them.
    /// </summary>
    [Export] public int[] BiomeElevations = { 1, 1, 0, 3, 4 };

    /// <summary>Chance a land cell rises one step above its plateau, forming a hill.</summary>
    [Export(PropertyHint.Range, "0,0.5")] public float HillProbability = 0.07f;

    /// <summary>Chance a desert cell rises a step, forming a dune.</summary>
    [Export(PropertyHint.Range, "0,0.5")] public float DuneProbability = 0.12f;

    // --- Mountain ranges ----------------------------------------------------

    /// <summary>Share of land to cover with mountain ranges. The cap still applies on top.</summary>
    [Export(PropertyHint.Range, "0,40")] public int MountainPercentage = 14;

    /// <summary>
    /// Cells walked along a single range before it ends. Shorter ranges spend
    /// the same budget on more of them, which scatters mountains across the
    /// continents instead of banking them into one or two long spines.
    /// </summary>
    [Export(PropertyHint.Range, "4,60")] public int RangeLengthMin = 9;
    [Export(PropertyHint.Range, "4,60")] public int RangeLengthMax = 20;

    /// <summary>
    /// Cells across the range at its thickest point. Counted directly rather
    /// than as a radius, so even widths are reachable -- a radius can only ever
    /// paint 1, 3 or 5 cells across.
    /// </summary>
    [Export(PropertyHint.Range, "1,5")] public int RangeWidth = 2;

    /// <summary>
    /// Minimum hex distance between two ranges' start points. Independent random
    /// picks happily land two ranges next to each other and leave a whole shore
    /// bare by chance; enforcing spacing is what turns "randomly scattered" into
    /// "evenly scattered".
    /// </summary>
    [Export(PropertyHint.Range, "0,24")] public int RangeMinSpacing = 10;

    /// <summary>Chance per step that a range veers one direction off its heading.</summary>
    [Export(PropertyHint.Range, "0,1")] public float RangeWanderProbability = 0.15f;

    /// <summary>
    /// Ceiling on mountains — the rock and snow biomes — as a share of land, so a
    /// map stays navigable no matter how cold or dry the climate turned out.
    /// </summary>
    [Export(PropertyHint.Range, "0,100")] public int MountainMaxPercentage = 30;

    // --- Temperature --------------------------------------------------------

    /// <summary>Temperature at the poles.</summary>
    [Export(PropertyHint.Range, "0,1")] public float LowTemperature = 0f;

    /// <summary>Temperature at the equator.</summary>
    [Export(PropertyHint.Range, "0,1")] public float HighTemperature = 1f;

    public enum HemisphereMode { Both, North, South }

    /// <summary>Which hemisphere(s) the map spans, which decides where the equator falls.</summary>
    [Export] public HemisphereMode Hemisphere = HemisphereMode.Both;

    /// <summary>Random local temperature deviation, so the latitude gradient isn't obviously linear.</summary>
    [Export(PropertyHint.Range, "0,1")] public float TemperatureJitter = 0.1f;

    /// <summary>Reuse <see cref="Seed"/> instead of picking a new one, to regenerate the same map.</summary>
    [Export] public bool UseFixedSeed = false;

    /// <summary>Seed of the most recently generated map.</summary>
    [Export] public int Seed = 0;

    private int _cellCount;
    private HexCellPriorityQueue _searchFrontier;
    private int _searchFrontierPhase;
    private readonly RandomNumberGenerator _rng = new();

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

    private readonly List<HexDirection> _flowDirections = new();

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
    [Export] public float[] MoistureBands = { 0.28f, 0.42f, 0.85f };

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
    private static readonly Biome[] Biomes =
    {
        new(0, 0), new(1, 0), new(1, 0), new(1, 0),
        new(0, 0), new(1, 0), new(1, 1), new(1, 2),
        new(0, 0), new(1, 0), new(1, 1), new(1, 2),
        new(0, 0), new(1, 1), new(1, 2), new(1, 3),
    };

    public void GenerateMap(int x, int z)
    {
        GenerateMap(x, z, Grid?.Wrapping ?? false);
    }

    public void GenerateMap(int x, int z, bool wrapping)
    {
        if (Grid == null)
        {
            GD.PushError("HexMapGenerator has no grid.");
            return;
        }

        if (!UseFixedSeed)
        {
            // Combine values that change constantly so repeated calls differ,
            // then clear the sign bit to keep the displayed seed positive.
            Seed = (int)System.DateTime.Now.Ticks ^ (int)Time.GetTicksMsec();
            Seed &= int.MaxValue;
        }
        _rng.Seed = (ulong)Seed;

        _cellCount = x * z;
        Grid.CreateMap(x, z, wrapping);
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
        BoostPlantsAlongRivers();
        NormalizeSeabed();

        // Generation walks the same search fields the pathfinder uses, so rewind
        // them or unit pathfinding would see stale phases.
        for (int i = 0; i < _cellCount; i++)
        {
            Grid.GetCellByIndex(i).SearchPhase = 0;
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
            GD.PushWarning($"Failed to use up {landBudget} land budget.");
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
                    if (neighbor == null || neighbor.IsUnderwater)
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
    /// Anything below water is sand or rock, never a land biome. Runs last because
    /// river-carved lakes submerge cells after their biome was chosen, which would
    /// otherwise leave grass sitting on a lake bed.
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
            if (cell.TerrainTypeIndex != 0 && cell.TerrainTypeIndex != 3)
            {
                cell.TerrainTypeIndex = cell.Elevation < 0 ? 3 : 0;
                cell.PlantLevel = 0;
            }
        }
    }

    /// <summary>
    /// Riverbanks are lusher. Applied after the rivers exist, since the biome pass
    /// runs before them now.
    /// </summary>
    private void BoostPlantsAlongRivers()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (!cell.IsUnderwater && cell.HasRiver &&
                cell.TerrainTypeIndex != 4 && cell.PlantLevel < 3)
            {
                cell.PlantLevel += 1;
            }
        }
    }

    /// <summary>
    /// Seed rivers in cells that are both high and wet, then let them run downhill.
    /// Candidates are weighted by entering the pool up to four times, which biases
    /// origins towards the best spots without the cost of a real weighted pick.
    /// </summary>
    private void CreateRivers()
    {
        List<HexCell> riverOrigins = ListPool<HexCell>.Get();
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (cell.IsUnderwater)
            {
                continue;
            }

            ClimateData data = _climate[i];
            float weight = data.Moisture * (cell.Elevation - WaterLevel) /
                (ElevationMaximum - WaterLevel);
            if (weight > 0.75f)
            {
                riverOrigins.Add(cell);
                riverOrigins.Add(cell);
            }
            if (weight > 0.5f)
            {
                riverOrigins.Add(cell);
            }
            if (weight > 0.25f)
            {
                riverOrigins.Add(cell);
            }
        }

        int riverBudget = Mathf.RoundToInt(_landCells * RiverPercentage * 0.01f);
        while (riverBudget > 0 && riverOrigins.Count > 0)
        {
            int index = _rng.RandiRange(0, riverOrigins.Count - 1);
            int lastIndex = riverOrigins.Count - 1;
            HexCell origin = riverOrigins[index];
            riverOrigins[index] = riverOrigins[lastIndex];
            riverOrigins.RemoveAt(lastIndex);

            if (!origin.HasRiver)
            {
                // Spread rivers out: reject origins touching water or another
                // river, which would otherwise cluster and produce stubs.
                bool isValidOrigin = true;
                for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                {
                    HexCell neighbor = origin.GetNeighbor(d);
                    if (neighbor != null && (neighbor.HasRiver || neighbor.IsUnderwater))
                    {
                        isValidOrigin = false;
                        break;
                    }
                }
                if (isValidOrigin)
                {
                    riverBudget -= CreateRiver(origin);
                }
            }
        }

        if (riverBudget > 0)
        {
            GD.PushWarning("Failed to use up river budget.");
        }

        ListPool<HexCell>.Add(riverOrigins);
    }

    /// <summary>Run a river downhill from its origin. Returns how many cells it covers.</summary>
    private int CreateRiver(HexCell origin)
    {
        int length = 1;
        HexCell cell = origin;
        HexDirection direction = HexDirection.NE;

        while (!cell.IsUnderwater)
        {
            int minNeighborElevation = int.MaxValue;
            _flowDirections.Clear();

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

                if (delta < 0)
                {
                    // Strongly prefer flowing downhill.
                    _flowDirections.Add(d);
                    _flowDirections.Add(d);
                    _flowDirections.Add(d);
                }
                // Water has momentum, so avoid sharp turns.
                if (length == 1 || (d != direction.Next2() && d != direction.Previous2()))
                {
                    _flowDirections.Add(d);
                }
                _flowDirections.Add(d);
            }

            if (_flowDirections.Count == 0)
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

            direction = _flowDirections[_rng.RandiRange(0, _flowDirections.Count - 1)];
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

                Biome cellBiome = Biomes[t * 4 + m];

                // Rivers don't exist yet at this point; BoostPlantsAlongRivers
                // thickens their banks once they've been carved.

                cell.TerrainTypeIndex = cellBiome.Terrain;
                cell.PlantLevel = cellBiome.Plant;
            }
            else
            {
                int terrain;
                if (cell.Elevation == WaterLevel - 1)
                {
                    // Shallow coastal water: is it backed by a cliff?
                    int cliffs = 0;
                    for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
                    {
                        HexCell neighbor = cell.GetNeighbor(d);
                        if (neighbor != null && neighbor.Elevation - cell.WaterLevel > 0)
                        {
                            cliffs += 1;
                        }
                    }

                    // Everything below the surface is either sand or rock, so a
                    // cliff-backed shore is rocky and anything gentler is sand.
                    terrain = cliffs > 0 ? 3 : 0;
                }
                else if (cell.Elevation >= WaterLevel)
                {
                    terrain = 0; // a lake carved out above sea level
                }
                else if (cell.Elevation < 0)
                {
                    terrain = 3; // deep ocean floor
                }
                else
                {
                    terrain = 0; // sandy seabed
                }

                cell.TerrainTypeIndex = terrain;
            }
        }
    }

    /// <summary>A random cell inside the region, used as a chunk's center.</summary>
    private HexCell GetRandomCell(MapRegion region)
    {
        return Grid.GetCellByOffset(
            _rng.RandiRange(region.XMin, region.XMax - 1),
            _rng.RandiRange(region.ZMin, region.ZMax - 1));
    }
}
