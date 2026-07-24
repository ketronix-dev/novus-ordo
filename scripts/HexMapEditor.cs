using Godot;

namespace NovusOrdo;

/// <summary>
/// In-game map editor. Handles mouse picking against the grid collider and
/// paints cells with the currently selected color. Color selection is driven
/// by a GDScript UI panel calling <see cref="SelectColor"/>.
/// </summary>
public partial class HexMapEditor : Node
{
    [Export] public HexGrid HexGrid;

    [Export] public NodePath HexGridPath = "../HexGrid";

    private Color _activeColor = Godot.Colors.White;
    private int _activeElevation;
    private bool _applyColor = true;
    private bool _applyElevation = true;
    private int _brushSize;

    public override void _Ready()
    {
        if (HexGrid == null && !HexGridPath.IsEmpty)
        {
            HexGrid = GetNodeOrNull<HexGrid>(HexGridPath);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb &&
            mb.ButtonIndex == MouseButton.Left && mb.Pressed)
        {
            HandleInput(mb.Position);
        }
        else if (@event is InputEventMouseMotion mm &&
                 (mm.ButtonMask & MouseButtonMask.Left) != 0)
        {
            HandleInput(mm.Position);
        }
    }

    private void HandleInput(Vector2 screenPosition)
    {
        if (IsPointerOverGui())
        {
            return;
        }

        Viewport viewport = GetViewport();
        Camera3D camera = viewport.GetCamera3D();
        if (camera == null || HexGrid == null)
        {
            return;
        }

        Vector3 from = camera.ProjectRayOrigin(screenPosition);
        Vector3 to = from + camera.ProjectRayNormal(screenPosition) * 2000f;

        var query = PhysicsRayQueryParameters3D.Create(from, to);
        Godot.Collections.Dictionary hit = GetViewport().World3D.DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0)
        {
            var point = (Vector3)hit["position"];
            HexCell center = HexGrid.GetCell(point);
            if (center != null)
            {
                EditCells(center);
            }
        }
    }

    /// <summary>Edit all cells within the current brush radius around the center.</summary>
    private void EditCells(HexCell center)
    {
        int centerX = center.Coordinates.X;
        int centerZ = center.Coordinates.Z;

        for (int r = 0, z = centerZ - _brushSize; z <= centerZ; z++, r++)
        {
            for (int x = centerX - r; x <= centerX + _brushSize; x++)
            {
                EditCell(HexGrid.GetCell(new HexCoordinates(x, z)));
            }
        }
        for (int r = 0, z = centerZ + _brushSize; z > centerZ; z--, r++)
        {
            for (int x = centerX - _brushSize; x <= centerX + r; x++)
            {
                EditCell(HexGrid.GetCell(new HexCoordinates(x, z)));
            }
        }
    }

    private void EditCell(HexCell cell)
    {
        if (cell == null)
        {
            return;
        }
        if (_applyColor)
        {
            cell.Color = _activeColor;
        }
        if (_applyElevation)
        {
            cell.Elevation = _activeElevation;
        }
    }

    public void SetPaintColor(Color color)
    {
        _activeColor = color;
        _applyColor = true;
    }

    public void SetApplyColor(bool apply)
    {
        _applyColor = apply;
    }

    public void SetElevation(float elevation)
    {
        _activeElevation = (int)elevation;
    }

    public void SetApplyElevation(bool apply)
    {
        _applyElevation = apply;
    }

    public void SetBrushSize(float size)
    {
        _brushSize = (int)size;
    }

    public void ShowUI(bool visible)
    {
        HexGrid?.ShowUI(visible);
    }

    private bool IsPointerOverGui()
    {
        // If the mouse is hovering any Control, treat it as UI interaction.
        return GetViewport().GuiGetHoveredControl() != null;
    }
}
