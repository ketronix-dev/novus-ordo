using Godot;

namespace NovusOrdo;

/// <summary>
/// Builds a rectangular arrangement of hex cells, positions them with proper
/// hex spacing, and asks <see cref="HexMesh"/> to triangulate them.
/// </summary>
public partial class HexGrid : Node3D
{
    [Export] public int Width = 6;
    [Export] public int Height = 6;

    [Export] public Color DefaultColor = Colors.White;

    private HexCell[] _cells;
    private HexMesh _hexMesh;

    public override void _Ready()
    {
        HexMetrics.InitializeNoise();

        _hexMesh = GetNode<HexMesh>("HexMesh");

        _cells = new HexCell[Height * Width];
        for (int z = 0, i = 0; z < Height; z++)
        {
            for (int x = 0; x < Width; x++)
            {
                CreateCell(x, z, i++);
            }
        }

        // HexMesh._Ready must have run before triangulating.
        CallDeferred(nameof(TriangulateGrid));
    }

    private void TriangulateGrid()
    {
        _hexMesh.Triangulate(_cells);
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
            Color = DefaultColor,
        };
        _cells[i] = cell;
        AddChild(cell);

        // Link to already-created neighbors (west and previous row).
        if (x > 0)
        {
            cell.SetNeighbor(HexDirection.W, _cells[i - 1]);
        }
        if (z > 0)
        {
            if ((z & 1) == 0)
            {
                cell.SetNeighbor(HexDirection.SE, _cells[i - Width]);
                if (x > 0)
                {
                    cell.SetNeighbor(HexDirection.SW, _cells[i - Width - 1]);
                }
            }
            else
            {
                cell.SetNeighbor(HexDirection.SW, _cells[i - Width]);
                if (x < Width - 1)
                {
                    cell.SetNeighbor(HexDirection.SE, _cells[i - Width + 1]);
                }
            }
        }

        cell.SetLabel(cell.Coordinates.ToStringOnSeparateLines());

        // Apply elevation perturbation immediately so the grid isn't perfectly flat.
        cell.Elevation = 0;
    }

    /// <summary>Return the cell under the given world-space position, or null.</summary>
    public HexCell GetCell(Vector3 position)
    {
        Vector3 local = ToLocal(position);
        HexCoordinates coordinates = HexCoordinates.FromPosition(local);
        int index = coordinates.X + coordinates.Z * Width + coordinates.Z / 2;
        if (index < 0 || index >= _cells.Length)
        {
            return null;
        }
        return _cells[index];
    }

    /// <summary>Re-triangulate the whole mesh (brute force; optimized later).</summary>
    public void Refresh()
    {
        _hexMesh.Triangulate(_cells);
    }
}
