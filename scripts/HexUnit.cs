using Godot;

namespace NovusOrdo;

public partial class HexUnit : Node3D
{
    private const float TravelSpeed = 4f;
    private const float RotationSpeed = 180f; // degrees per second
    /// <summary>
    /// How far this unit can see, before terrain elevation is taken into account.
    /// Represents the unit's own height / scouting ability.
    /// </summary>
    public int VisionRange => 3;

    private HexCell _location;
    private float _orientation;
    private System.Collections.Generic.List<HexCell> _pathToTravel;

    /// <summary>The grid this unit belongs to; used to grant/revoke cell visibility.</summary>
    public HexGrid Grid { get; set; }

    public HexCell Location
    {
        get => _location;
        set
        {
            if (_location != null)
            {
                Grid?.DecreaseVisibility(_location, VisionRange);
                _location.Unit = null;
            }
            _location = value;
            if (value != null)
            {
                value.Unit = this;
                Grid?.IncreaseVisibility(value, VisionRange);
                // Ride the chunk column so the unit teleports with a wrapping map.
                Grid?.MakeChildOfColumn(this, value.ColumnIndex);
                Position = value.Position;
            }
        }
    }

    public float Orientation
    {
        get => _orientation;
        set
        {
            _orientation = value;
            RotationDegrees = new Vector3(0f, value, 0f);
        }
    }

    public override void _Ready()
    {
        // Programmatic mesh representation of the unit
        var meshInstance = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(5f, 5f, 5f) },
            Position = new Vector3(0f, 2.5f, 0f) // So bottom rests on ground
        };
        
        var material = new StandardMaterial3D
        {
            AlbedoColor = Colors.Blue
        };
        meshInstance.MaterialOverride = material;
        
        AddChild(meshInstance);

        SetProcess(false); // only process while traveling
    }

    public void ValidateLocation()
    {
        if (_location != null)
        {
            Position = _location.Position;
        }
    }

    // Bezier-smoothed travel driven by _Process (robust to focus loss, unlike
    // async/await on ProcessFrame). Each "span" is one segment of the path; the
    // control points a/b/c interpolate through cell centers via their midpoints.
    private enum Phase { Idle, Rotating, Moving }
    private Phase _phase = Phase.Idle;

    private Vector3 _a, _b, _c;
    private int _seg;
    private float _t;

    // Pre-move rotation state.
    private Quaternion _rotFrom, _rotTo;
    private float _rotT;
    private float _rotSpeed;

    // The cell whose vision this unit currently owns while traveling. Vision
    // walks with the unit rather than teleporting to the destination.
    private HexCell _travelVisCell;

    /// <summary>Chunk column the unit currently belongs to while traveling.</summary>
    private int _travelColumn = -1;

    public void Travel(System.Collections.Generic.List<HexCell> path)
    {
        if (path == null || path.Count == 0)
        {
            return;
        }

        HexCell destination = path[path.Count - 1];

        // Reserve the destination cell logically WITHOUT touching vision — vision
        // stays at the start and is walked forward during ProcessMovement.
        if (_location != null)
        {
            _location.Unit = null;
        }
        _location = destination;
        _location.Unit = this;
        _pathToTravel = path;
        _travelVisCell = path[0]; // vision currently owned by the start cell

        if (path.Count < 2)
        {
            Position = _location.Position;
            FinishTravel();
            return;
        }

        Position = path[0].Position;
        _seg = 1;
        _c = path[0].Position;
        _travelColumn = path[0].ColumnIndex;
        PrepareNextSpan();

        // First turn to face the next cell, then start moving.
        StartRotation(_pathToTravel[1].Position);
        SetProcess(true);
    }

    /// <summary>Move this unit's vision bubble to <paramref name="cell"/> (no-op if unchanged).</summary>
    private void ToggleTravelVision(HexCell cell)
    {
        if (cell == _travelVisCell || Grid == null)
        {
            return;
        }
        if (_travelVisCell != null)
        {
            Grid.DecreaseVisibility(_travelVisCell, VisionRange);
        }
        Grid.IncreaseVisibility(cell, VisionRange);
        _travelVisCell = cell;
    }

    public override void _Process(double delta)
    {
        switch (_phase)
        {
            case Phase.Rotating:
                ProcessRotation((float)delta);
                break;
            case Phase.Moving:
                ProcessMovement((float)delta);
                break;
            default:
                SetProcess(false);
                break;
        }
    }

    // --- Rotation phase -----------------------------------------------------

    private void StartRotation(Vector3 target)
    {
        // On a wrapping map two directions lead to the same cell; face the closer
        // one, which is also the way the unit will actually travel.
        if (HexMetrics.Wrapping)
        {
            float xDistance = target.X - Position.X;
            if (xDistance < -HexMetrics.InnerRadius * HexMetrics.WrapSize)
            {
                target.X += HexMetrics.InnerDiameter * HexMetrics.WrapSize;
            }
            else if (xDistance > HexMetrics.InnerRadius * HexMetrics.WrapSize)
            {
                target.X -= HexMetrics.InnerDiameter * HexMetrics.WrapSize;
            }
        }

        target.Y = Position.Y;
        Vector3 direction = target - Position;
        if (direction.LengthSquared() < 0.0001f)
        {
            _phase = Phase.Moving;
            _t = 0f;
            return;
        }

        _rotFrom = Basis.GetRotationQuaternion();
        _rotTo = Transform3D.Identity.LookingAt(direction, Vector3.Up, useModelFront: true).Basis
            .GetRotationQuaternion();

        float angle = Mathf.RadToDeg(_rotFrom.AngleTo(_rotTo));
        if (angle < 0.01f)
        {
            Basis = new Basis(_rotTo);
            _phase = Phase.Moving;
            _t = 0f;
            return;
        }

        // Uniform angular speed: scale interpolation by the rotation angle.
        _rotSpeed = RotationSpeed / angle;
        _rotT = 0f;
        _phase = Phase.Rotating;
    }

    private void ProcessRotation(float delta)
    {
        _rotT += delta * _rotSpeed;
        if (_rotT >= 1f)
        {
            Basis = new Basis(_rotTo);
            _orientation = RotationDegrees.Y;
            _phase = Phase.Moving;
            _t = 0f;
            return;
        }
        Basis = new Basis(_rotFrom.Slerp(_rotTo, _rotT));
    }

    // --- Movement phase -----------------------------------------------------

    private void ProcessMovement(float delta)
    {
        _t += delta * TravelSpeed;
        while (_t >= 1f)
        {
            _t -= 1f;
            if (!PrepareNextSpan())
            {
                FinishTravel();
                return;
            }
        }

        // Walk the vision bubble to the cell of the span we're currently on
        // (vision index = _seg - 1, clamped to the destination).
        int n = _pathToTravel.Count;
        ToggleTravelVision(_pathToTravel[Mathf.Clamp(_seg - 1, 0, n - 1)]);

        Position = Bezier.GetPoint(_a, _b, _c, _t);
        Vector3 d = Bezier.GetDerivative(_a, _b, _c, _t);
        d.Y = 0f;
        if (d.LengthSquared() > 0.0001f)
        {
            Basis = Transform3D.Identity.LookingAt(d, Vector3.Up, useModelFront: true).Basis;
        }
    }

    /// <summary>Advance to the next travel span. Returns false when the path is done.</summary>
    private bool PrepareNextSpan()
    {
        int n = _pathToTravel.Count;
        if (_seg < n)
        {
            HexCell next = _pathToTravel[_seg];

            // Crossing the wrap seam: the next cell's column has teleported, so
            // shift this span's control points to follow it instead of racing
            // back across the whole map.
            int nextColumn = next.ColumnIndex;
            if (_travelColumn >= 0 && nextColumn != _travelColumn)
            {
                if (nextColumn < _travelColumn - 1)
                {
                    _a.X -= HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                    _b.X -= HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                    _c.X -= HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                }
                else if (nextColumn > _travelColumn + 1)
                {
                    _a.X += HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                    _b.X += HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                    _c.X += HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                }
                Grid?.MakeChildOfColumn(this, nextColumn);
                _travelColumn = nextColumn;
            }

            _a = _c;
            _b = _pathToTravel[_seg - 1].Position;
            _c = (_b + next.Position) * 0.5f;
            _seg++;
            return true;
        }
        if (_seg == n)
        {
            // Final half-span into the destination cell center.
            _a = _c;
            _b = _pathToTravel[n - 1].Position;
            _c = _b;
            _seg++;
            return true;
        }
        return false;
    }

    private void FinishTravel()
    {
        _phase = Phase.Idle;
        SetProcess(false);
        Position = Location.Position;
        _orientation = RotationDegrees.Y;

        // Ensure the destination owns the vision when travel ends (covers the
        // degenerate short-path case where ProcessMovement never ran).
        ToggleTravelVision(_location);

        if (_pathToTravel != null)
        {
            ListPool<HexCell>.Add(_pathToTravel);
            _pathToTravel = null;
        }
    }

    public void Die()
    {
        if (_location != null)
        {
            Grid?.DecreaseVisibility(_location, VisionRange);
            _location.Unit = null;
        }
        QueueFree();
    }

    /// <summary>How far this unit can move in one turn.</summary>
    public int Speed => 24;

    /// <summary>Units only path through terrain they know about.</summary>
    public bool IsValidDestination(HexCell cell)
    {
        return cell.IsExplored && !cell.IsUnderwater && cell.Unit == null;
    }

    /// <summary>
    /// Cost of stepping from one cell to an adjacent one, or -1 when the move is
    /// impossible. Lives on the unit so different unit types can move differently.
    /// </summary>
    public int GetMoveCost(HexCell fromCell, HexCell toCell, HexDirection direction)
    {
        HexEdgeType edgeType = fromCell.GetEdgeType(toCell);
        if (edgeType == HexEdgeType.Cliff)
        {
            return -1;
        }

        int moveCost;
        if (fromCell.HasRoadThroughEdge(direction))
        {
            moveCost = 1;
        }
        else if (fromCell.Walled != toCell.Walled)
        {
            return -1;
        }
        else
        {
            moveCost = edgeType == HexEdgeType.Flat ? 5 : 10;
            moveCost += toCell.UrbanLevel + toCell.FarmLevel + toCell.PlantLevel;
        }
        return moveCost;
    }

    public void Save(System.IO.BinaryWriter writer)
    {
        _location.Coordinates.Save(writer);
        writer.Write(_orientation);
    }

    public static void Load(System.IO.BinaryReader reader, HexGrid grid)
    {
        HexCoordinates coordinates = HexCoordinates.Load(reader);
        float orientation = reader.ReadSingle();

        // Always consume the bytes first; only spawn if the cell resolves so a
        // corrupt/incompatible save doesn't crash loading.
        HexCell cell = grid.GetCell(coordinates);
        if (cell == null || cell.Unit != null)
        {
            return;
        }
        grid.AddUnit(grid.InstantiateUnit(), cell, orientation);
    }
}
