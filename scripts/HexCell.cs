using Godot;

namespace NovusOrdo;

/// <summary>
/// A single hex cell. Holds its axial coordinates and paint color, plus a flat
/// 3D label showing its coordinates. Positioned by <see cref="HexGrid"/>.
/// </summary>
public partial class HexCell : Node3D
{
    public HexCoordinates Coordinates;

    /// <summary>The chunk this cell belongs to; refreshes route through it.</summary>
    public HexGridChunk Chunk;

    private readonly HexCell[] _neighbors = new HexCell[6];

    // Start at a value that will never be used so the first real assignment
    // always triggers a refresh.
    private int _elevation = int.MinValue;
    private Color _color;

    private bool _hasIncomingRiver, _hasOutgoingRiver;
    private HexDirection _incomingRiver, _outgoingRiver;

    private Label3D _label;

    public bool HasIncomingRiver => _hasIncomingRiver;
    public bool HasOutgoingRiver => _hasOutgoingRiver;
    public HexDirection IncomingRiver => _incomingRiver;
    public HexDirection OutgoingRiver => _outgoingRiver;
    public bool HasRiver => _hasIncomingRiver || _hasOutgoingRiver;
    public bool HasRiverBeginOrEnd => _hasIncomingRiver != _hasOutgoingRiver;

    public bool HasRiverThroughEdge(HexDirection direction)
    {
        return (_hasIncomingRiver && _incomingRiver == direction) ||
               (_hasOutgoingRiver && _outgoingRiver == direction);
    }

    public float StreamBedY =>
        (_elevation + HexMetrics.StreamBedElevationOffset) * HexMetrics.ElevationStep;

    public float RiverSurfaceY =>
        (_elevation + HexMetrics.RiverSurfaceElevationOffset) * HexMetrics.ElevationStep;

    public Color Color
    {
        get => _color;
        set
        {
            if (_color == value)
            {
                return;
            }
            _color = value;
            Refresh();
        }
    }

    /// <summary>Discrete elevation level; setting it raises the whole cell node.</summary>
    public int Elevation
    {
        get => _elevation;
        set
        {
            if (_elevation == value)
            {
                return;
            }
            _elevation = value;
            Vector3 p = Position;
            p.Y = value * HexMetrics.ElevationStep;
            p.Y += (HexMetrics.SampleNoise(p).Y * 2f - 1f) * HexMetrics.ElevationPerturbStrength;
            Position = p;

            // Rivers can only flow downhill; drop any that became invalid.
            if (_hasOutgoingRiver && _elevation < GetNeighbor(_outgoingRiver).Elevation)
            {
                RemoveOutgoingRiver();
            }
            if (_hasIncomingRiver && _elevation > GetNeighbor(_incomingRiver).Elevation)
            {
                RemoveIncomingRiver();
            }

            Refresh();
        }
    }

    public void RemoveRiver()
    {
        RemoveOutgoingRiver();
        RemoveIncomingRiver();
    }

    public void RemoveOutgoingRiver()
    {
        if (!_hasOutgoingRiver)
        {
            return;
        }
        _hasOutgoingRiver = false;
        RefreshSelfOnly();

        HexCell neighbor = GetNeighbor(_outgoingRiver);
        neighbor._hasIncomingRiver = false;
        neighbor.RefreshSelfOnly();
    }

    public void RemoveIncomingRiver()
    {
        if (!_hasIncomingRiver)
        {
            return;
        }
        _hasIncomingRiver = false;
        RefreshSelfOnly();

        HexCell neighbor = GetNeighbor(_incomingRiver);
        neighbor._hasOutgoingRiver = false;
        neighbor.RefreshSelfOnly();
    }

    public void SetOutgoingRiver(HexDirection direction)
    {
        if (_hasOutgoingRiver && _outgoingRiver == direction)
        {
            return;
        }

        HexCell neighbor = GetNeighbor(direction);
        if (neighbor == null || _elevation < neighbor.Elevation)
        {
            return;
        }

        RemoveOutgoingRiver();
        if (_hasIncomingRiver && _incomingRiver == direction)
        {
            RemoveIncomingRiver();
        }

        _hasOutgoingRiver = true;
        _outgoingRiver = direction;
        RefreshSelfOnly();

        neighbor.RemoveIncomingRiver();
        neighbor._hasIncomingRiver = true;
        neighbor._incomingRiver = direction.Opposite();
        neighbor.RefreshSelfOnly();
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

    /// <summary>Refresh this cell's chunk, plus neighbor chunks that share an edge.</summary>
    private void Refresh()
    {
        if (Chunk == null)
        {
            return;
        }
        Chunk.Refresh();
        for (int i = 0; i < 6; i++)
        {
            HexCell neighbor = _neighbors[i];
            if (neighbor != null && neighbor.Chunk != Chunk)
            {
                neighbor.Chunk.Refresh();
            }
        }
    }

    /// <summary>Refresh only this cell's chunk (used for river-only changes).</summary>
    private void RefreshSelfOnly()
    {
        Chunk?.Refresh();
    }

    public void SetLabelVisible(bool visible)
    {
        if (_label != null)
        {
            _label.Visible = visible;
        }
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
