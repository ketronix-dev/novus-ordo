
using Raylib_cs;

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
public sealed class HexMapCamera
{
    // Zoom stays in RTS territory (0 A.D. and friends): the view never pulls far
    // enough back, nor tips far enough over, to become a flat map screen. The
    // pitch stays oblique at every zoom level so terrain keeps its relief.
    public float StickMinZoom = 220f;
    public float StickMaxZoom = 45f;
    public float SwivelMinZoom = 52f;
    public float SwivelMaxZoom = 38f;
    public float MoveSpeedMinZoom = 400f;
    public float MoveSpeedMaxZoom = 100f;
    public float RotationSpeed = 180f;

    /// <summary>Zoom applied per wheel notch.</summary>
    public float ZoomStep = 0.06f;

    /// <summary>Multiplier while Shift is held.</summary>
    public float FastMoveMultiplier = 2.5f;

    /// <summary>Distance from a screen edge, in pixels, that starts scrolling.</summary>
    public int EdgeScrollMargin = 12;

    public bool EdgeScrollEnabled = true;
    private Vector2? _startPointer;
    private bool _pointerMoved;

    /// <summary>How quickly panning reaches full speed. Higher is snappier.</summary>
    public float MoveSmoothing = 6f;

    /// <summary>How quickly zoom follows the wheel. Higher is snappier.</summary>
    public float ZoomSmoothing = 8f;

    /// <summary>How quickly rotation follows Q/E. Higher is snappier.</summary>
    public float RotationSmoothing = 8f;

    public HexGrid Grid;

    /// <summary>Vertical field of view, degrees.</summary>
    public float FieldOfView = 75f;
    public float Near = 1f;
    public float Far = 4000f;

    /// <summary>The rig's pivot on the ground; the camera orbits it.</summary>
    public Vector3 Position;

    private float _stickDistance;
    private float _swivelAngle;
    private bool _locked;

    /// <summary>World-space eye position for this frame.</summary>
    public Vector3 EyePosition { get; private set; }

    /// <summary>View and projection matrices (raylib convention) for this frame.</summary>
    public Matrix4x4 View { get; private set; }
    public Matrix4x4 Projection { get; private set; }

    /// <summary>Facing about +Y, degrees.</summary>
    public float RotationAngle => _rotationAngle;

    private float _zoom = 1f;
    private float _rotationAngle;

    // Zoom eases towards the wheel's target rather than jumping per notch. The
    // anchor keeps the grabbed ground point under the cursor for the whole glide.
    private float _zoomTarget = 1f;
    private Vector2 _zoomAnchorScreen;
    private Vector3 _zoomAnchorWorld;
    private bool _zoomAnchorValid;

    // Smoothed pan velocity in world space (XZ), and angular velocity for Q/E.
    private Vector3 _panVelocity;
    private float _rotationVelocity;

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
                _instance._locked = value;
                if (value)
                {
                    _instance._dragging = false;
                    _instance._panVelocity = Vector3.Zero;
                }
            }
        }
    }

    public static void ValidatePosition()
    {
        _instance?.ApplyPosition(_instance.Position);
    }

    public HexMapCamera(HexGrid grid)
    {
        _instance = this;
        Grid = grid;
        _zoomTarget = _zoom;
        ApplyZoom();
        CenterOnMap();
    }

    /// <summary>Look at the middle of the map.</summary>
    public void CenterOnMap()
    {
        if (Grid != null)
        {
            float xMax = (Grid.CellCountXValue - 0.5f) * HexMetrics.InnerDiameter;
            float zMax = (Grid.CellCountZValue - 1f) * (1.5f * HexMetrics.OuterRadius);
            Position = new Vector3(xMax * 0.5f, 0f, zMax * 0.5f);
            // Put the columns in their wrapped places before the first frame.
            Grid.CenterMap(Position.X);
        }
        UpdateMatrices();
    }

    /// <summary>Look at a world position (y ignored).</summary>
    public void CenterOn(Vector3 position)
    {
        Position = new Vector3(position.X, 0f, position.Z);
        Grid?.CenterMap(Position.X);
        UpdateMatrices();
    }

    /// <summary>Rebuild the view and projection from the rig's current state.</summary>
    private void UpdateMatrices()
    {
        float yaw = Mathf.DegToRad(_rotationAngle);
        float pitch = Mathf.DegToRad(_swivelAngle);
        float horizontal = _stickDistance * Mathf.Cos(pitch);
        EyePosition = Position + new Vector3(
            horizontal * Mathf.Sin(yaw),
            _stickDistance * Mathf.Sin(pitch),
            horizontal * Mathf.Cos(yaw));
        View = Raymath.MatrixLookAt(EyePosition, Position, Vector3.UnitY);
        float aspect = (float)Raylib.GetScreenWidth() / Math.Max(1, Raylib.GetScreenHeight());
        Projection = Raymath.MatrixPerspective(Mathf.DegToRad(FieldOfView), aspect, Near, Far);
    }

    private Camera3D RaylibCamera => new()
    {
        Position = EyePosition,
        Target = Position,
        Up = Vector3.UnitY,
        FovY = FieldOfView,
        Projection = CameraProjection.Perspective,
    };

    /// <summary>World-space ray through a screen pixel.</summary>
    public (Vector3 origin, Vector3 direction) ScreenRay(Vector2 screenPosition)
    {
        Ray ray = Raylib.GetScreenToWorldRay(screenPosition, RaylibCamera);
        return (ray.Position, ray.Direction);
    }

    /// <summary>
    /// Screen position of a world point, and how many pixels one world unit
    /// spans at its distance. False when the point is behind the camera.
    /// </summary>
    public bool WorldToScreen(Vector3 world, out Vector2 screen, out float pixelsPerUnit)
    {
        Vector3 v = Raymath.Vector3Transform(world, View);
        float depth = -v.Z;
        screen = default;
        pixelsPerUnit = 0f;
        if (depth <= Near)
        {
            return false;
        }
        screen = Raylib.GetWorldToScreen(world, RaylibCamera);
        pixelsPerUnit = Raylib.GetScreenHeight() / (2f * depth * MathF.Tan(Mathf.DegToRad(FieldOfView * 0.5f)));
        return true;
    }

    /// <summary>Jump straight to a zoom level (0 = farthest, 1 = closest).</summary>
    public void SetZoom(float zoom)
    {
        _zoom = _zoomTarget = Mathf.Clamp(zoom, 0f, 1f);
        ApplyZoom();
    }

    /// <summary>Handle input and ease towards targets; call once per frame.</summary>
    public void Update(float dt, bool pointerOverUi, bool keyboardCaptured)
    {
        if (!_locked)
        {
            HandleMouse(pointerOverUi);
            Process(dt, pointerOverUi, keyboardCaptured);
        }
        UpdateMatrices();
    }

    /// <summary>Button that grabs and drags the map. Middle while the left one paints.</summary>
    public MouseButton DragButton = MouseButton.Middle;

    private void HandleMouse(bool pointerOverUi)
    {
        Vector2 mouse = Raylib.GetMousePosition();
        float wheel = Raylib.GetMouseWheelMove();
        if (wheel != 0f && !pointerOverUi)
        {
            RequestZoom(mouse, ZoomStep * wheel);
        }

        if (Raylib.IsMouseButtonPressed(DragButton) && !pointerOverUi)
        {
            if (TryGroundPoint(mouse, out Vector3 anchor))
            {
                _dragging = true;
                _dragAnchor = anchor;
                _panVelocity = Vector3.Zero;
                _zoomAnchorValid = false; // the drag decides where we look now
            }
        }
        else if (!Raylib.IsMouseButtonDown(DragButton))
        {
            _dragging = false;
        }
        else if (_dragging && Raylib.GetMouseDelta() != Vector2.Zero)
        {
            DragTo(mouse);
        }
    }

    private void Process(float dt, bool pointerOverUi, bool keyboardCaptured)
    {
        UpdateRotation(dt, keyboardCaptured);
        UpdateZoom(dt);

        // Dragging owns the position outright; smoothed panning would fight it.
        if (_dragging)
        {
            return;
        }

        Vector2 input = ReadPanInput(pointerOverUi, keyboardCaptured);

        // Panning steers the view away from whatever the zoom was pinned to, so
        // stop re-anchoring rather than having the two tug against each other.
        if (input != Vector2.Zero)
        {
            _zoomAnchorValid = false;
        }

        float speed = Mathf.Lerp(MoveSpeedMinZoom, MoveSpeedMaxZoom, _zoom);
        if (!keyboardCaptured && (Raylib.IsKeyDown(KeyboardKey.LeftShift) || Raylib.IsKeyDown(KeyboardKey.RightShift)))
        {
            speed *= FastMoveMultiplier;
        }

        // Pan relative to where the camera is facing, not to world axes.
        float yaw = Mathf.DegToRad(_rotationAngle);
        float cos = Mathf.Cos(yaw), sin = Mathf.Sin(yaw);
        Vector3 target = new Vector3(
            input.X * cos + input.Y * sin, 0f, -input.X * sin + input.Y * cos) * speed;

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
    private Vector2 ReadPanInput(bool pointerOverUi, bool keyboardCaptured)
    {
        var input = keyboardCaptured ? Vector2.Zero : new Vector2(
            Axis2(KeyboardKey.D, KeyboardKey.Right, KeyboardKey.A, KeyboardKey.Left),
            Axis2(KeyboardKey.S, KeyboardKey.Down, KeyboardKey.W, KeyboardKey.Up));

        if (EdgeScrollEnabled && input == Vector2.Zero)
        {
            input = ReadEdgeScroll(pointerOverUi);
        }

        return input.LengthSquared() > 1f ? input.Normalized() : input;
    }

    private Vector2 ReadEdgeScroll(bool pointerOverUi)
    {
        // Over UI only the window's outermost pixels scroll: otherwise the editor
        // panel along the left edge would constantly drag the view, while the HUD's
        // full-width top bar would stop the top edge from ever scrolling.
        if (!Raylib.IsWindowFocused() || !Raylib.IsCursorOnScreen())
        {
            return Vector2.Zero; // pointer left the window
        }

        Vector2 mouse = Raylib.GetMousePosition();
        // A window that opens under a resting pointer near its edge would pan
        // off the map centre before the user did anything: wait until the
        // pointer has actually moved.
        _startPointer ??= mouse;
        if (!_pointerMoved)
        {
            if (Vector2.DistanceSquared(mouse, _startPointer.Value) < 4f)
            {
                return Vector2.Zero;
            }
            _pointerMoved = true;
        }
        var size = new Vector2(Raylib.GetScreenWidth(), Raylib.GetScreenHeight());
        int margin = pointerOverUi ? 1 : EdgeScrollMargin;

        var edge = Vector2.Zero;
        if (mouse.X <= margin)
        {
            edge.X = -1f;
        }
        else if (mouse.X >= size.X - 1 - margin)
        {
            edge.X = 1f;
        }
        // The camera looks down -Z, so the top of the screen is -Z, matching what
        // W produces on the keyboard.
        if (mouse.Y <= margin)
        {
            edge.Y = -1f;
        }
        else if (mouse.Y >= size.Y - 1 - margin)
        {
            edge.Y = 1f;
        }

        return edge;
    }

    private static float Axis(KeyboardKey positive, KeyboardKey negative)
    {
        return (Raylib.IsKeyDown(positive) ? 1f : 0f) - (Raylib.IsKeyDown(negative) ? 1f : 0f);
    }

    private static float Axis2(KeyboardKey pos1, KeyboardKey pos2, KeyboardKey neg1, KeyboardKey neg2)
    {
        float p = Raylib.IsKeyDown(pos1) || Raylib.IsKeyDown(pos2) ? 1f : 0f;
        float n = Raylib.IsKeyDown(neg1) || Raylib.IsKeyDown(neg2) ? 1f : 0f;
        return p - n;
    }

    /// <summary>
    /// Queue a zoom step. The actual zoom eases in over the following frames,
    /// anchored so the ground point under the cursor stays put the whole way.
    /// </summary>
    private void RequestZoom(Vector2 screenPosition, float delta)
    {
        _zoomTarget = Mathf.Clamp(_zoomTarget + delta, 0f, 1f);
        _zoomAnchorScreen = screenPosition;
        _zoomAnchorValid = TryGroundPoint(screenPosition, out _zoomAnchorWorld);
    }

    /// <summary>Ease the zoom towards its target, re-pinning the anchor each step.</summary>
    private void UpdateZoom(float dt)
    {
        if (Mathf.Abs(_zoomTarget - _zoom) < 0.0005f)
        {
            if (_zoom != _zoomTarget)
            {
                _zoom = _zoomTarget;
                ApplyZoom();
                ReanchorZoom();
            }
            return;
        }

        _zoom = Mathf.Lerp(_zoom, _zoomTarget, Mathf.Min(1f, ZoomSmoothing * dt));
        ApplyZoom();
        ReanchorZoom();
    }

    /// <summary>Shift the rig so the anchored world point sits under its screen point again.</summary>
    private void ReanchorZoom()
    {
        if (_zoomAnchorValid && TryGroundPoint(_zoomAnchorScreen, out Vector3 current))
        {
            ApplyPosition(Position + (_zoomAnchorWorld - current));
        }
        else
        {
            ApplyPosition(Position);
        }
    }

    private void ApplyZoom()
    {
        _stickDistance = Mathf.Lerp(StickMinZoom, StickMaxZoom, _zoom);
        _swivelAngle = Mathf.Lerp(SwivelMinZoom, SwivelMaxZoom, _zoom);

        // The ray helpers below read the matrices, which must reflect the
        // distance and pitch we just changed.
        UpdateMatrices();
    }

    /// <summary>Ease the turn rate towards the Q/E input so rotation starts and stops gently.</summary>
    private void UpdateRotation(float dt, bool keyboardCaptured)
    {
        float target = keyboardCaptured ? 0f : Axis(KeyboardKey.E, KeyboardKey.Q) * RotationSpeed;
        _rotationVelocity = Mathf.Lerp(_rotationVelocity, target, Mathf.Min(1f, RotationSmoothing * dt));

        if (Mathf.Abs(_rotationVelocity) < 0.01f)
        {
            _rotationVelocity = 0f;
            return;
        }
        AdjustRotation(_rotationVelocity * dt);
    }

    private void AdjustRotation(float delta)
    {
        _rotationAngle += delta;
        if (_rotationAngle < 0f)
        {
            _rotationAngle += 360f;
        }
        else if (_rotationAngle >= 360f)
        {
            _rotationAngle -= 360f;
        }
        UpdateMatrices();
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
        (Vector3 from, Vector3 direction) = ScreenRay(screenPosition);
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
        UpdateMatrices();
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
