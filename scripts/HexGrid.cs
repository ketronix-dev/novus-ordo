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
    [Export] public int CellCountX = 40;
    [Export] public int CellCountZ = 30;

    /// <summary>
    /// Whether the east and west map edges are joined into a cylinder. Off by
    /// default: a bounded map keeps still under the camera, which is clamped
    /// identically on both axes.
    /// </summary>
    [Export] public bool Wrapping = false;

    [Export] public int Seed = 1234;
    [Export] public PackedScene UnitPrefab { get; set; }

    private readonly System.Collections.Generic.List<HexUnit> _units = new();

    private int _chunkCountX;
    private int _chunkCountZ;

    private HexCell[] _cells;
    private HexGridChunk[] _chunks;

    // Chunks are grouped into columns so a whole column can be teleported to the
    // other side of the map, keeping the view centred on the camera.
    private Node3D[] _columns;
    private int _currentCenterColumnIndex = -1;

    private int _cellCountX;
    private int _cellCountZ;

    private HexCellShaderData _cellShaderData;
    private HexMapBorder _border;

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

        _cellShaderData = new HexCellShaderData { Grid = this };
        AddChild(_cellShaderData);

        // Not parented to a chunk column: the frame must not teleport around.
        _border = new HexMapBorder { Name = "MapBorder" };
        AddChild(_border);

        CreateMap(CellCountX, CellCountZ, Wrapping);

        // Hide labels by default; the editor UI can toggle them on.
        ShowUI(false);
    }

    /// <summary>Recreate the whole map at the given cell dimensions.</summary>
    public bool CreateMap(int x, int z)
    {
        return CreateMap(x, z, Wrapping);
    }

    /// <summary>Recreate the whole map, optionally joining its east and west edges.</summary>
    public bool CreateMap(int x, int z, bool wrapping)
    {
        if (x <= 0 || x % HexMetrics.ChunkSizeX != 0 ||
            z <= 0 || z % HexMetrics.ChunkSizeZ != 0)
        {
            GD.PushError("Unsupported map size.");
            return false;
        }

        ClearPath();
        ClearUnits();

        // Columns own the chunks, so freeing them frees everything below.
        if (_columns != null)
        {
            foreach (Node3D column in _columns)
            {
                column.QueueFree();
            }
        }

        _cellCountX = x;
        _cellCountZ = z;
        Wrapping = wrapping;
        _currentCenterColumnIndex = -1;
        HexMetrics.WrapSize = wrapping ? _cellCountX : 0;
        _chunkCountX = _cellCountX / HexMetrics.ChunkSizeX;
        _chunkCountZ = _cellCountZ / HexMetrics.ChunkSizeZ;

        CreateChunks();
        _cellShaderData.Initialize(_cellCountX, _cellCountZ);
        CreateCells();
        _border?.Build(_cellCountX, _cellCountZ, Wrapping);

        // The mountain height field is derived from cell state, so it has to be
        // rebuilt whenever that state changes. Chunks ask for it just before
        // they triangulate; this registers who can supply it.
        HexMetrics.MountainFieldBuilder = BuildMountainField;
        HexMetrics.InvalidateMountainField();
        return true;
    }

    /// <summary>
    /// Publish per-cell peak heights for HexMetrics.MountainRise.
    ///
    /// Height follows how enclosed a cell is by other mountains, so a range
    /// rises towards its spine and tapers at its ends instead of standing at
    /// one uniform altitude. Enclosure is measured directly rather than read
    /// off the snow terrain type: the generator only paints snow where all six
    /// neighbours are mountain, which a two-cell-wide range essentially never
    /// satisfies, so keying height off it flattened every range at once.
    ///
    /// Each cell's own hash then spreads the heights so no two neighbouring
    /// summits match.
    /// </summary>
    private void BuildMountainField()
    {
        if (_cells == null)
        {
            return;
        }

        var peak = new float[_cells.Length];
        var river = new bool[_cells.Length];
        var center = new Vector2[_cells.Length];

        for (int i = 0; i < _cells.Length; i++)
        {
            HexCell cell = _cells[i];
            Vector3 position = cell.Position;
            center[i] = new Vector2(position.X, position.Z);
            river[i] = cell.HasIncomingRiver || cell.HasOutgoingRiver;

            if (cell.IsUnderwater || !HexMetrics.IsMountainTerrain(cell.TerrainTypeIndex))
            {
                continue;
            }

            int enclosing = 0;
            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = cell.GetNeighbor(d);
                if (neighbor != null && !neighbor.IsUnderwater &&
                    HexMetrics.IsMountainTerrain(neighbor.TerrainTypeIndex))
                {
                    enclosing++;
                }
            }

            HexHash hash = HexMetrics.SampleHashGrid(position);
            // 0.65x scales every peak down by the same 35% without changing the
            // shape of the range -- enclosed summits are still taller than the
            // ends, and the per-cell hash still spreads neighbouring heights.
            const float heightScale = 0.65f;
            peak[i] = (10f + enclosing / 6f * 10f + hash.A * 7f) * heightScale;
            center[i] += new Vector2(hash.B - 0.5f, hash.C - 0.5f) * (2f * HexMetrics.MountainApexJitter);
        }

        HexMetrics.SetMountainField(peak, river, center, _cellCountX, _cellCountZ);
    }

    private void CreateChunks()
    {
        _columns = new Node3D[_chunkCountX];
        for (int x = 0; x < _chunkCountX; x++)
        {
            var column = new Node3D { Name = $"Column{x}" };
            _columns[x] = column;
            AddChild(column);
        }

        _chunks = new HexGridChunk[_chunkCountX * _chunkCountZ];
        for (int z = 0, i = 0; z < _chunkCountZ; z++)
        {
            for (int x = 0; x < _chunkCountX; x++)
            {
                var chunk = new HexGridChunk();
                _chunks[i++] = chunk;
                _columns[x].AddChild(chunk);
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
            (x + z * 0.5f - z / 2) * HexMetrics.InnerDiameter,
            0f,
            z * (HexMetrics.OuterRadius * 1.5f));

        var cell = new HexCell
        {
            Position = position,
            Coordinates = HexCoordinates.FromOffsetCoordinates(x, z),
            Index = i,
            ColumnIndex = x / HexMetrics.ChunkSizeX,
            ShaderData = _cellShaderData,
            // Border cells stay unexplorable so the map fades out at its edge
            // instead of ending in mid-air. A wrapping map has no east/west edge.
            Explorable = Wrapping
                ? z > 0 && z < _cellCountZ - 1
                : x > 0 && z > 0 && x < _cellCountX - 1 && z < _cellCountZ - 1,
        };
        _cells[i] = cell;

        // Link to already-created neighbors (west and previous row), plus the
        // extra links that close the map into a cylinder when wrapping.
        if (x > 0)
        {
            cell.SetNeighbor(HexDirection.W, _cells[i - 1]);
            if (Wrapping && x == _cellCountX - 1)
            {
                cell.SetNeighbor(HexDirection.E, _cells[i - x]);
            }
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
                else if (Wrapping)
                {
                    cell.SetNeighbor(HexDirection.SW, _cells[i - 1]);
                }
            }
            else
            {
                cell.SetNeighbor(HexDirection.SW, _cells[i - _cellCountX]);
                if (x < _cellCountX - 1)
                {
                    cell.SetNeighbor(HexDirection.SE, _cells[i - _cellCountX + 1]);
                }
                else if (Wrapping)
                {
                    cell.SetNeighbor(HexDirection.SE, _cells[i - _cellCountX * 2 + 1]);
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

    /// <summary>Reparent something (a unit) into the given chunk column so it wraps with it.</summary>
    public void MakeChildOfColumn(Node3D child, int columnIndex)
    {
        if (_columns == null || columnIndex < 0 || columnIndex >= _columns.Length)
        {
            return;
        }
        Node3D column = _columns[columnIndex];
        if (child.GetParent() == column)
        {
            return;
        }
        Transform3D t = child.Transform;
        child.GetParent()?.RemoveChild(child);
        column.AddChild(child);
        child.Transform = t;
    }

    /// <summary>
    /// Slide chunk columns around so the map stays centred on the given X
    /// position. Columns more than half a map away teleport to the other side,
    /// which is what makes a wrapping map look endless.
    /// </summary>
    public void CenterMap(float xPosition)
    {
        if (!Wrapping || _columns == null)
        {
            return;
        }

        int centerColumnIndex = (int)(xPosition / (HexMetrics.InnerDiameter * HexMetrics.ChunkSizeX));
        if (centerColumnIndex == _currentCenterColumnIndex)
        {
            return;
        }
        _currentCenterColumnIndex = centerColumnIndex;

        int minColumnIndex = centerColumnIndex - _chunkCountX / 2;
        int maxColumnIndex = centerColumnIndex + _chunkCountX / 2;

        float mapWidth = _chunkCountX * (HexMetrics.InnerDiameter * HexMetrics.ChunkSizeX);
        var position = new Vector3(0f, 0f, 0f);
        for (int i = 0; i < _columns.Length; i++)
        {
            if (i < minColumnIndex)
            {
                position.X = mapWidth;
            }
            else if (i > maxColumnIndex)
            {
                position.X = -mapWidth;
            }
            else
            {
                position.X = 0f;
            }
            _columns[i].Position = position;
        }
    }



    // Deliberately not named GetCell: GDScript marshals a bare number into the
    // Vector3 overload, which silently returns the wrong cell.

    /// <summary>Return the cell at rectangular offset coordinates.</summary>
    public HexCell GetCellByOffset(int xOffset, int zOffset)
    {
        return _cells[xOffset + zOffset * _cellCountX];
    }

    /// <summary>Return the cell at its flat index in the map.</summary>
    public HexCell GetCellByIndex(int cellIndex)
    {
        return _cells[cellIndex];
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

    public void FindPath(HexCell fromCell, HexCell toCell, HexUnit unit)
    {
        ClearPath();
        _currentPathFrom = fromCell;
        _currentPathTo = toCell;
        _currentPathExists = Search(fromCell, toCell, unit);
        if (_currentPathExists)
        {
            ShowPath(unit.Speed);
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
        // Parented into its column by the Location setter, so it wraps with the map.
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

    private bool Search(HexCell fromCell, HexCell toCell, HexUnit unit)
    {
        int speed = unit.Speed;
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
                if (neighbor == null || neighbor.SearchPhase > _searchFrontierPhase)
                {
                    continue;
                }

                // The unit decides what it can enter (explored, not underwater,
                // unoccupied) and what each step costs.
                if (!unit.IsValidDestination(neighbor))
                {
                    continue;
                }
                int moveCost = unit.GetMoveCost(current, neighbor, d);
                if (moveCost < 0)
                {
                    continue;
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

    /// <summary>Drop all vision, then re-apply every unit's sight from scratch.</summary>
    public void ResetVisibility()
    {
        if (_cells == null)
        {
            return;
        }
        for (int i = 0; i < _cells.Length; i++)
        {
            _cells[i].ResetVisibility();
        }
        for (int i = 0; i < _units.Count; i++)
        {
            HexUnit unit = _units[i];
            IncreaseVisibility(unit.Location, unit.VisionRange);
        }
    }

    /// <summary>
    /// All cells visible from <paramref name="fromCell"/>. Sight travels along
    /// shortest paths only, its reach is extended by the viewer's elevation, and
    /// tall cells shorten it — so they block the view of lower ground behind them.
    /// </summary>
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

        // A high vantage point sees further.
        range += fromCell.ViewElevation;
        HexCoordinates fromCoordinates = fromCell.Coordinates;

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
                if (neighbor == null ||
                    neighbor.SearchPhase > _searchFrontierPhase ||
                    !neighbor.Explorable)
                {
                    continue;
                }

                int distance = current.Distance + 1;
                // Tall cells eat into the remaining range (so they block sight),
                // and vision may not bend around obstacles: only shortest paths.
                if (distance + neighbor.ViewElevation > range ||
                    distance > fromCoordinates.DistanceTo(neighbor.Coordinates))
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
        writer.Write(Wrapping);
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
        // Maps older than version 5 predate wrapping, so they don't wrap.
        bool wrapping = header >= 5 && reader.ReadBoolean();
        if ((x != _cellCountX || z != _cellCountZ || Wrapping != wrapping) &&
            !CreateMap(x, z, wrapping))
        {
            return;
        }

        // A saved map already represents settled visibility, so snap instead of
        // animating every cell (which would also be slow on large maps).
        bool originalImmediateMode = _cellShaderData.ImmediateMode;
        _cellShaderData.ImmediateMode = true;

        foreach (HexCell cell in _cells)
        {
            cell.Load(reader, header);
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

        _cellShaderData.ImmediateMode = originalImmediateMode;
    }
}
