using Godot;
using System.Collections.Generic;
using System.Threading;

namespace NovusOrdo;

/// <summary>
/// Builds a rectangular map sized in chunks, creates and positions all cells,
/// and hands each cell to the chunk that owns its mesh.
/// </summary>
public partial class HexGrid : Node3D
{
    [Export] public int CellCountX = 20;
    [Export] public int CellCountZ = 15;

    [Export] public int Seed = 1234;
    [Export] public PackedScene UnitPrefab { get; set; }

    private readonly System.Collections.Generic.List<HexUnit> _units = new();

    private int _chunkCountX;
    private int _chunkCountZ;

    private HexCell[] _cells;
    private HexGridChunk[] _chunks;

    private int _cellCountX;
    private int _cellCountZ;

    private HexCellShaderData _cellShaderData;

    private int _searchFrontierPhase;
    private HexCellPriorityQueue _searchFrontier;
    
    private HexCell _currentPathFrom;
    private HexCell _currentPathTo;
    private bool _currentPathExists;

    // Exposed for the camera's bounds clamping.
    public int CellCountXValue => _cellCountX;
    public int CellCountZValue => _cellCountZ;

    public override void _Ready()
    {
        HexMetrics.InitializeNoise();
        HexMetrics.InitializeHashGrid(Seed);

        _cellShaderData = new HexCellShaderData();
        AddChild(_cellShaderData);

        CreateMap(CellCountX, CellCountZ);

        // Hide labels by default; the editor UI can toggle them on.
        ShowUI(false);
    }

    /// <summary>Recreate the whole map at the given cell dimensions.</summary>
    public bool CreateMap(int x, int z)
    {
        if (x <= 0 || x % HexMetrics.ChunkSizeX != 0 ||
            z <= 0 || z % HexMetrics.ChunkSizeZ != 0)
        {
            GD.PushError("Unsupported map size.");
            return false;
        }

        ClearPath();
        ClearUnits();

        // Destroy old chunks (and their cells/features).
        if (_chunks != null)
        {
            foreach (HexGridChunk chunk in _chunks)
            {
                chunk.QueueFree();
            }
        }

        _cellCountX = x;
        _cellCountZ = z;
        _chunkCountX = _cellCountX / HexMetrics.ChunkSizeX;
        _chunkCountZ = _cellCountZ / HexMetrics.ChunkSizeZ;

        CreateChunks();
        _cellShaderData.Initialize(_cellCountX, _cellCountZ);
        CreateCells();
        return true;
    }

    private void CreateChunks()
    {
        _chunks = new HexGridChunk[_chunkCountX * _chunkCountZ];
        for (int z = 0, i = 0; z < _chunkCountZ; z++)
        {
            for (int x = 0; x < _chunkCountX; x++)
            {
                var chunk = new HexGridChunk();
                _chunks[i++] = chunk;
                AddChild(chunk);
            }
        }
    }

    private void CreateCells()
    {
        _cells = new HexCell[_cellCountZ * _cellCountX];
        for (int z = 0, i = 0; z < _cellCountZ; z++)
        {
            for (int x = 0; x < _cellCountX; x++)
            {
                CreateCell(x, z, i++);
            }
        }
    }

    private void CreateCell(int x, int z, int i)
    {
        var position = new Vector3(
            (x + z * 0.5f - z / 2) * (HexMetrics.InnerRadius * 2f),
            0f,
            z * (HexMetrics.OuterRadius * 1.5f));

        var cell = new HexCell
        {
            Position = position,
            Coordinates = HexCoordinates.FromOffsetCoordinates(x, z),
            Index = i,
            ShaderData = _cellShaderData,
        };
        _cells[i] = cell;

        // Link to already-created neighbors (west and previous row).
        if (x > 0)
        {
            cell.SetNeighbor(HexDirection.W, _cells[i - 1]);
        }
        if (z > 0)
        {
            if ((z & 1) == 0)
            {
                cell.SetNeighbor(HexDirection.SE, _cells[i - _cellCountX]);
                if (x > 0)
                {
                    cell.SetNeighbor(HexDirection.SW, _cells[i - _cellCountX - 1]);
                }
            }
            else
            {
                cell.SetNeighbor(HexDirection.SW, _cells[i - _cellCountX]);
                if (x < _cellCountX - 1)
                {
                    cell.SetNeighbor(HexDirection.SE, _cells[i - _cellCountX + 1]);
                }
            }
        }

        AddCellToChunk(x, z, cell);

        cell.Elevation = 0;
    }

    private void AddCellToChunk(int x, int z, HexCell cell)
    {
        int chunkX = x / HexMetrics.ChunkSizeX;
        int chunkZ = z / HexMetrics.ChunkSizeZ;
        HexGridChunk chunk = _chunks[chunkX + chunkZ * _chunkCountX];

        int localX = x - chunkX * HexMetrics.ChunkSizeX;
        int localZ = z - chunkZ * HexMetrics.ChunkSizeZ;
        chunk.AddCell(localX + localZ * HexMetrics.ChunkSizeX, cell);
    }

    /// <summary>Return the cell under the given world-space position, or null.</summary>
    public HexCell GetCell(Vector3 position)
    {
        Vector3 local = ToLocal(position);
        HexCoordinates coordinates = HexCoordinates.FromPosition(local);
        return GetCell(coordinates);
    }



    /// <summary>Return the cell at the given axial coordinates, or null.</summary>
    public HexCell GetCell(HexCoordinates coordinates)
    {
        int z = coordinates.Z;
        if (z < 0 || z >= _cellCountZ)
        {
            return null;
        }
        int x = coordinates.X + z / 2;
        if (x < 0 || x >= _cellCountX)
        {
            return null;
        }
        return _cells[x + z * _cellCountX];
    }

    public void ShowUI(bool visible)
    {
        foreach (HexGridChunk chunk in _chunks)
        {
            chunk.ShowUI(visible);
        }
    }

    public void FindPath(HexCell fromCell, HexCell toCell, int speed)
    {
        ClearPath();
        _currentPathFrom = fromCell;
        _currentPathTo = toCell;
        _currentPathExists = Search(fromCell, toCell, speed);
        if (_currentPathExists)
        {
            ShowPath(speed);
        }
    }

    private void ShowPath(int speed)
    {
        if (_currentPathExists)
        {
            HexCell current = _currentPathTo;
            while (current != _currentPathFrom)
            {
                int turn = (current.Distance - 1) / speed;
                current.SetLabel(turn.ToString());
                current.EnableHighlight(Colors.White);
                current = current.PathFrom;
            }
        }
        _currentPathFrom.EnableHighlight(Colors.Blue);
        _currentPathTo.EnableHighlight(Colors.Red);
    }

    public void ClearPath()
    {
        if (_currentPathExists)
        {
            HexCell current = _currentPathTo;
            while (current != _currentPathFrom)
            {
                current.SetLabel(null);
                current.DisableHighlight();
                current = current.PathFrom;
            }
            current.DisableHighlight();
            _currentPathExists = false;
        }
        else if (_currentPathFrom != null)
        {
            _currentPathFrom.DisableHighlight();
            _currentPathTo.DisableHighlight();
        }
        _currentPathFrom = _currentPathTo = null;
    }

    public System.Collections.Generic.List<HexCell> GetPath()
    {
        if (!_currentPathExists)
        {
            return null;
        }

        var path = ListPool<HexCell>.Get();
        for (HexCell c = _currentPathTo; c != _currentPathFrom; c = c.PathFrom)
        {
            path.Add(c);
        }
        path.Add(_currentPathFrom);
        path.Reverse();
        return path;
    }

    public HexUnit InstantiateUnit()
    {
        if (UnitPrefab != null)
        {
            return UnitPrefab.Instantiate<HexUnit>();
        }
        var unit = new HexUnit();
        return unit;
    }

    public void AddUnit(HexUnit unit, HexCell location, float orientation)
    {
        if (unit == null || location == null)
        {
            unit?.QueueFree();
            return;
        }
        _units.Add(unit);
        unit.Grid = this;
        AddChild(unit);
        unit.Location = location;
        unit.Orientation = orientation;
    }

    public void RemoveUnit(HexUnit unit)
    {
        _units.Remove(unit);
        unit.Die();
    }

    private void ClearUnits()
    {
        for (int i = 0; i < _units.Count; i++)
        {
            _units[i].Die();
        }
        _units.Clear();
    }

    public bool HasPath => _currentPathExists;

    private bool Search(HexCell fromCell, HexCell toCell, int speed)
    {
        _searchFrontierPhase += 2;
        if (_searchFrontier == null)
        {
            _searchFrontier = new HexCellPriorityQueue();
        }
        else
        {
            _searchFrontier.Clear();
        }

        fromCell.SearchPhase = _searchFrontierPhase;
        fromCell.Distance = 0;
        _searchFrontier.Enqueue(fromCell);

        while (_searchFrontier.Count > 0)
        {
            HexCell current = _searchFrontier.Dequeue();
            current.SearchPhase += 1;

            if (current == toCell)
            {
                return true;
            }

            // Turn boundary is one step from the start, so bias by -1 (start cell
            // is turn -1, which is never displayed).
            int currentTurn = (current.Distance - 1) / speed;

            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = current.GetNeighbor(d);
                // Skip cells that don't exist, have already left the frontier, or
                // are underwater. Unit occupancy is validated at the destination
                // (IsValidDestination), not here, so paths may pass through cells.
                if (neighbor == null || neighbor.SearchPhase > _searchFrontierPhase || neighbor.IsUnderwater)
                {
                    continue;
                }

                HexEdgeType edgeType = current.GetEdgeType(neighbor);
                if (edgeType == HexEdgeType.Cliff)
                {
                    continue;
                }

                int moveCost;
                if (current.HasRoadThroughEdge(d))
                {
                    moveCost = 1;
                }
                else if (current.Walled != neighbor.Walled)
                {
                    continue;
                }
                else
                {
                    moveCost = edgeType == HexEdgeType.Flat ? 5 : 10;
                    moveCost += neighbor.UrbanLevel + neighbor.FarmLevel + neighbor.PlantLevel;
                }

                int distance = current.Distance + moveCost;
                int turn = (distance - 1) / speed;
                if (turn > currentTurn)
                {
                    distance = turn * speed + moveCost;
                }

                if (neighbor.SearchPhase < _searchFrontierPhase)
                {
                    neighbor.SearchPhase = _searchFrontierPhase;
                    neighbor.Distance = distance;
                    neighbor.PathFrom = current;
                    neighbor.SearchHeuristic = neighbor.Coordinates.DistanceTo(toCell.Coordinates);
                    _searchFrontier.Enqueue(neighbor);
                }
                else if (distance < neighbor.Distance)
                {
                    int oldPriority = neighbor.SearchPriority;
                    neighbor.Distance = distance;
                    neighbor.PathFrom = current;
                    _searchFrontier.Change(neighbor, oldPriority);
                }
            }
        }
        return false;
    }

    // --- Visibility ---------------------------------------------------------

    public void IncreaseVisibility(HexCell fromCell, int range)
    {
        List<HexCell> cells = GetVisibleCells(fromCell, range);
        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].IncreaseVisibility();
        }
        ListPool<HexCell>.Add(cells);
    }

    public void DecreaseVisibility(HexCell fromCell, int range)
    {
        List<HexCell> cells = GetVisibleCells(fromCell, range);
        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].DecreaseVisibility();
        }
        ListPool<HexCell>.Add(cells);
    }

    /// <summary>All cells within <paramref name="range"/> steps of <paramref name="fromCell"/> (Dijkstra flood).</summary>
    private List<HexCell> GetVisibleCells(HexCell fromCell, int range)
    {
        List<HexCell> visibleCells = ListPool<HexCell>.Get();

        _searchFrontierPhase += 2;
        if (_searchFrontier == null)
        {
            _searchFrontier = new HexCellPriorityQueue();
        }
        else
        {
            _searchFrontier.Clear();
        }

        fromCell.SearchPhase = _searchFrontierPhase;
        fromCell.Distance = 0;
        _searchFrontier.Enqueue(fromCell);

        while (_searchFrontier.Count > 0)
        {
            HexCell current = _searchFrontier.Dequeue();
            current.SearchPhase += 1;
            visibleCells.Add(current);

            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = current.GetNeighbor(d);
                if (neighbor == null || neighbor.SearchPhase > _searchFrontierPhase)
                {
                    continue;
                }

                int distance = current.Distance + 1;
                if (distance > range)
                {
                    continue;
                }

                if (neighbor.SearchPhase < _searchFrontierPhase)
                {
                    neighbor.SearchPhase = _searchFrontierPhase;
                    neighbor.Distance = distance;
                    neighbor.SearchHeuristic = 0;
                    _searchFrontier.Enqueue(neighbor);
                }
                else if (distance < neighbor.Distance)
                {
                    int oldPriority = neighbor.SearchPriority;
                    neighbor.Distance = distance;
                    _searchFrontier.Change(neighbor, oldPriority);
                }
            }
        }
        return visibleCells;
    }

    // --- Serialization ------------------------------------------------------

    public void Save(System.IO.BinaryWriter writer)
    {
        writer.Write(_cellCountX);
        writer.Write(_cellCountZ);
        foreach (HexCell cell in _cells)
        {
            cell.Save(writer);
        }
        writer.Write(_units.Count);
        for (int i = 0; i < _units.Count; i++)
        {
            _units[i].Save(writer);
        }
    }

    public void Load(System.IO.BinaryReader reader, int header)
    {
        ClearPath();
        ClearUnits();
        int x = 20, z = 15;
        if (header >= 1)
        {
            x = reader.ReadInt32();
            z = reader.ReadInt32();
        }
        if ((x != _cellCountX || z != _cellCountZ) && !CreateMap(x, z))
        {
            return;
        }

        foreach (HexCell cell in _cells)
        {
            cell.Load(reader);
        }
        foreach (HexGridChunk chunk in _chunks)
        {
            chunk.Refresh();
        }
        if (header >= 2)
        {
            int unitCount = reader.ReadInt32();
            for (int i = 0; i < unitCount; i++)
            {
                HexUnit.Load(reader, this);
            }
        }
    }
}
