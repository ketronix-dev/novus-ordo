using Godot;

namespace NovusOrdo;

public partial class HexUnit : Node3D
{
    private const float TravelSpeed = 4f;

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
    private Vector3 _a, _b, _c;
    private int _seg;
    private float _t;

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

        // Face the start of the path immediately (no separate rotate animation).
        Vector3 d0 = Bezier.GetDerivative(_a, _b, _c, 0f);
        d0.Y = 0f;
        if (d0.LengthSquared() > 0.0001f)
        {
            Basis = Transform3D.Identity.LookingAt(d0, Vector3.Up, useModelFront: true).Basis;
        }

        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        if (_pathToTravel == null)
        {
            SetProcess(false);
            return;
        }

        _t += (float)delta * TravelSpeed;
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
