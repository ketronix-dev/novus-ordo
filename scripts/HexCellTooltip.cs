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
    private Label _label;
    private HexCell _hovered;
    private HexCellOutline _outline;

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

    private void BuildUi()
    {
        var layer = new CanvasLayer { Layer = 3 };
        AddChild(layer);

        _panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.07f, 0.07f, 0.09f, 0.88f),
            BorderColor = new Color(0.46f, 0.35f, 0.22f),
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 5,
            ContentMarginBottom = 5,
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(3);
        _panel.AddThemeStyleboxOverride("panel", style);
        layer.AddChild(_panel);

        _label = new Label { MouseFilter = Control.MouseFilterEnum.Ignore };
        _label.AddThemeFontSizeOverride("font_size", 12);
        _panel.AddChild(_label);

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

        _label.Text = Describe(cell);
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

    private static string Describe(HexCell cell)
    {
        var text = new System.Text.StringBuilder();

        if (cell.IsUnderwater)
        {
            int depth = cell.WaterLevel - cell.Elevation;
            text.Append(depth > 1 ? "Deep water" : "Shallow water");
        }
        else
        {
            text.Append(BiomeName(cell.TerrainTypeIndex));
            if (cell.IsHill)
            {
                // The same single-step rise, but in sand it reads as a dune.
                text.Append(cell.TerrainTypeIndex == 0 ? " · dune" : " · hill");
            }
            else
            {
                text.Append(" · flat");
            }
        }
        text.Append($"\nElevation {cell.Elevation}");

        if (cell.HasRiver)
        {
            text.Append("\nRiver");
        }
        if (cell.HasRoads)
        {
            text.Append("\nRoad");
        }
        if (cell.Walled)
        {
            text.Append("\nWalled");
        }
        if (cell.IsSpecial)
        {
            text.Append("\nLandmark");
        }

        // No resource system yet, so report the terrain features that stand in
        // for one: settlements, farmland and vegetation density.
        string features = DescribeFeatures(cell);
        if (features.Length > 0)
        {
            text.Append('\n').Append(features);
        }

        text.Append(cell.Unit != null ? "\nUnit: present" : "\nNo unit");
        return text.ToString();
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
