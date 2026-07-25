using Godot;

namespace NovusOrdo;

public partial class HexGameUI : Node
{
    private HexGrid _grid;

    [Export]
    public HexGrid Grid
    {
        get
        {
            if (_grid == null && GridPath != null && !GridPath.IsEmpty)
            {
                _grid = GetNodeOrNull<HexGrid>(GridPath);
            }
            return _grid;
        }
        set => _grid = value;
    }

    [Export] public NodePath GridPath { get; set; } = "../HexGrid";

    private HexCell _currentCell;
    private HexUnit _selectedUnit;

    public void SetEditMode(bool toggle)
    {
        SetProcess(!toggle);
        SetProcessUnhandledInput(!toggle);
        if (Grid != null)
        {
            Grid.ShowUI(!toggle);
            Grid.ClearPath();
        }
        // Editing an invisible map is impractical, so reveal everything while editing.
        HexGridChunk.SetEditMode(toggle);
    }

    public override void _Ready()
    {
        if (Grid == null && GridPath != null && !GridPath.IsEmpty)
        {
            Grid = GetNodeOrNull<HexGrid>(GridPath);
        }
        // The editor starts in edit mode, so game-UI input is off until
        // HexMapEditor.SetEditMode(false) hands control over.
        SetProcess(false);
        SetProcessUnhandledInput(false);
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
        if (Grid == null) return;
        Grid.ClearPath();
        UpdateCurrentCell();
        if (_currentCell != null)
        {
            _selectedUnit = _currentCell.Unit;
        }
    }

    private void DoPathfinding()
    {
        if (Grid == null) return;
        if (UpdateCurrentCell())
        {
            if (_currentCell != null && _selectedUnit != null && _selectedUnit.IsValidDestination(_currentCell))
            {
                Grid.FindPath(_selectedUnit.Location, _currentCell, _selectedUnit);
            }
            else
            {
                Grid.ClearPath();
            }
        }
    }

    private void DoMove()
    {
        if (Grid == null) return;
        if (Grid.HasPath && _selectedUnit != null)
        {
            _selectedUnit.Travel(Grid.GetPath());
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
        if (Grid == null) return null;
        Viewport viewport = GetViewport();
        if (viewport == null) return null;
        Camera3D camera = viewport.GetCamera3D();
        if (camera == null) return null;

        Vector2 screenPosition = viewport.GetMousePosition();
        Vector3 from = camera.ProjectRayOrigin(screenPosition);
        Vector3 to = from + camera.ProjectRayNormal(screenPosition) * 2000f;

        var query = PhysicsRayQueryParameters3D.Create(from, to);
        var world = viewport.World3D;
        if (world == null) return null;
        var hit = world.DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0)
        {
            return Grid.GetCell((Vector3)hit["position"]);
        }
        return null;
    }
}
