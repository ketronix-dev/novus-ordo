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

    private int _chunkCountX;
    private int _chunkCountZ;

    private HexCell[] _cells;
    private HexGridChunk[] _chunks;

    private int _cellCountX;
    private int _cellCountZ;

    private CancellationTokenSource _searchCts;
    private HexCellPriorityQueue _searchFrontier;

    // Exposed for the camera's bounds clamping.
    public int CellCountXValue => _cellCountX;
    public int CellCountZValue => _cellCountZ;

    public override void _Ready()
    {
        HexMetrics.InitializeNoise();
        HexMetrics.InitializeHashGrid(Seed);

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

    public async void FindPath(HexCell fromCell, HexCell toCell)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        CancellationToken token = _searchCts.Token;

        for (int i = 0; i < _cells.Length; i++)
        {
            _cells[i].Distance = int.MaxValue;
            _cells[i].DisableHighlight();
        }

        if (_searchFrontier == null)
        {
            _searchFrontier = new HexCellPriorityQueue();
        }
        else
        {
            _searchFrontier.Clear();
        }

        fromCell.Distance = 0;
        fromCell.EnableHighlight(Colors.Blue);
        toCell.EnableHighlight(Colors.Red);

        _searchFrontier.Enqueue(fromCell);

        while (_searchFrontier.Count > 0)
        {
            await ToSignal(GetTree().CreateTimer(1.0 / 60.0), SceneTreeTimer.SignalName.Timeout);
            if (token.IsCancellationRequested) return;

            HexCell current = _searchFrontier.Dequeue();

            if (current == toCell)
            {
                current = current.PathFrom;
                while (current != fromCell)
                {
                    current.EnableHighlight(Colors.White);
                    current = current.PathFrom;
                }
                break;
            }

            for (HexDirection d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell neighbor = current.GetNeighbor(d);
                if (neighbor == null || neighbor.IsUnderwater)
                {
                    continue;
                }

                HexEdgeType edgeType = current.GetEdgeType(neighbor);
                if (edgeType == HexEdgeType.Cliff)
                {
                    continue;
                }

                int distance = current.Distance;
                if (current.HasRoadThroughEdge(d))
                {
                    distance += 1;
                }
                else if (current.Walled != neighbor.Walled)
                {
                    continue;
                }
                else
                {
                    distance += edgeType == HexEdgeType.Flat ? 5 : 10;
                    distance += neighbor.UrbanLevel + neighbor.FarmLevel + neighbor.PlantLevel;
                }

                if (neighbor.Distance == int.MaxValue)
                {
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
    }

    public void Load(System.IO.BinaryReader reader, int header)
    {
        _searchCts?.Cancel();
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
    }
}
