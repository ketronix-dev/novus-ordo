using Godot;

namespace NovusOrdo;

/// <summary>
/// Camera rig: a root that moves/rotates, a swivel that pitches, and a stick
/// that sets distance. Scroll to zoom, WASD/arrows to move, Q/E to rotate.
/// </summary>
public partial class HexMapCamera : Node3D
{
    [Export] public float StickMinZoom = 250f;
    [Export] public float StickMaxZoom = 45f;
    [Export] public float SwivelMinZoom = 90f;
    [Export] public float SwivelMaxZoom = 45f;
    [Export] public float MoveSpeedMinZoom = 400f;
    [Export] public float MoveSpeedMaxZoom = 100f;
    [Export] public float RotationSpeed = 180f;

    [Export] public HexGrid Grid;
    [Export] public NodePath GridPath = "../HexGrid";

    private Node3D _swivel;
    private Node3D _stick;
    private float _zoom = 1f;
    private float _rotationAngle;

    private static HexMapCamera _instance;

    /// <summary>Lock camera controls (e.g. while a modal menu is open).</summary>
    public static bool Locked
    {
        set
        {
            if (_instance != null)
            {
                _instance.SetProcess(!value);
            }
        }
    }

    /// <summary>Re-clamp the camera to the current map bounds (after resizing).</summary>
    public static void ValidatePosition()
    {
        _instance?.AdjustPosition(0f, 0f, 0f);
    }

    public override void _Ready()
    {
        _instance = this;
        _swivel = GetNode<Node3D>("Swivel");
        _stick = GetNode<Node3D>("Swivel/Stick");
        if (Grid == null && !GridPath.IsEmpty)
        {
            Grid = GetNodeOrNull<HexGrid>(GridPath);
        }

        AdjustZoom(0f);

        // Start looking near the map center.
        if (Grid != null)
        {
            float xMax = (Grid.CellCountXValue - 0.5f) * HexMetrics.InnerDiameter;
            float zMax = (Grid.CellCountZValue - 1f) * (1.5f * HexMetrics.OuterRadius);
            Position = new Vector3(xMax * 0.5f, 0f, zMax * 0.5f);
            // Put the columns in their wrapped places before the first frame.
            Grid.CenterMap(Position.X);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb && mb.Pressed)
        {
            if (mb.ButtonIndex == MouseButton.WheelUp)
            {
                AdjustZoom(0.05f);
            }
            else if (mb.ButtonIndex == MouseButton.WheelDown)
            {
                AdjustZoom(-0.05f);
            }
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;

        float rotationDelta = Axis(Key.E, Key.Q);
        if (rotationDelta != 0f)
        {
            AdjustRotation(rotationDelta, dt);
        }

        float xDelta = Axis2(Key.D, Key.Right, Key.A, Key.Left);
        float zDelta = Axis2(Key.S, Key.Down, Key.W, Key.Up);
        if (xDelta != 0f || zDelta != 0f)
        {
            AdjustPosition(xDelta, zDelta, dt);
        }
    }

    private static float Axis(Key positive, Key negative)
    {
        return (Input.IsPhysicalKeyPressed(positive) ? 1f : 0f) -
               (Input.IsPhysicalKeyPressed(negative) ? 1f : 0f);
    }

    private static float Axis2(Key pos1, Key pos2, Key neg1, Key neg2)
    {
        float p = Input.IsPhysicalKeyPressed(pos1) || Input.IsPhysicalKeyPressed(pos2) ? 1f : 0f;
        float n = Input.IsPhysicalKeyPressed(neg1) || Input.IsPhysicalKeyPressed(neg2) ? 1f : 0f;
        return p - n;
    }

    private void AdjustZoom(float delta)
    {
        _zoom = Mathf.Clamp(_zoom + delta, 0f, 1f);

        float distance = Mathf.Lerp(StickMinZoom, StickMaxZoom, _zoom);
        _stick.Position = new Vector3(0f, 0f, distance);

        // Negative pitch so the camera sits above and looks down (Godot's +X
        // rotation tilts the opposite way from Unity).
        float angle = Mathf.Lerp(SwivelMinZoom, SwivelMaxZoom, _zoom);
        _swivel.RotationDegrees = new Vector3(-angle, 0f, 0f);
    }

    private void AdjustRotation(float delta, float dt)
    {
        _rotationAngle += delta * RotationSpeed * dt;
        if (_rotationAngle < 0f)
        {
            _rotationAngle += 360f;
        }
        else if (_rotationAngle >= 360f)
        {
            _rotationAngle -= 360f;
        }
        RotationDegrees = new Vector3(0f, _rotationAngle, 0f);
    }

    private void AdjustPosition(float xDelta, float zDelta, float dt)
    {
        var basis = Basis.FromEuler(new Vector3(0f, Mathf.DegToRad(_rotationAngle), 0f));
        Vector3 direction = (basis * new Vector3(xDelta, 0f, zDelta)).Normalized();
        float damping = Mathf.Max(Mathf.Abs(xDelta), Mathf.Abs(zDelta));
        float distance = Mathf.Lerp(MoveSpeedMinZoom, MoveSpeedMaxZoom, _zoom) * damping * dt;

        Vector3 target = Position + direction * distance;
        Position = Grid != null && Grid.Wrapping ? WrapPosition(target) : ClampPosition(target);
    }

    private Vector3 ClampPosition(Vector3 position)
    {
        float xMax = (Grid.CellCountXValue - 0.5f) * HexMetrics.InnerDiameter;
        position.X = Mathf.Clamp(position.X, 0f, xMax);

        float zMax = (Grid.CellCountZValue - 1f) * (1.5f * HexMetrics.OuterRadius);
        position.Z = Mathf.Clamp(position.Z, 0f, zMax);

        return position;
    }

    /// <summary>
    /// On a wrapping map the camera never hits an east/west edge; it rolls around
    /// the cylinder instead, and the map re-centres itself beneath it.
    /// </summary>
    private Vector3 WrapPosition(Vector3 position)
    {
        float width = Grid.CellCountXValue * HexMetrics.InnerDiameter;
        while (position.X < 0f)
        {
            position.X += width;
        }
        while (position.X > width)
        {
            position.X -= width;
        }

        float zMax = (Grid.CellCountZValue - 1f) * (1.5f * HexMetrics.OuterRadius);
        position.Z = Mathf.Clamp(position.Z, 0f, zMax);

        Grid.CenterMap(position.X);
        return position;
    }
}
