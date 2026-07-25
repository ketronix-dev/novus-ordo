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

    public void GenerateMap(int x, int z)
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
        Grid.CreateMap(x, z);
        _searchFrontier ??= new HexCellPriorityQueue();

        for (int i = 0; i < _cellCount; i++)
        {
            Grid.GetCellByIndex(i).WaterLevel = WaterLevel;
        }

        CreateRegions();
        CreateLand();
        ErodeLand();
        CreateClimate();
        SetTerrainType();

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
        MapRegion region;

        switch (RegionCount)
        {
            default:
                region.XMin = MapBorderX;
                region.XMax = cellCountX - MapBorderX;
                region.ZMin = MapBorderZ;
                region.ZMax = cellCountZ - MapBorderZ;
                _regions.Add(region);
                break;

            case 2:
                if (_rng.Randf() < 0.5f)
                {
                    region.XMin = MapBorderX;
                    region.XMax = cellCountX / 2 - RegionBorder;
                    region.ZMin = MapBorderZ;
                    region.ZMax = cellCountZ - MapBorderZ;
                    _regions.Add(region);
                    region.XMin = cellCountX / 2 + RegionBorder;
                    region.XMax = cellCountX - MapBorderX;
                    _regions.Add(region);
                }
                else
                {
                    region.XMin = MapBorderX;
                    region.XMax = cellCountX - MapBorderX;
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
                region.XMin = MapBorderX;
                region.XMax = cellCountX / 3 - RegionBorder;
                region.ZMin = MapBorderZ;
                region.ZMax = cellCountZ - MapBorderZ;
                _regions.Add(region);
                region.XMin = cellCountX / 3 + RegionBorder;
                region.XMax = cellCountX * 2 / 3 - RegionBorder;
                _regions.Add(region);
                region.XMin = cellCountX * 2 / 3 + RegionBorder;
                region.XMax = cellCountX - MapBorderX;
                _regions.Add(region);
                break;

            case 4:
                // One region per map corner.
                region.XMin = MapBorderX;
                region.XMax = cellCountX / 2 - RegionBorder;
                region.ZMin = MapBorderZ;
                region.ZMax = cellCountZ / 2 - RegionBorder;
                _regions.Add(region);
                region.XMin = cellCountX / 2 + RegionBorder;
                region.XMax = cellCountX - MapBorderX;
                _regions.Add(region);
                region.ZMin = cellCountZ / 2 + RegionBorder;
                region.ZMax = cellCountZ - MapBorderZ;
                _regions.Add(region);
                region.XMin = MapBorderX;
                region.XMax = cellCountX / 2 - RegionBorder;
                _regions.Add(region);
                break;
        }
    }

    private void CreateLand()
    {
        int landBudget = Mathf.RoundToInt(_cellCount * LandPercentage * 0.01f);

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
    /// Pick a biome per cell from its moisture: snow for bone-dry, sand for arid,
    /// stone, then grass, and mud for soaked or submerged land. The thresholds are
    /// deliberately uneven — evenly spaced bands look nothing like nature.
    /// </summary>
    private void SetTerrainType()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            float moisture = _climate[i].Moisture;

            if (!cell.IsUnderwater)
            {
                if (moisture < 0.05f)
                {
                    cell.TerrainTypeIndex = 4; // snow
                }
                else if (moisture < 0.12f)
                {
                    cell.TerrainTypeIndex = 0; // sand
                }
                else if (moisture < 0.28f)
                {
                    cell.TerrainTypeIndex = 3; // stone
                }
                else if (moisture < 0.85f)
                {
                    cell.TerrainTypeIndex = 1; // grass
                }
                else
                {
                    cell.TerrainTypeIndex = 2; // mud
                }
            }
            else
            {
                cell.TerrainTypeIndex = 2; // mud
            }

            cell.SetMapData(moisture);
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
