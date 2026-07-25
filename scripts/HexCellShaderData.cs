using Godot;

namespace NovusOrdo;

/// <summary>
/// Owns a small RGBA8 texture holding per-cell data for the terrain/water/road
/// shaders. Each pixel maps to one cell (by <see cref="HexCell.Index"/>):
///   - alpha  = terrain type index (0-255), so changing terrain no longer needs
///              re-triangulation;
///   - red    = visibility (255 visible, 0 hidden) for fog of war;
///   - green  = exploration (255 once seen, and it stays set).
/// Writes are buffered and flushed to the GPU at most once per frame.
/// </summary>
public partial class HexCellShaderData : Node
{
    private Image _cellImage;
    private ImageTexture _cellTexture;
    private byte[] _cellData;
    private int _width;
    private int _height;
    private bool _dirty;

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

        _dirty = true;
        SetProcess(true);
    }

    public void RefreshTerrain(HexCell cell)
    {
        _cellData[cell.Index * 4 + 3] = (byte)cell.TerrainTypeIndex;
        _dirty = true;
        SetProcess(true);
    }

    public void RefreshVisibility(HexCell cell)
    {
        int i = cell.Index * 4;
        _cellData[i] = cell.IsVisible ? (byte)255 : (byte)0;
        _cellData[i + 1] = cell.IsExplored ? (byte)255 : (byte)0;
        _dirty = true;
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        if (_dirty)
        {
            _cellImage.SetData(_width, _height, false, Image.Format.Rgba8, _cellData);
            _cellTexture.Update(_cellImage);
            _dirty = false;
        }
        SetProcess(false);
    }
}
