using System.Collections.Generic;
using Godot;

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
public partial class HexCellShaderData : Node
{
    /// <summary>Byte-per-second rate of visibility fades (255 => ~1 second).</summary>
    private const float TransitionSpeed = 255f;

    private Image _cellImage;
    private ImageTexture _cellTexture;
    private byte[] _cellData;
    private int _width;
    private int _height;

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

        _cellImage = Image.CreateEmpty(x, z, false, Image.Format.Rgba8);
        _cellImage.SetData(x, z, false, Image.Format.Rgba8, _cellData);
        _cellTexture = ImageTexture.CreateFromImage(_cellImage);

        // Texel size vector: (1/w, 1/h, w, h) — matches the shader's expectations.
        var texel = new Vector4(1f / x, 1f / z, x, z);
        HexGridChunk.SetCellData(_cellTexture, texel);

        _transitioningCells.Clear();
        SetProcess(true);
    }

    public void RefreshTerrain(HexCell cell)
    {
        _cellData[cell.Index * 4 + 3] = (byte)cell.TerrainTypeIndex;
        SetProcess(true);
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
        SetProcess(true);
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
        SetProcess(true);
    }

    /// <summary>
    /// A cell's view elevation changed, which can affect what any unit can see.
    /// Working out the delta is hard, so schedule one full recompute instead.
    /// </summary>
    public void ViewElevationChanged()
    {
        _needsVisibilityReset = true;
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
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

        _cellImage.SetData(_width, _height, false, Image.Format.Rgba8, _cellData);
        _cellTexture.Update(_cellImage);

        SetProcess(_transitioningCells.Count > 0);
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
