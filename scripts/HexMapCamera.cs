using Godot;

namespace NovusOrdo;

/// <summary>
/// RTS-style camera rig: a root that holds the focus point on the ground, a
/// swivel that pitches, and a stick that sets viewing distance.
///
/// Controls follow the genre conventions:
///   - mouse wheel zooms towards the cursor, so the ground under the pointer
///     stays put instead of drifting to the screen centre;
///   - middle mouse drags the map, keeping the grabbed point under the cursor;
///   - the screen edges scroll the view;
///   - WASD / arrow keys pan, Q / E rotate, Shift accelerates.
///
/// Keyboard and edge panning are velocity-smoothed so starts and stops glide
/// rather than snap. Dragging and zooming stay exact, because those must track
/// the cursor precisely.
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

    /// <summary>Zoom applied per wheel notch.</summary>
    [Export] public float ZoomStep = 0.06f;

    /// <summary>Multiplier while Shift is held.</summary>
    [Export] public float FastMoveMultiplier = 2.5f;

    /// <summary>Distance from a screen edge, in pixels, that starts scrolling.</summary>
    [Export] public int EdgeScrollMargin = 12;

    [Export] public bool EdgeScrollEnabled = true;

    /// <summary>How quickly panning reaches full speed. Higher is snappier.</summary>
    [Export] public float MoveSmoothing = 12f;

    [Export] public HexGrid Grid;
    [Export] public NodePath GridPath = "../HexGrid";

    private Node3D _swivel;
    private Node3D _stick;
    private Camera3D _camera;

    private float _zoom = 1f;
    private float _rotationAngle;

    // Smoothed pan velocity in world space (XZ).
    private Vector3 _panVelocity;

    // Middle-mouse drag state: the world point grabbed under the cursor.
    private bool _dragging;
    private Vector3 _dragAnchor;

    private static HexMapCamera _instance;

    /// <summary>Lock camera controls (e.g. while a modal menu is open).</summary>
    public static bool Locked
    {
        set
        {
            if (_instance != null)
            {
                _instance.SetProcess(!value);
                if (value)
                {
                    _instance._dragging = false;
                    _instance._panVelocity = Vector3.Zero;
                }
            }
        }
    }

    /// <summary>Re-clamp the camera to the current map bounds (after resizing).</summary>
    public static void ValidatePosition()
    {
        _instance?.ApplyPosition(_instance.Position);
    }

    public override void _Ready()
    {
        _instance = this;
        _swivel = GetNode<Node3D>("Swivel");
        _stick = GetNode<Node3D>("Swivel/Stick");
        _camera = GetNodeOrNull<Camera3D>("Swivel/Stick/Camera3D");
        if (Grid == null && !GridPath.IsEmpty)
        {
            Grid = GetNodeOrNull<HexGrid>(GridPath);
        }

        ApplyZoom();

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
        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
            {
                ZoomAt(mb.Position, ZoomStep);
            }
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
            {
                ZoomAt(mb.Position, -ZoomStep);
            }
            else if (mb.ButtonIndex == MouseButton.Middle)
            {
                if (mb.Pressed && TryGroundPoint(mb.Position, out Vector3 anchor))
                {
                    _dragging = true;
                    _dragAnchor = anchor;
                    _panVelocity = Vector3.Zero;
                }
                else
                {
                    _dragging = false;
                }
            }
        }
        else if (@event is InputEventMouseMotion mm && _dragging)
        {
            DragTo(mm.Position);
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

        // Dragging owns the position outright; smoothed panning would fight it.
        if (_dragging)
        {
            return;
        }

        Vector2 input = ReadPanInput();

        float speed = Mathf.Lerp(MoveSpeedMinZoom, MoveSpeedMaxZoom, _zoom);
        if (Input.IsPhysicalKeyPressed(Key.Shift))
        {
            speed *= FastMoveMultiplier;
        }

        // Pan relative to where the camera is facing, not to world axes.
        var basis = Basis.FromEuler(new Vector3(0f, Mathf.DegToRad(_rotationAngle), 0f));
        Vector3 target = basis * new Vector3(input.X, 0f, input.Y) * speed;

        _panVelocity = _panVelocity.Lerp(target, Mathf.Min(1f, MoveSmoothing * dt));
        if (_panVelocity.LengthSquared() > 0.01f)
        {
            ApplyPosition(Position + _panVelocity * dt);
        }
        else
        {
            _panVelocity = Vector3.Zero;
        }
    }

    /// <summary>Combined keyboard and screen-edge pan input, clamped to unit length.</summary>
    private Vector2 ReadPanInput()
    {
        var input = new Vector2(
            Axis2(Key.D, Key.Right, Key.A, Key.Left),
            Axis2(Key.S, Key.Down, Key.W, Key.Up));

        if (EdgeScrollEnabled && input == Vector2.Zero)
        {
            input = ReadEdgeScroll();
        }

        return input.LengthSquared() > 1f ? input.Normalized() : input;
    }

    private Vector2 ReadEdgeScroll()
    {
        Viewport viewport = GetViewport();
        if (viewport == null)
        {
            return Vector2.Zero;
        }

        // Don't scroll while the pointer is over the editor panel, otherwise the
        // UI along the left edge would constantly drag the view.
        if (viewport.GuiGetHoveredControl() != null)
        {
            return Vector2.Zero;
        }

        Vector2 mouse = viewport.GetMousePosition();
        Vector2 size = viewport.GetVisibleRect().Size;
        if (mouse.X < 0f || mouse.Y < 0f || mouse.X > size.X || mouse.Y > size.Y)
        {
            return Vector2.Zero; // pointer left the window
        }

        var edge = Vector2.Zero;
        if (mouse.X <= EdgeScrollMargin)
        {
            edge.X = -1f;
        }
        else if (mouse.X >= size.X - EdgeScrollMargin)
        {
            edge.X = 1f;
        }
        // The camera looks down -Z, so the top of the screen is -Z, matching what
        // W produces on the keyboard.
        if (mouse.Y <= EdgeScrollMargin)
        {
            edge.Y = -1f;
        }
        else if (mouse.Y >= size.Y - EdgeScrollMargin)
        {
            edge.Y = 1f;
        }

        return edge;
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

    /// <summary>
    /// Zoom while keeping the ground point under the cursor in place, which is
    /// what makes wheel zoom feel like it targets what you're looking at.
    /// </summary>
    private void ZoomAt(Vector2 screenPosition, float delta)
    {
        float previousZoom = _zoom;
        bool hadAnchor = TryGroundPoint(screenPosition, out Vector3 before);

        _zoom = Mathf.Clamp(_zoom + delta, 0f, 1f);
        if (Mathf.IsEqualApprox(_zoom, previousZoom))
        {
            return;
        }
        ApplyZoom();

        if (hadAnchor && TryGroundPoint(screenPosition, out Vector3 after))
        {
            ApplyPosition(Position + (before - after));
        }
        else
        {
            ApplyPosition(Position);
        }
    }

    private void ApplyZoom()
    {
        float distance = Mathf.Lerp(StickMinZoom, StickMaxZoom, _zoom);
        _stick.Position = new Vector3(0f, 0f, distance);

        // Negative pitch so the camera sits above and looks down (Godot's +X
        // rotation tilts the opposite way from Unity).
        float angle = Mathf.Lerp(SwivelMinZoom, SwivelMaxZoom, _zoom);
        _swivel.RotationDegrees = new Vector3(-angle, 0f, 0f);

        // The ray helpers below read the camera's global transform, which must
        // reflect the stick and swivel we just moved.
        _camera?.ForceUpdateTransform();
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
        _camera?.ForceUpdateTransform();
    }

    /// <summary>Move so the point grabbed on mouse-down sits under the cursor again.</summary>
    private void DragTo(Vector2 screenPosition)
    {
        if (TryGroundPoint(screenPosition, out Vector3 current))
        {
            ApplyPosition(Position + (_dragAnchor - current));
        }
    }

    /// <summary>Where the ray through a screen point meets the ground plane (y = 0).</summary>
    private bool TryGroundPoint(Vector2 screenPosition, out Vector3 point)
    {
        point = Vector3.Zero;
        if (_camera == null)
        {
            return false;
        }

        Vector3 from = _camera.ProjectRayOrigin(screenPosition);
        Vector3 direction = _camera.ProjectRayNormal(screenPosition);
        if (Mathf.Abs(direction.Y) < 0.0001f)
        {
            return false; // ray parallel to the ground
        }

        float t = -from.Y / direction.Y;
        if (t <= 0f)
        {
            return false; // plane is behind the camera
        }

        point = from + direction * t;
        return true;
    }

    /// <summary>Commit a new focus position, wrapped or clamped to the map.</summary>
    private void ApplyPosition(Vector3 position)
    {
        if (Grid == null)
        {
            Position = position;
            return;
        }
        Position = Grid.Wrapping ? WrapPosition(position) : ClampPosition(position);
        _camera?.ForceUpdateTransform();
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
