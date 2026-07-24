using Godot;

namespace NovusOrdo;

/// <summary>
/// A single hex cell. Holds its axial coordinates and paint color, plus a flat
/// 3D label showing its coordinates. Positioned by <see cref="HexGrid"/>.
/// </summary>
public partial class HexCell : Node3D
{
    public HexCoordinates Coordinates;
    public Color Color = Colors.White;

    private readonly HexCell[] _neighbors = new HexCell[6];

    private int _elevation;

    private Label3D _label;

    /// <summary>Discrete elevation level; setting it raises the whole cell node.</summary>
    public int Elevation
    {
        get => _elevation;
        set
        {
            _elevation = value;
            Vector3 p = Position;
            p.Y = value * HexMetrics.ElevationStep;
            p.Y += (HexMetrics.SampleNoise(p).Y * 2f - 1f) * HexMetrics.ElevationPerturbStrength;
            Position = p;
        }
    }

    public HexEdgeType GetEdgeType(HexDirection direction)
    {
        return HexMetrics.GetEdgeType(_elevation, _neighbors[(int)direction].Elevation);
    }

    public HexEdgeType GetEdgeType(HexCell otherCell)
    {
        return HexMetrics.GetEdgeType(_elevation, otherCell._elevation);
    }

    public HexCell GetNeighbor(HexDirection direction)
    {
        return _neighbors[(int)direction];
    }

    public void SetNeighbor(HexDirection direction, HexCell cell)
    {
        _neighbors[(int)direction] = cell;
        cell._neighbors[(int)direction.Opposite()] = this;
    }

    public void SetLabel(string text)
    {
        if (_label == null)
        {
            _label = new Label3D
            {
                // Lie flat on the grid, readable from above.
                RotationDegrees = new Vector3(-90f, 0f, 0f),
                Position = new Vector3(0f, 0.1f, 0f),
                FontSize = 48,
                PixelSize = 0.05f,
                Modulate = Colors.Black,
                Billboard = BaseMaterial3D.BillboardModeEnum.Disabled,
                NoDepthTest = true,
            };
            AddChild(_label);
        }
        _label.Text = text;
    }
}
