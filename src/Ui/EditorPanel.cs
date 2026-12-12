using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// The map editor panel that drives <see cref="HexMapEditor"/>: a fixed
/// header (edit mode + terrain), a scrollable body of collapsible sections,
/// and a fixed footer of map-file actions, so everything stays reachable
/// whatever the window height. Tab hides and shows it.
/// </summary>
public sealed class EditorPanel
{
    private const float Width = 210f;
    private const float Margin = 8f;
    private const float Pad = 10f;
    private const float Row = 24f;

    private static readonly string[] TerrainNames = { "Sand", "Grass", "Swamp", "Stone", "Snow", "None" };
    private static readonly Color[] TerrainColors =
    {
        new(217, 199, 128, 255), new(82, 153, 77, 255), new(172, 194, 110, 255),
        new(140, 140, 148, 255), new(230, 235, 245, 255),
    };
    private static readonly string[] Modes = { "—", "Yes", "No" };

    private readonly HexMapEditor _editor;
    private readonly NewMapMenu _newMapMenu;
    private readonly SaveLoadMenu _saveLoadMenu;

    // Mirrors of the editor's defaults, so the panel shows what painting does.
    private bool _editMode = true;
    private int _terrain = -1;
    private int _elevation, _water, _brush, _urban, _farm, _plant, _special, _owner;
    private bool _applyElevation = true, _applyWater = true;
    private bool _applyUrban, _applyFarm, _applyPlant, _applySpecial, _applyOwner;
    private int _riverMode, _roadMode, _wallMode;
    private bool _showGrid, _showLabels;
    private readonly bool[] _open = { true, true, false, false, false };
    private float _scroll;

    public bool Visible { get; set; } = true;

    public EditorPanel(HexMapEditor editor, NewMapMenu newMapMenu, SaveLoadMenu saveLoadMenu)
    {
        _editor = editor;
        _newMapMenu = newMapMenu;
        _saveLoadMenu = saveLoadMenu;
        _editor.SetEditMode(_editMode);
    }

    public void Draw()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Tab) && !Ui.KeyboardCaptured && !Ui.ModalOpen)
        {
            Visible = !Visible;
        }
        if (!Visible)
        {
            Ui.Text("Tab: editor panel", new Vector2(10, Ui.Height - 24), 13, Ui.DimText);
            return;
        }

        float height = Ui.Height - Margin * 2f;
        var panel = new Rectangle(Margin, Margin, Width, height);
        Ui.Panel(panel);
        float x = panel.X + Pad;
        float w = Width - Pad * 2f;
        float y = panel.Y + Pad;

        if (Ui.Switch(new Rectangle(x, y, w, Row), "Edit mode", ref _editMode))
        {
            _editor.SetEditMode(_editMode);
        }
        y += Row + 6;

        Ui.Text("Terrain", new Vector2(x, y), 14, Ui.HeaderText);
        y += 20;
        float bw = (w - 6) / 3f;
        for (int i = 0; i < TerrainNames.Length; i++)
        {
            int index = i == 5 ? -1 : i;
            var r = new Rectangle(x + (i % 3) * (bw + 3), y + (i / 3) * 29, bw, 26);
            if (Ui.Button(r, TerrainNames[i], _terrain == index, index >= 0 ? TerrainColors[index] : Ui.TextColor))
            {
                _terrain = index;
                _editor.SetTerrainTypeIndex(index);
                if (index == 2 && _applyElevation && _applyWater && _water <= _elevation)
                {
                    // Start the swamp brush flooded; both sliders stay editable.
                    _elevation = Math.Min(_elevation, 5);
                    _water = _elevation + 1;
                    _editor.SetElevation(_elevation);
                    _editor.SetWaterLevel(_water);
                }
            }
        }
        y += 60;
        Ui.Separator(x, y, w);
        y += 6;

        float footer = 2 * 30 + 8;
        var body = new Rectangle(x, y, w, panel.Y + height - Pad - footer - y);
        DrawBody(body);

        float fy = panel.Y + height - Pad - footer + 8;
        Ui.Separator(x, fy - 6, w);
        if (Ui.Button(new Rectangle(x, fy, w, 26), "New Map"))
        {
            _newMapMenu.Open();
        }
        fy += 30;
        float half = (w - 4) / 2f;
        if (Ui.Button(new Rectangle(x, fy, half, 26), "Save"))
        {
            _saveLoadMenu.Open(true);
        }
        if (Ui.Button(new Rectangle(x + half + 4, fy, half, 26), "Load"))
        {
            _saveLoadMenu.Open(false);
        }
    }

    /// <summary>The collapsible sections, clipped to <paramref name="area"/> and scrollable.</summary>
    private void DrawBody(Rectangle area)
    {
        if (!Ui.ModalOpen && Raylib.CheckCollisionPointRec(Ui.Mouse, area))
        {
            _scroll -= Raylib.GetMouseWheelMove() * 30f;
        }

        float contentHeight = MeasureBody();
        _scroll = Math.Clamp(_scroll, 0f, MathF.Max(0f, contentHeight - area.Height));

        Ui.BeginScissor(new Rectangle(area.X - 2, area.Y, area.Width + 4, area.Height));
        float x = area.X, w = area.Width;
        float y = area.Y - _scroll;
        bool inside(float top) => top + Row > area.Y && top < area.Y + area.Height;

        if (Section(ref y, x, w, 0, "Elevation & Water"))
        {
            if (inside(y)) SliderRow(x, y, w, "Elevation", ref _applyElevation, ref _elevation, 0, 6, true,
                _editor.SetApplyElevation, v => _editor.SetElevation(v));
            y += Row;
            if (inside(y)) SliderRow(x, y, w, "Water", ref _applyWater, ref _water, 0, 6, true,
                _editor.SetApplyWaterLevel, v => _editor.SetWaterLevel(v));
            y += Row;
        }
        if (Section(ref y, x, w, 1, "Brush"))
        {
            bool unused = false;
            if (inside(y)) SliderRow(x, y, w, "Size", ref unused, ref _brush, 0, 4, false, null, v => _editor.SetBrushSize(v));
            y += Row;
        }
        if (Section(ref y, x, w, 2, "Features"))
        {
            if (inside(y)) SliderRow(x, y, w, "Urban", ref _applyUrban, ref _urban, 0, 3, true,
                _editor.SetApplyUrbanLevel, v => _editor.SetUrbanLevel(v));
            y += Row;
            if (inside(y)) SliderRow(x, y, w, "Farm", ref _applyFarm, ref _farm, 0, 3, true,
                _editor.SetApplyFarmLevel, v => _editor.SetFarmLevel(v));
            y += Row;
            if (inside(y)) SliderRow(x, y, w, "Plant", ref _applyPlant, ref _plant, 0, 3, true,
                _editor.SetApplyPlantLevel, v => _editor.SetPlantLevel(v));
            y += Row;
            if (inside(y)) SliderRow(x, y, w, "Special", ref _applySpecial, ref _special, 0, HexCell.CapitalSpecialIndex, true,
                _editor.SetApplySpecialIndex, v => _editor.SetSpecialIndex(v));
            y += Row;
            if (inside(y)) SliderRow(x, y, w, "Owner", ref _applyOwner, ref _owner, 0, HexTerritory.MaxFactions, true,
                _editor.SetApplyOwner, v => _editor.SetOwner(v));
            y += Row;
        }
        if (Section(ref y, x, w, 3, "Rivers / Roads / Walls"))
        {
            if (inside(y)) ModeRow(x, y, w, "River", ref _riverMode, _editor.SetRiverMode);
            y += Row + 2;
            if (inside(y)) ModeRow(x, y, w, "Road", ref _roadMode, _editor.SetRoadMode);
            y += Row + 2;
            if (inside(y)) ModeRow(x, y, w, "Walls", ref _wallMode, _editor.SetWalledMode);
            y += Row + 2;
        }
        if (Section(ref y, x, w, 4, "View"))
        {
            if (inside(y) && Ui.Checkbox(new Rectangle(x, y, w, Row - 2), "Show grid", ref _showGrid))
            {
                _editor.ShowGrid(_showGrid);
            }
            y += Row;
            if (inside(y) && Ui.Checkbox(new Rectangle(x, y, w, Row - 2), "Show labels", ref _showLabels))
            {
                _editor.ShowUI(_showLabels);
            }
            y += Row;
        }
        Ui.EndScissor();
    }

    private float MeasureBody()
    {
        int[] rows = { 2, 1, 5, 3, 2 };
        float h = 0f;
        for (int i = 0; i < rows.Length; i++)
        {
            h += Row + 4;
            if (_open[i])
            {
                h += rows[i] * (Row + (i == 3 ? 2 : 0));
            }
        }
        return h;
    }

    private bool Section(ref float y, float x, float w, int index, string title)
    {
        var r = new Rectangle(x, y, w, Row);
        string arrow = _open[index] ? "\u2212 " : "+ ";
        if (Ui.Button(r, arrow + title, false, Ui.HeaderText, 13))
        {
            _open[index] = !_open[index];
        }
        y += Row + 4;
        return _open[index];
    }

    private static void SliderRow(float x, float y, float w, string name, ref bool apply, ref int value,
        int min, int max, bool hasApply, Action<bool> setApply, Action<int> setValue)
    {
        float labelX = x;
        if (hasApply)
        {
            if (Ui.Checkbox(new Rectangle(x, y, 16, Row - 2), "", ref apply))
            {
                setApply(apply);
            }
            labelX += 20;
        }
        Ui.Text($"{name}: {value}", new Vector2(labelX, y + 4), 13, Ui.TextColor);
        var slider = new Rectangle(x + w * 0.52f, y, w * 0.48f, Row - 2);
        if (Ui.Slider(slider, ref value, min, max))
        {
            setValue(value);
        }
    }

    private static void ModeRow(float x, float y, float w, string name, ref int mode, Action<int> set)
    {
        Ui.Text(name, new Vector2(x, y + 4), 13, Ui.TextColor);
        float bw = (w * 0.62f - 4) / 3f;
        float bx = x + w * 0.38f;
        for (int i = 0; i < Modes.Length; i++)
        {
            if (Ui.Button(new Rectangle(bx + i * (bw + 2), y, bw, Row - 2), Modes[i], mode == i, null, 12))
            {
                mode = i;
                set(i);
            }
        }
    }
}
