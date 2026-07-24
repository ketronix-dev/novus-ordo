using Godot;

namespace NovusOrdo;

public partial class HexUnit : Node3D
{
    private const float TravelSpeed = 4f;
    private const float RotationSpeed = 180f; // degrees per second

    private HexCell _location;
    private float _orientation;
    private System.Collections.Generic.List<HexCell> _pathToTravel;

    public HexCell Location
    {
        get => _location;
        set
        {
            if (_location != null)
            {
                _location.Unit = null;
            }
            _location = value;
            if (value != null)
            {
                value.Unit = this;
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

    public void Travel(System.Collections.Generic.List<HexCell> path)
    {
        if (path == null || path.Count == 0)
        {
            return;
        }

        // Reserve the destination cell immediately (logical position).
        Location = path[path.Count - 1];
        _pathToTravel = path;

        if (path.Count < 2)
        {
            Position = Location.Position;
            FinishTravel();
            return;
        }

        Position = path[0].Position;
        _seg = 1;
        _c = path[0].Position;
        PrepareNextSpan();

        // First turn to face the next cell, then start moving.
        StartRotation(_pathToTravel[1].Position);
        SetProcess(true);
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
            _a = _c;
            _b = _pathToTravel[_seg - 1].Position;
            _c = (_b + _pathToTravel[_seg].Position) * 0.5f;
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
            _location.Unit = null;
        }
        QueueFree();
    }

    public bool IsValidDestination(HexCell cell)
    {
        return !cell.IsUnderwater && cell.Unit == null;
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
