using Godot;

namespace NovusOrdo;

public partial class HexGameUI : Node
{
    [Export] public HexGrid Grid { get; set; }

    private HexCell _currentCell;
    private HexUnit _selectedUnit;

    public void SetEditMode(bool toggle)
    {
        SetProcess(!toggle);
        SetProcessUnhandledInput(!toggle);
        Grid.ShowUI(!toggle);
        Grid.ClearPath();
    }

    public override void _Ready()
    {
        SetEditMode(false); // Initially false in Unity tutorial, but in our project HexMapEditor starts ON.
        // Wait, ColorPalette sets edit mode. We'll handle it there.
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Left && mb.Pressed)
            {
                DoSelection();
            }
            else if (mb.ButtonIndex == MouseButton.Right && mb.Pressed)
            {
                if (_selectedUnit != null)
                {
                    DoMove();
                }
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if (_selectedUnit != null)
            {
                DoPathfinding();
            }
        }
    }

    private void DoSelection()
    {
        Grid.ClearPath();
        UpdateCurrentCell();
        if (_currentCell != null)
        {
            _selectedUnit = _currentCell.Unit;
        }
    }

    private void DoPathfinding()
    {
        if (UpdateCurrentCell())
        {
            if (_currentCell != null && _selectedUnit.IsValidDestination(_currentCell))
            {
                Grid.FindPath(_selectedUnit.Location, _currentCell, 24);
            }
            else
            {
                Grid.ClearPath();
            }
        }
    }

    private void DoMove()
    {
        if (Grid.HasPath)
        {
            _selectedUnit.Location = _currentCell;
            Grid.ClearPath();
        }
    }

    private bool UpdateCurrentCell()
    {
        HexCell cell = GetCellUnderCursor();
        if (cell != _currentCell)
        {
            _currentCell = cell;
            return true;
        }
        return false;
    }

    private HexCell GetCellUnderCursor()
    {
        Viewport viewport = GetViewport();
        Camera3D camera = viewport.GetCamera3D();
        if (camera == null) return null;

        Vector2 screenPosition = viewport.GetMousePosition();
        Vector3 from = camera.ProjectRayOrigin(screenPosition);
        Vector3 to = from + camera.ProjectRayNormal(screenPosition) * 2000f;

        var query = PhysicsRayQueryParameters3D.Create(from, to);
        var hit = GetViewport().World3D.DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0)
        {
            return Grid.GetCell((Vector3)hit["position"]);
        }
        return null;
    }
}
