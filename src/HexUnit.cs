
namespace NovusOrdo;

public sealed class HexUnit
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

    /// <summary>Local position (before the wrap-column offset of <see cref="ColumnIndex"/>).</summary>
    public Vector3 Position;

    /// <summary>Facing, in degrees about +Y; 0 faces +Z.</summary>
    public float Yaw { get; private set; }

    /// <summary>Chunk column the unit rides, so it shifts with a wrapping map.</summary>
    public int ColumnIndex { get; private set; }

    /// <summary>Side length of the unit's box marker.</summary>
    public const float Size = 5f;

    public HexCell Location
    {
        get => _location;
        set
        {
            if (_location != null)
            {
                _location.Unit = null;
            }
            if (_travelVisCell != null)
            {
                Grid?.DecreaseVisibility(_travelVisCell, VisionRange);
                _travelVisCell = null;
            }
            _location = value;
            if (value != null)
            {
                value.Unit = this;
                Grid?.IncreaseVisibility(value, VisionRange);
                _travelVisCell = value;
                // Ride the chunk column so the unit teleports with a wrapping map.
                ColumnIndex = value.ColumnIndex;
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
            Yaw = value;
        }
    }

    public void ValidateLocation()
    {
        if (_location != null)
        {
            Position = _location.Position;
        }
    }

    // Bezier-smoothed travel advanced by Update once per frame. Each "span" is one segment of the path; the
    // control points a/b/c interpolate through cell centers via their midpoints.
    private enum Phase { Idle, Rotating, Moving }
    private Phase _phase = Phase.Idle;

    private Vector3 _a, _b, _c;
    private int _seg;
    private float _t;

    // Pre-move rotation state.
    private float _rotFrom, _rotTo;
    private float _rotT;
    private float _rotSpeed;

    // The cell whose vision this unit owns: its location, or while traveling
    // the cell it is passing, so vision walks with it to the destination.
    private HexCell _travelVisCell;

    /// <summary>The cell this unit currently sees from.</summary>
    public HexCell VisionCell => _travelVisCell;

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
        if (_pathToTravel != null)
        {
            ListPool<HexCell>.Add(_pathToTravel); // an order given mid-travel replaces the old path
        }
        _pathToTravel = path;
        // A new order mid-travel starts from the old destination: move the vision there with the unit.
        ToggleTravelVision(path[0]);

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

    /// <summary>Advance travel; call once per frame.</summary>
    public void Update(float delta)
    {
        switch (_phase)
        {
            case Phase.Rotating:
                ProcessRotation(delta);
                break;
            case Phase.Moving:
                ProcessMovement(delta);
                break;
        }
    }

    private static float YawOf(Vector3 direction) => Mathf.RadToDeg(Mathf.Atan2(direction.X, direction.Z));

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

        _rotFrom = Yaw;
        _rotTo = YawOf(direction);

        float angle = Mathf.Abs(Mathf.PosMod(_rotTo - _rotFrom + 180f, 360f) - 180f);
        if (angle < 0.01f)
        {
            Yaw = _rotTo;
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
            Yaw = _rotTo;
            _orientation = Yaw;
            _phase = Phase.Moving;
            _t = 0f;
            return;
        }
        Yaw = Mathf.RadToDeg(Mathf.LerpAngle(Mathf.DegToRad(_rotFrom), Mathf.DegToRad(_rotTo), _rotT));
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
            Yaw = YawOf(d);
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
            _a = _c;
            _b = _pathToTravel[_seg - 1].Position;
            int nextColumn = next.ColumnIndex;
            if (_travelColumn >= 0 && nextColumn != _travelColumn)
            {
                // Shift the points already behind the unit; _c is then built from the shifted _b.
                if (nextColumn < _travelColumn - 1)
                {
                    _a.X -= HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                    _b.X -= HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                }
                else if (nextColumn > _travelColumn + 1)
                {
                    _a.X += HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                    _b.X += HexMetrics.InnerDiameter * HexMetrics.WrapSize;
                }
                ColumnIndex = nextColumn;
                _travelColumn = nextColumn;
            }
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
        Position = Location.Position;
        _orientation = Yaw;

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
        Location = null; // drops the vision it holds, wherever it is on its way
        _phase = Phase.Idle;
        if (_pathToTravel != null)
        {
            ListPool<HexCell>.Add(_pathToTravel);
            _pathToTravel = null;
        }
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
