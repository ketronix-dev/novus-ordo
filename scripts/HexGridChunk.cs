using Godot;

namespace NovusOrdo;

/// <summary>
/// A fixed-size block of cells with its own mesh. Refreshes are batched: a
/// change marks the chunk dirty, and it re-triangulates once per frame.
/// </summary>
public partial class HexGridChunk : Node3D
{
    private HexCell[] _cells;
    private HexMesh _hexMesh;
    private bool _dirty;

    public override void _Ready()
    {
        _hexMesh = new HexMesh();
        AddChild(_hexMesh);
        _cells = new HexCell[HexMetrics.ChunkSizeX * HexMetrics.ChunkSizeZ];
        SetProcess(false);
    }

    public void AddCell(int index, HexCell cell)
    {
        _cells[index] = cell;
        cell.Chunk = this;
        AddChild(cell);
    }

    /// <summary>Mark the chunk for re-triangulation on the next frame.</summary>
    public void Refresh()
    {
        _dirty = true;
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        if (_dirty)
        {
            _hexMesh.Triangulate(_cells);
            _dirty = false;
        }
        SetProcess(false);
    }

    public void ShowUI(bool visible)
    {
        foreach (HexCell cell in _cells)
        {
            cell?.SetLabelVisible(visible);
        }
    }
}
