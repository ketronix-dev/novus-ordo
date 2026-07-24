using Godot;

namespace NovusOrdo;

/// <summary>
/// Builds a rectangular map sized in chunks, creates and positions all cells,
/// and hands each cell to the chunk that owns its mesh.
/// </summary>
public partial class HexGrid : Node3D
{
    [Export] public int ChunkCountX = 4;
    [Export] public int ChunkCountZ = 3;

    [Export] public int Seed = 1234;

    private int _cellCountX;
    private int _cellCountZ;

    private HexCell[] _cells;
    private HexGridChunk[] _chunks;

    public override void _Ready()
    {
        HexMetrics.InitializeNoise();
        HexMetrics.InitializeHashGrid(Seed);

        _cellCountX = ChunkCountX * HexMetrics.ChunkSizeX;
        _cellCountZ = ChunkCountZ * HexMetrics.ChunkSizeZ;

        CreateChunks();
        CreateCells();

        // Hide labels by default; the editor UI can toggle them on.
        ShowUI(false);
    }

    private void CreateChunks()
    {
        _chunks = new HexGridChunk[ChunkCountX * ChunkCountZ];
        for (int z = 0, i = 0; z < ChunkCountZ; z++)
        {
            for (int x = 0; x < ChunkCountX; x++)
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
        cell.SetLabel(cell.Coordinates.ToStringOnSeparateLines());

        cell.Elevation = 0;
    }

    private void AddCellToChunk(int x, int z, HexCell cell)
    {
        int chunkX = x / HexMetrics.ChunkSizeX;
        int chunkZ = z / HexMetrics.ChunkSizeZ;
        HexGridChunk chunk = _chunks[chunkX + chunkZ * ChunkCountX];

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

    // --- Serialization ------------------------------------------------------

    public void Save(System.IO.BinaryWriter writer)
    {
        foreach (HexCell cell in _cells)
        {
            cell.Save(writer);
        }
    }

    public void Load(System.IO.BinaryReader reader)
    {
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
