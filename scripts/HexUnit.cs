using Godot;

namespace NovusOrdo;

public partial class HexUnit : Node3D
{
    private HexCell _location;
    private float _orientation;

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
            value.Unit = this;
            Position = value.Position;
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
    }

    public void ValidateLocation()
    {
        if (_location != null)
        {
            Position = _location.Position;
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
        grid.AddUnit(
            grid.InstantiateUnit(),
            grid.GetCell(coordinates),
            orientation
        );
    }
}
