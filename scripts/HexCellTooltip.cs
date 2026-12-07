using Godot;

namespace NovusOrdo;

/// <summary>
/// Highlights the cell under the cursor and describes it in a tooltip that
/// follows the pointer. Builds its own canvas layer, so it works independently
/// of the editor panel (which may be hidden).
/// </summary>
public partial class HexCellTooltip : Node
{
    [Export] public HexGrid Grid;
    [Export] public NodePath GridPath = "../HexGrid";

    /// <summary>Tint of the hover outline.</summary>
    [Export] public Color HighlightColor = new(1f, 0.95f, 0.6f, 0.85f);

    /// <summary>Gap between the cursor and the tooltip's corner, in pixels.</summary>
    [Export] public Vector2 CursorOffset = new(18f, 14f);

    private PanelContainer _panel;
    private ColorRect _accent;
    private Label _title;
    private Label _coords;
    private Label _body;
    private HexCell _hovered;
    private HexCellOutline _outline;

    /// <summary>
    /// One swatch per terrain index, used for the accent bar. Reading the cell's
    /// own type back as a colour is what ties the panel to the ground under the
    /// cursor without having to name it twice.
    /// </summary>
    private static readonly Color[] BiomeSwatches =
    {
        new(0.85f, 0.74f, 0.45f),   // desert
        new(0.42f, 0.68f, 0.35f),   // grassland
        new(0.35f, 0.55f, 0.45f),   // wetland
        new(0.58f, 0.58f, 0.62f),   // rock
        new(0.92f, 0.94f, 0.98f),   // snow
    };

    private static readonly Color WaterSwatch = new(0.25f, 0.60f, 0.72f);

    private static readonly string[] BiomeNames =
    {
        "Desert", "Grassland", "Wetland", "Rock", "Snow",
    };

    public override void _Ready()
    {
        if (Grid == null && !GridPath.IsEmpty)
        {
            Grid = GetNodeOrNull<HexGrid>(GridPath);
        }
        BuildUi();

        // Lives under the grid so it shares the map's transform, and is rebuilt
        // per hover rather than being a child of any one cell.
        _outline = new HexCellOutline { Name = "HoverOutline", LineColor = HighlightColor };
        (Grid as Node ?? this).AddChild(_outline);
    }

    /// <summary>
    /// Build the panel once, as a structure rather than a single block of text.
    ///
    /// The old version was one Label holding every line, which meant every line
    /// carried the same weight: the cell's name, its coordinates and its contents
    /// all read as equally important, and the eye had to parse the whole block to
    /// find any of them. Separate controls let the name lead, the coordinates sit
    /// back as reference, and the contents list quietly underneath -- and the
    /// accent bar answers "what am I pointing at" before any of the text is read.
    /// </summary>
    private void BuildUi()
    {
        var layer = new CanvasLayer { Layer = 3 };
        AddChild(layer);

        _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.055f, 0.06f, 0.075f, 0.94f),
            BorderColor = new Color(1f, 1f, 1f, 0.10f),
            ContentMarginLeft = 0,
            ContentMarginRight = 0,
            ContentMarginTop = 0,
            ContentMarginBottom = 0,
            ShadowColor = new Color(0f, 0f, 0f, 0.45f),
            ShadowSize = 6,
            ShadowOffset = new Vector2(0f, 2f),
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(5);
        _panel.AddThemeStyleboxOverride("panel", style);
        layer.AddChild(_panel);

        // Accent bar down the left edge, then the text column beside it.
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 0);
        _panel.AddChild(row);

        _accent = new ColorRect
        {
            CustomMinimumSize = new Vector2(3f, 0f),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        row.AddChild(_accent);

        var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 1);
        var pad = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        pad.AddThemeConstantOverride("margin_left", 10);
        pad.AddThemeConstantOverride("margin_right", 12);
        pad.AddThemeConstantOverride("margin_top", 7);
        pad.AddThemeConstantOverride("margin_bottom", 7);
        pad.AddChild(column);
        row.AddChild(pad);

        _title = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _title.AddThemeFontSizeOverride("font_size", 14);
        _title.AddThemeColorOverride("font_color", new Color(0.97f, 0.96f, 0.92f));
        column.AddChild(_title);

        _coords = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _coords.AddThemeFontSizeOverride("font_size", 10);
        _coords.AddThemeColorOverride("font_color", new Color(0.62f, 0.66f, 0.74f));
        column.AddChild(_coords);

        _body = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _body.AddThemeFontSizeOverride("font_size", 12);
        _body.AddThemeColorOverride("font_color", new Color(0.80f, 0.83f, 0.87f));
        column.AddChild(_body);

        _panel.Visible = false;
    }

    public override void _Process(double delta)
    {
        // The remembered cell is destroyed whenever a new map is generated, so it
        // must be revalidated before being touched again.
        if (_hovered != null && !GodotObject.IsInstanceValid(_hovered))
        {
            _hovered = null;
        }

        HexCell cell = GetCellUnderCursor();
        if (cell != _hovered)
        {
            _hovered = cell;
            if (cell != null)
            {
                _outline.ShowFor(cell);
            }
            else
            {
                _outline.Hide();
            }
        }

        if (cell == null)
        {
            _panel.Visible = false;
            return;
        }

        _title.Text = Headline(cell);
        _coords.Text = Coordinates(cell);
        _body.Text = Details(cell);
        _body.Visible = _body.Text.Length > 0;
        _accent.Color = Swatch(cell);

        // The panel keeps last frame's size until the container re-fits, which
        // would place it one frame stale and make it jitter as the text changes
        // length. Ask for the new size before positioning against it.
        _panel.Size = Vector2.Zero;
        _panel.Visible = true;
        PlacePanel();
    }

    /// <summary>Keep the tooltip beside the cursor but always fully on screen.</summary>
    private void PlacePanel()
    {
        Viewport viewport = GetViewport();
        if (viewport == null)
        {
            return;
        }

        Vector2 mouse = viewport.GetMousePosition();
        Vector2 screen = viewport.GetVisibleRect().Size;
        Vector2 size = _panel.Size;

        float x = mouse.X + CursorOffset.X;
        float y = mouse.Y + CursorOffset.Y;
        if (x + size.X > screen.X)
        {
            x = mouse.X - CursorOffset.X - size.X; // flip to the cursor's left
        }
        if (y + size.Y > screen.Y)
        {
            y = mouse.Y - CursorOffset.Y - size.Y;
        }
        _panel.Position = new Vector2(Mathf.Max(0f, x), Mathf.Max(0f, y));
    }

    /// <summary>What the cell is, in one line: the panel's headline.</summary>
    private static string Headline(HexCell cell)
    {
        if (cell.IsUnderwater)
        {
            int depth = cell.WaterLevel - cell.Elevation;
            return depth > 1 ? "Deep water" : "Shallow water";
        }

        string name = BiomeName(cell.TerrainTypeIndex);
        // The same single-step rise, but in sand it reads as a dune.
        string relief = cell.IsHill
            ? (cell.TerrainTypeIndex == 0 ? "dune" : "hill")
            : "flat";
        return $"{name} · {relief}";
    }

    /// <summary>
    /// The reference line: what to quote when reporting this cell.
    ///
    /// Offset column/row rather than the axial pair the cell stores. Offset is
    /// what the generator's own loops walk, what every diagnostic query indexes
    /// by (index = row * CellCountX + col), and what the map's edge rules are
    /// written in. The raw index comes along so a single token identifies a cell
    /// exactly.
    /// </summary>
    private static string Coordinates(HexCell cell)
    {
        int column = cell.Coordinates.X + cell.Coordinates.Z / 2;
        int row = cell.Coordinates.Z;
        return $"col {column}   row {row}   #{cell.Index}   ·   elevation {cell.Elevation}";
    }

    /// <summary>
    /// Which part of a river's course this cell is. A cell with only an outgoing
    /// river is where the water starts, only incoming is where it ends, and both
    /// is the ordinary case of it passing through.
    /// </summary>
    private static string DescribeRiver(HexCell cell)
    {
        if (cell.HasIncomingRiver && cell.HasOutgoingRiver)
        {
            return "flows through";
        }
        return cell.HasOutgoingRiver ? "source" : "mouth";
    }

    /// <summary>Everything the cell carries, one item per line, or nothing.</summary>
    private static string Details(HexCell cell)
    {
        var lines = new System.Collections.Generic.List<string>();

        // River gets a line of its own and is stated either way, rather than
        // being one word among road/wall/landmark. Absence is information here:
        // the channel reshapes the ground it crosses and clears its own trees,
        // so "no river" is the answer to a question actually being asked when
        // someone points at a valley floor.
        lines.Add(cell.HasRiver ? "river: " + DescribeRiver(cell) : "river: none");

        var terrain = new System.Collections.Generic.List<string>();
        if (cell.HasRoads)
        {
            terrain.Add("road");
        }
        if (cell.Walled)
        {
            terrain.Add("wall");
        }
        if (cell.IsSpecial)
        {
            terrain.Add("landmark");
        }
        if (terrain.Count > 0)
        {
            lines.Add(string.Join(", ", terrain));
        }

        // No resource system yet, so report the terrain features that stand in
        // for one: settlements, farmland and vegetation density.
        string features = DescribeFeatures(cell);
        if (features.Length > 0)
        {
            lines.Add(features);
        }

        if (cell.Unit != null)
        {
            lines.Add("unit present");
        }

        return string.Join("\n", lines);
    }

    /// <summary>Colour of the accent bar: the cell's own terrain, at a glance.</summary>
    private static Color Swatch(HexCell cell)
    {
        if (cell.IsUnderwater)
        {
            return WaterSwatch;
        }
        int t = cell.TerrainTypeIndex;
        return t >= 0 && t < BiomeSwatches.Length ? BiomeSwatches[t] : new Color(0.6f, 0.6f, 0.6f);
    }

    private static string DescribeFeatures(HexCell cell)
    {
        var parts = new System.Collections.Generic.List<string>();
        if (cell.UrbanLevel > 0)
        {
            parts.Add($"buildings {cell.UrbanLevel}");
        }
        if (cell.FarmLevel > 0)
        {
            parts.Add($"farms {cell.FarmLevel}");
        }
        if (cell.PlantLevel > 0)
        {
            parts.Add($"plants {cell.PlantLevel}");
        }
        return parts.Count > 0 ? string.Join(", ", parts) : string.Empty;
    }

    private static string BiomeName(int terrainType)
    {
        return terrainType >= 0 && terrainType < BiomeNames.Length
            ? BiomeNames[terrainType]
            : $"Terrain {terrainType}";
    }

    private HexCell GetCellUnderCursor()
    {
        if (Grid == null)
        {
            return null;
        }
        Viewport viewport = GetViewport();
        Camera3D camera = viewport?.GetCamera3D();
        if (camera == null)
        {
            return null;
        }

        Vector2 screenPosition = viewport.GetMousePosition();
        Vector3 from = camera.ProjectRayOrigin(screenPosition);
        Vector3 to = from + camera.ProjectRayNormal(screenPosition) * 2000f;

        World3D world = viewport.World3D;
        if (world == null)
        {
            return null;
        }
        var query = PhysicsRayQueryParameters3D.Create(from, to);
        Godot.Collections.Dictionary hit = world.DirectSpaceState.IntersectRay(query);
        return hit.Count > 0 ? Grid.GetCell((Vector3)hit["position"]) : null;
    }
}
