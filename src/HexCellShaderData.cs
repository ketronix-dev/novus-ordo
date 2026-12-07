namespace NovusOrdo;

/// <summary>
/// Owns a small RGBA8 texture holding per-cell data for the terrain/water/road
/// shaders. Each pixel maps to one cell (by <see cref="HexCell.Index"/>):
///   - red    = visibility (255 visible, 0 hidden) for fog of war;
///   - green  = exploration (255 once seen, and it stays set);
///   - blue   = "currently animating" flag, so a cell is only queued once.
/// Visibility changes are animated over ~1 second unless
/// <see cref="ImmediateMode"/> is set. Writes are flushed to the GPU once per
/// frame, and processing stops when nothing is animating.
/// </summary>
public sealed class HexCellShaderData
{
    /// <summary>Byte-per-second rate of visibility fades (255 => ~1 second).</summary>
    private const float TransitionSpeed = 255f;

    private byte[] _cellData;
    private int _width;
    private int _height;
    private bool _active;

    /// <summary>RGBA8 texels, one per cell; the renderer uploads them when <see cref="Dirty"/>.</summary>
    public byte[] Data => _cellData;
    public int Width => _width;
    public int Height => _height;

    /// <summary>Set whenever <see cref="Data"/> changed since the renderer last took it.</summary>
    public bool Dirty { get; set; }

    private readonly List<HexCell> _transitioningCells = new();
    private bool _needsVisibilityReset;

    /// <summary>When true, visibility snaps instead of fading (used while loading).</summary>
    public bool ImmediateMode { get; set; }

    /// <summary>The grid owning these cells, needed to recompute all vision.</summary>
    public HexGrid Grid { get; set; }

    /// <summary>(Re)create the cell-data texture sized to the map and publish it.</summary>
    public void Initialize(int x, int z)
    {
        _width = x;
        _height = z;
        _cellData = new byte[x * z * 4]; // zero-initialized: hidden + terrain 0

        Dirty = true;

        _transitioningCells.Clear();
        _active = true;
    }

    public void RefreshTerrain(HexCell cell)
    {
        _cellData[cell.Index * 4 + 3] = (byte)cell.TerrainTypeIndex;
        _active = true;
    }

    public void RefreshVisibility(HexCell cell)
    {
        int i = cell.Index * 4;
        if (ImmediateMode)
        {
            _cellData[i] = cell.IsVisible ? (byte)255 : (byte)0;
            _cellData[i + 1] = cell.IsExplored ? (byte)255 : (byte)0;
        }
        else if (_cellData[i + 2] != 255)
        {
            // Blue flags "already queued", so a cell that flickers in and out of
            // sight mid-transition isn't added to the list twice.
            _cellData[i + 2] = 255;
            _transitioningCells.Add(cell);
        }
        _active = true;
    }

    /// <summary>
    /// Publish an arbitrary 0-1 value for the terrain shader's data-visualization
    /// mode (used to inspect map generation). Capped at 254 because 255 in this
    /// channel marks a cell as mid visibility-transition.
    /// </summary>
    public void SetMapData(HexCell cell, float data)
    {
        _cellData[cell.Index * 4 + 2] =
            data < 0f ? (byte)0 : (data < 1f ? (byte)(data * 254f) : (byte)254);
        _active = true;
    }

    /// <summary>
    /// A cell's view elevation changed, which can affect what any unit can see.
    /// Working out the delta is hard, so schedule one full recompute instead.
    /// </summary>
    public void ViewElevationChanged()
    {
        _needsVisibilityReset = true;
        _active = true;
    }

    /// <summary>Advance visibility transitions; call once per frame.</summary>
    public void Update(float delta)
    {
        if (!_active)
        {
            return;
        }

        if (_needsVisibilityReset)
        {
            _needsVisibilityReset = false;
            Grid?.ResetVisibility();
        }

        int step = (int)(delta * TransitionSpeed);
        if (step == 0)
        {
            step = 1; // guarantee progress even at very high frame rates
        }

        for (int i = 0; i < _transitioningCells.Count; i++)
        {
            if (!UpdateCellData(_transitioningCells[i], step))
            {
                // Order doesn't matter, so swap the last entry into this slot
                // instead of shifting the whole tail.
                _transitioningCells[i--] = _transitioningCells[^1];
                _transitioningCells.RemoveAt(_transitioningCells.Count - 1);
            }
        }

        Dirty = true;
        _active = _transitioningCells.Count > 0;
    }

    /// <summary>Advance one cell's fade. Returns false once it has settled.</summary>
    private bool UpdateCellData(HexCell cell, int delta)
    {
        int i = cell.Index * 4;
        bool stillUpdating = false;

        if (cell.IsExplored && _cellData[i + 1] < 255)
        {
            stillUpdating = true;
            int t = _cellData[i + 1] + delta;
            _cellData[i + 1] = t >= 255 ? (byte)255 : (byte)t;
        }

        if (cell.IsVisible)
        {
            if (_cellData[i] < 255)
            {
                stillUpdating = true;
                int t = _cellData[i] + delta;
                _cellData[i] = t >= 255 ? (byte)255 : (byte)t;
            }
        }
        else if (_cellData[i] > 0)
        {
            stillUpdating = true;
            int t = _cellData[i] - delta;
            _cellData[i] = t < 0 ? (byte)0 : (byte)t;
        }

        if (!stillUpdating)
        {
            _cellData[i + 2] = 0; // clear the "queued" flag
        }
        return stillUpdating;
    }
}
