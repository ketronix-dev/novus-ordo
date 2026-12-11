using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Play-mode input: select a unit with the left button, preview a path by
/// hovering, send the unit along it with the right button. Inactive while the
/// editor is in edit mode.
/// </summary>
public sealed class HexGameUI
{
    private HexCell _currentCell;
    private HexUnit _selectedUnit;
    private bool _active;

    public HexGrid Grid { get; set; }

    /// <summary>The cell under the mouse this frame, or null (also null over UI).</summary>
    public Func<HexCell> CellUnderCursor { get; set; }

    public void SetEditMode(bool toggle)
    {
        _active = !toggle;
        if (Grid != null)
        {
            Grid.ShowUI(!toggle);
            Grid.ClearPath();
        }
        // Editing an invisible map is impractical, so reveal everything while editing.
        HexGridChunk.SetEditMode(toggle);
    }

    /// <summary>Handle this frame's mouse input; call once per frame.</summary>
    public void Update(bool pointerOverUi)
    {
        if (!_active || Grid == null || pointerOverUi)
        {
            return;
        }
        if (_selectedUnit?.Location == null)
        {
            _selectedUnit = null; // removed, or gone with the map
        }

        if (Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            DoSelection();
        }
        else if (Raylib.IsMouseButtonPressed(MouseButton.Right))
        {
            if (_selectedUnit != null)
            {
                DoMove();
            }
        }
        else if (_selectedUnit != null)
        {
            DoPathfinding();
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
        if (Grid.HasPath && _selectedUnit != null)
        {
            _selectedUnit.Travel(Grid.GetPath());
            Grid.ClearPath();
        }
    }

    private bool UpdateCurrentCell()
    {
        HexCell cell = CellUnderCursor?.Invoke();
        if (cell != _currentCell)
        {
            _currentCell = cell;
            return true;
        }
        return false;
    }
}
