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
    [Export] public NodePath GameUIPath = "../HexGameUI";

    private HexGameUI _gameUI;

    private enum OptionalToggle { Ignore, Yes, No }

    private int _activeTerrainTypeIndex = -1;
    private int _activeElevation;
    private int _activeWaterLevel;
    private int _activeUrbanLevel;
    private int _activeFarmLevel;
    private int _activePlantLevel;
    private int _activeSpecialIndex;
    private bool _applyElevation = true;
    private bool _applyWaterLevel = true;
    private bool _applyUrbanLevel;
    private bool _applyFarmLevel;
    private bool _applyPlantLevel;
    private bool _applySpecialIndex;
    private int _brushSize;

    private OptionalToggle _riverMode = OptionalToggle.Ignore;
    private OptionalToggle _roadMode = OptionalToggle.Ignore;
    private OptionalToggle _walledMode = OptionalToggle.Ignore;

    private bool _editMode;

    private bool _isDrag;
    private HexDirection _dragDirection;
    private HexCell _previousCell;

    public override void _Ready()
    {
        if (HexGrid == null && !HexGridPath.IsEmpty)
        {
            HexGrid = GetNodeOrNull<HexGrid>(HexGridPath);
        }
        if (!GameUIPath.IsEmpty)
        {
            _gameUI = GetNodeOrNull<HexGameUI>(GameUIPath);
        }
        HexGridChunk.SetShowGrid(false);

        // The generator is owned by the editor, so no scene wiring is required.
        _mapGenerator = new HexMapGenerator { Name = "HexMapGenerator", Grid = HexGrid };
        AddChild(_mapGenerator);

        if (GenerateMapOnStart)
        {
            // Deferred so the whole scene (grid, camera, UI) has finished _Ready
            // before we replace the grid's blank starting map.
            CallDeferred(nameof(GenerateStartupMap));
        }
    }

    /// <summary>Start on a generated landscape rather than a blank slab of sand.</summary>
    [Export] public bool GenerateMapOnStart = true;

    /// <summary>
    /// Seed for the startup map. Fixed so every launch opens the same world,
    /// which keeps iteration predictable.
    /// </summary>
    [Export] public int StartupSeed = 1208905299;

    private void GenerateStartupMap()
    {
        if (HexGrid == null || _mapGenerator == null)
        {
            return;
        }

        _mapGenerator.UseFixedSeed = true;
        _mapGenerator.Seed = StartupSeed;
        CreateNewMap(HexGrid.CellCountXValue, HexGrid.CellCountZValue);
        // Only the startup map is pinned; maps made from the menu stay varied.
        _mapGenerator.UseFixedSeed = false;

        GD.Print($"Generated starting map (seed {StartupSeed}).");
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.Echo)
        {
            if (keyEvent.Keycode == Key.U)
            {
                if (keyEvent.ShiftPressed)
                {
                    DestroyUnit();
                }
                else
                {
                    CreateUnit();
                }
                return;
            }
        }

        if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                HandleInput(mb.Position);
            }
            else
            {
                _previousCell = null;
            }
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
            _previousCell = null;
            return;
        }

        Viewport viewport = GetViewport();
        Camera3D camera = viewport.GetCamera3D();
        if (camera == null || HexGrid == null)
        {
            _previousCell = null;
            return;
        }

        Vector3 from = camera.ProjectRayOrigin(screenPosition);
        Vector3 to = from + camera.ProjectRayNormal(screenPosition) * 2000f;

        var query = PhysicsRayQueryParameters3D.Create(from, to);
        Godot.Collections.Dictionary hit = GetViewport().World3D.DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0)
        {
            var point = (Vector3)hit["position"];
            HexCell currentCell = HexGrid.GetCell(point);
            if (currentCell == null)
            {
                _previousCell = null;
                return;
            }
            if (_previousCell != null && _previousCell != currentCell)
            {
                ValidateDrag(currentCell);
            }
            else
            {
                _isDrag = false;
            }
            if (_editMode)
            {
                EditCells(currentCell);
            }
            _previousCell = currentCell;
        }
        else
        {
            _previousCell = null;
        }
    }

    private void CreateUnit()
    {
        HexCell cell = GetCellUnderCursor();
        if (cell != null && cell.Unit == null)
        {
            HexGrid.AddUnit(
                HexGrid.InstantiateUnit(),
                cell,
                (float)GD.RandRange(0f, 360f)
            );
        }
    }

    private void DestroyUnit()
    {
        HexCell cell = GetCellUnderCursor();
        if (cell != null && cell.Unit != null)
        {
            HexGrid.RemoveUnit(cell.Unit);
        }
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
            return HexGrid.GetCell((Vector3)hit["position"]);
        }
        return null;
    }

    private void ValidateDrag(HexCell currentCell)
    {
        for (_dragDirection = HexDirection.NE; _dragDirection <= HexDirection.NW; _dragDirection++)
        {
            if (_previousCell.GetNeighbor(_dragDirection) == currentCell)
            {
                _isDrag = true;
                return;
            }
        }
        _isDrag = false;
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
        if (_activeTerrainTypeIndex >= 0)
        {
            cell.TerrainTypeIndex = _activeTerrainTypeIndex;
        }
        if (_applyElevation)
        {
            cell.Elevation = _activeElevation;
        }
        if (_applyWaterLevel)
        {
            cell.WaterLevel = _activeWaterLevel;
        }
        if (_applyUrbanLevel)
        {
            cell.UrbanLevel = _activeUrbanLevel;
        }
        if (_applyFarmLevel)
        {
            cell.FarmLevel = _activeFarmLevel;
        }
        if (_applyPlantLevel)
        {
            cell.PlantLevel = _activePlantLevel;
        }
        if (_applySpecialIndex)
        {
            cell.SpecialIndex = _activeSpecialIndex;
        }
        if (_riverMode == OptionalToggle.No)
        {
            cell.RemoveRiver();
        }
        if (_roadMode == OptionalToggle.No)
        {
            cell.RemoveRoads();
        }
        if (_walledMode != OptionalToggle.Ignore)
        {
            cell.Walled = _walledMode == OptionalToggle.Yes;
        }
        if (_isDrag)
        {
            HexCell otherCell = cell.GetNeighbor(_dragDirection.Opposite());
            if (otherCell != null)
            {
                if (_riverMode == OptionalToggle.Yes)
                {
                    otherCell.SetOutgoingRiver(_dragDirection);
                }
                if (_roadMode == OptionalToggle.Yes)
                {
                    otherCell.AddRoad(_dragDirection);
                }
            }
        }
    }

    public void SetRiverMode(int mode)
    {
        _riverMode = (OptionalToggle)mode;
    }

    public void SetRoadMode(int mode)
    {
        _roadMode = (OptionalToggle)mode;
    }

    public void SetWalledMode(int mode)
    {
        _walledMode = (OptionalToggle)mode;
    }

    public void SetTerrainTypeIndex(int index)
    {
        _activeTerrainTypeIndex = index;
    }

    public void SetElevation(float elevation)
    {
        _activeElevation = (int)elevation;
    }

    public void SetApplyWaterLevel(bool apply)
    {
        _applyWaterLevel = apply;
    }

    public void SetWaterLevel(float level)
    {
        _activeWaterLevel = (int)level;
    }

    public void SetApplyUrbanLevel(bool apply) => _applyUrbanLevel = apply;
    public void SetUrbanLevel(float level) => _activeUrbanLevel = (int)level;
    public void SetApplyFarmLevel(bool apply) => _applyFarmLevel = apply;
    public void SetFarmLevel(float level) => _activeFarmLevel = (int)level;
    public void SetApplyPlantLevel(bool apply) => _applyPlantLevel = apply;
    public void SetPlantLevel(float level) => _activePlantLevel = (int)level;
    public void SetApplySpecialIndex(bool apply) => _applySpecialIndex = apply;
    public void SetSpecialIndex(float index) => _activeSpecialIndex = (int)index;

    public void SetApplyElevation(bool apply)
    {
        _applyElevation = apply;
    }

    public void SetBrushSize(float size)
    {
        _brushSize = (int)size;
    }

    public void SetEditMode(bool toggle)
    {
        _editMode = toggle;
        HexGrid?.ShowUI(!toggle);
        // Hand input ownership to the game UI when not editing (unit selection /
        // pathfinding), and take it back when editing (painting).
        _gameUI?.SetEditMode(toggle);
    }

    public void ShowMapData(bool visible)
    {
        HexGridChunk.SetShowMapData(visible);
    }

    public void ShowGrid(bool visible)
    {
        HexGridChunk.SetShowGrid(visible);
    }

    public void ShowUI(bool visible)
    {
        HexGrid?.ShowUI(visible);
    }

    // --- Save / Load / Map management --------------------------------------

    private const string MapDir = "user://maps/";

    public void SetCameraLocked(bool locked)
    {
        HexMapCamera.Locked = locked;
    }

    private HexMapGenerator _mapGenerator;
    private bool _generateMaps = true;

    /// <summary>Whether "New Map" generates a landscape or produces a blank map.</summary>
    public void SetGenerateMaps(bool toggle)
    {
        _generateMaps = toggle;
    }

    /// <summary>The seed used for the most recently generated map.</summary>
    public int GetMapSeed()
    {
        return _mapGenerator?.Seed ?? 0;
    }

    public void SetUseFixedSeed(bool toggle)
    {
        if (_mapGenerator != null)
        {
            _mapGenerator.UseFixedSeed = toggle;
        }
    }

    public void SetMapSeed(int seed)
    {
        if (_mapGenerator != null)
        {
            _mapGenerator.Seed = seed;
        }
    }

    private bool _wrapping = false;

    /// <summary>Whether new maps join their east and west edges into a cylinder.</summary>
    public void SetWrapping(bool toggle)
    {
        _wrapping = toggle;
    }

    public void CreateNewMap(int x, int z)
    {
        if (_generateMaps)
        {
            _mapGenerator.GenerateMap(x, z, _wrapping);
            HexMapCamera.ValidatePosition();
            HexGrid.ShowUI(false);
        }
        else if (HexGrid.CreateMap(x, z, _wrapping))
        {
            HexMapCamera.ValidatePosition();
            HexGrid.ShowUI(false);
        }
    }

    /// <summary>
    /// Map format version: 1 added the map size, 2 added units, 3 added the
    /// per-cell exploration state, 4 offsets elevation so generated maps can
    /// store negative (sunken) values, 5 records east-west wrapping. Older files
    /// still load.
    /// </summary>
    private const int MapFileVersion = 5;

    /// <summary>Save the current map to user://maps/&lt;name&gt;.map.</summary>
    public void SaveMap(string mapName)
    {
        if (string.IsNullOrEmpty(mapName))
        {
            return;
        }
        DirAccess.MakeDirRecursiveAbsolute(MapDir);

        using var memory = new System.IO.MemoryStream();
        using (var writer = new System.IO.BinaryWriter(memory))
        {
            writer.Write(MapFileVersion);
            HexGrid.Save(writer);
        }
        byte[] data = memory.ToArray();

        string path = MapDir + mapName + ".map";
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file == null)
        {
            GD.PushError($"Could not write {path}: {FileAccess.GetOpenError()}");
            return;
        }
        file.StoreBuffer(data);
        GD.Print($"Saved map '{mapName}' ({data.Length} bytes).");
    }

    public void LoadMap(string mapName)
    {
        string path = MapDir + mapName + ".map";
        if (!FileAccess.FileExists(path))
        {
            GD.PushError($"File does not exist: {path}");
            return;
        }

        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        byte[] data = file.GetBuffer((long)file.GetLength());

        using var memory = new System.IO.MemoryStream(data);
        using var reader = new System.IO.BinaryReader(memory);
        int header = reader.ReadInt32();
        if (header <= MapFileVersion)
        {
            HexGrid.Load(reader, header);
            HexMapCamera.ValidatePosition();
            HexGrid.ShowUI(false);
            GD.Print($"Loaded map '{mapName}'.");
        }
        else
        {
            GD.PushWarning($"Unknown map format {header}");
        }
    }

    public void DeleteMap(string mapName)
    {
        string path = MapDir + mapName + ".map";
        if (FileAccess.FileExists(path))
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    /// <summary>Sorted list of saved map names (without extension) for the file menu.</summary>
    public string[] ListMaps()
    {
        DirAccess.MakeDirRecursiveAbsolute(MapDir);
        var names = new System.Collections.Generic.List<string>();
        using DirAccess dir = DirAccess.Open(MapDir);
        if (dir != null)
        {
            foreach (string f in dir.GetFiles())
            {
                if (f.EndsWith(".map"))
                {
                    names.Add(f.Substring(0, f.Length - 4));
                }
            }
        }
        names.Sort();
        return names.ToArray();
    }

    private bool IsPointerOverGui()
    {
        // If the mouse is hovering any Control, treat it as UI interaction.
        return GetViewport().GuiGetHoveredControl() != null;
    }
}
