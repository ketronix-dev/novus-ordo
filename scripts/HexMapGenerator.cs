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

    /// <summary>Reuse <see cref="Seed"/> instead of picking a new one, to regenerate the same map.</summary>
    [Export] public bool UseFixedSeed = false;

    /// <summary>Seed of the most recently generated map.</summary>
    [Export] public int Seed = 0;

    private int _cellCount;
    private HexCellPriorityQueue _searchFrontier;
    private int _searchFrontierPhase;
    private readonly RandomNumberGenerator _rng = new();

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

        CreateLand();
        SetTerrainType();

        // Generation walks the same search fields the pathfinder uses, so rewind
        // them or unit pathfinding would see stale phases.
        for (int i = 0; i < _cellCount; i++)
        {
            Grid.GetCellByIndex(i).SearchPhase = 0;
        }
    }

    private void CreateLand()
    {
        int landBudget = Mathf.RoundToInt(_cellCount * LandPercentage * 0.01f);

        // Guard against configurations that can never spend the budget (e.g. a
        // tiny elevation ceiling), so generation can't hang.
        int guard = _cellCount * 10;
        while (landBudget > 0 && guard-- > 0)
        {
            int chunkSize = _rng.RandiRange(ChunkSizeMin, ChunkSizeMax);
            landBudget = _rng.Randf() < SinkProbability
                ? SinkTerrain(chunkSize, landBudget)
                : RaiseTerrain(chunkSize, landBudget);
        }
    }

    /// <summary>Push a blob of cells up, spending budget for every cell that breaches the surface.</summary>
    private int RaiseTerrain(int chunkSize, int budget)
    {
        _searchFrontierPhase += 1;
        HexCell firstCell = GetRandomCell();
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
    private int SinkTerrain(int chunkSize, int budget)
    {
        _searchFrontierPhase += 1;
        HexCell firstCell = GetRandomCell();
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

    /// <summary>Stratify terrain by height so elevation is readable at a glance.</summary>
    private void SetTerrainType()
    {
        for (int i = 0; i < _cellCount; i++)
        {
            HexCell cell = Grid.GetCellByIndex(i);
            if (!cell.IsUnderwater)
            {
                cell.TerrainTypeIndex = cell.Elevation - cell.WaterLevel;
            }
        }
    }

    private HexCell GetRandomCell()
    {
        return Grid.GetCellByIndex(_rng.RandiRange(0, _cellCount - 1));
    }
}
