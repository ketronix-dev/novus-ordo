
using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// In-game map editor. Paints the cell under the cursor with the settings
/// chosen in <see cref="EditorPanel"/>, and handles unit placement keys.
/// </summary>
public sealed class HexMapEditor
{
    public HexGrid HexGrid;

    private readonly HexGameUI _gameUI;

    /// <summary>The cell under the mouse this frame, or null.</summary>
    public Func<HexCell> CellUnderCursor { get; set; }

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
    private bool _applyOwner;
    private int _activeOwner;
    private int _brushSize;

    private OptionalToggle _riverMode = OptionalToggle.Ignore;
    private OptionalToggle _roadMode = OptionalToggle.Ignore;
    private OptionalToggle _walledMode = OptionalToggle.Ignore;

    private bool _editMode;

    private bool _isDrag;
    private HexDirection _dragDirection;
    private HexCell _previousCell;

    public HexMapEditor(HexGrid grid, HexGameUI gameUI)
    {
        HexGrid = grid;
        _gameUI = gameUI;
        HexGridChunk.SetShowGrid(false);

        // The generator is owned by the editor, so no scene wiring is required.
        _mapGenerator = new HexMapGenerator { Grid = HexGrid };
    }

    public bool GenerateMapOnStart = true;

    /// <summary>
    /// Seed for the startup map. Fixed so every launch opens the same world,
    /// which keeps iteration predictable.
    /// </summary>
    public int StartupSeed = 1208905299;

    public void GenerateStartupMap()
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

        Console.WriteLine($"Generated starting map (seed {StartupSeed}).");
    }

    /// <summary>Handle this frame's keyboard and mouse input; call once per frame.</summary>
    public void Update(bool pointerOverUi, bool keyboardCaptured)
    {
        if (!keyboardCaptured && Raylib.IsKeyPressed(KeyboardKey.U))
        {
            if (Raylib.IsKeyDown(KeyboardKey.LeftShift) || Raylib.IsKeyDown(KeyboardKey.RightShift))
            {
                DestroyUnit();
            }
            else
            {
                CreateUnit();
            }
        }

        if (Raylib.IsMouseButtonDown(MouseButton.Left))
        {
            if (pointerOverUi)
            {
                _previousCell = null;
            }
            else
            {
                HandleInput();
            }
        }
        else
        {
            _previousCell = null;
        }
    }

    private void HandleInput()
    {
        HexCell currentCell = CellUnderCursor?.Invoke();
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

    private void CreateUnit()
    {
        HexCell cell = GetCellUnderCursor();
        if (cell != null && cell.Unit == null)
        {
            HexGrid.AddUnit(
                HexGrid.InstantiateUnit(),
                cell,
                Random.Shared.NextSingle() * 360f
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

    private HexCell GetCellUnderCursor() => CellUnderCursor?.Invoke();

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
        if (_applyOwner)
        {
            cell.Owner = _activeOwner;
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
    public void SetApplyOwner(bool apply) => _applyOwner = apply;
    public void SetOwner(float owner) => _activeOwner = (int)owner;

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

    public bool EditMode => _editMode;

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

    /// <summary>Where saved maps live: the per-user data folder.</summary>
    public static readonly string MapDir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovusOrdo", "maps");

    public void SetCameraLocked(bool locked)
    {
        HexMapCamera.Locked = locked;
    }

    private HexMapGenerator _mapGenerator;
    private bool _generateMaps = true;

    public bool GenerateMaps => _generateMaps;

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

    public bool Wrapping => _wrapping;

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
    /// store negative (sunken) values, 5 records east-west wrapping, 6 adds the
    /// cell's owning faction, 7 its natural resource and amount, 8 any number
    /// of resources per cell. Older files still load.
    /// </summary>
    private const int MapFileVersion = 8;

    /// <summary>Save the current map to user://maps/&lt;name&gt;.map.</summary>
    private static string MapPath(string mapName) => System.IO.Path.Combine(MapDir, mapName + ".map");

    /// <summary>A map name is a plain file name: no folders, nothing hidden.</summary>
    public static bool IsValidMapName(string mapName) =>
        !string.IsNullOrWhiteSpace(mapName) &&
        mapName.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 &&
        !mapName.StartsWith('.');

    public void SaveMap(string mapName)
    {
        if (!IsValidMapName(mapName))
        {
            return;
        }

        using var memory = new System.IO.MemoryStream();
        using (var writer = new System.IO.BinaryWriter(memory))
        {
            writer.Write(MapFileVersion);
            HexGrid.Save(writer);
        }
        byte[] data = memory.ToArray();

        string path = MapPath(mapName);
        string temp = path + ".tmp"; // not *.map, so a failed save never lists
        try
        {
            System.IO.Directory.CreateDirectory(MapDir);
            // Write aside, then swap in: a crash or full disk mid-write leaves the old save whole.
            System.IO.File.WriteAllBytes(temp, data);
            System.IO.File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not write {path}: {e.Message}");
            return;
        }
        Console.WriteLine($"Saved map '{mapName}' ({data.Length} bytes).");
    }

    public void LoadMap(string mapName)
    {
        if (!IsValidMapName(mapName))
        {
            return;
        }
        string path = MapPath(mapName);
        if (!System.IO.File.Exists(path))
        {
            Console.Error.WriteLine($"File does not exist: {path}");
            return;
        }

        try
        {
            byte[] data = System.IO.File.ReadAllBytes(path);
            using var memory = new System.IO.MemoryStream(data);
            using var reader = new System.IO.BinaryReader(memory);
            int header = reader.ReadInt32();
            if (header < 0 || header > MapFileVersion)
            {
                Console.Error.WriteLine($"Unknown map format {header}");
                return;
            }
            if (!HexGrid.Load(reader, header))
            {
                Console.Error.WriteLine($"Could not load {path}: unsupported map size.");
                return;
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or
            IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            // EndOfStreamException is an IOException. Cells may be half-read by now: start a blank map.
            Console.Error.WriteLine($"Could not load {path}: {e.Message}");
            HexGrid.CreateMap(HexGrid.CellCountXValue, HexGrid.CellCountZValue, HexGrid.Wrapping);
            return;
        }
        HexMapCamera.ValidatePosition();
        HexGrid.ShowUI(false);
        Console.WriteLine($"Loaded map '{mapName}'.");
    }

    public void DeleteMap(string mapName)
    {
        if (!IsValidMapName(mapName))
        {
            return;
        }
        string path = MapPath(mapName);
        try
        {
            System.IO.File.Delete(path); // no error when it is already gone
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not delete {path}: {e.Message}");
        }
    }

    public string[] ListMaps()
    {
        if (!System.IO.Directory.Exists(MapDir))
        {
            return Array.Empty<string>();
        }
        var names = new List<string>();
        try
        {
            foreach (string f in System.IO.Directory.GetFiles(MapDir, "*.map"))
            {
                names.Add(System.IO.Path.GetFileNameWithoutExtension(f));
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not list {MapDir}: {e.Message}");
        }
        names.Sort(StringComparer.Ordinal);
        return names.ToArray();
    }
}
