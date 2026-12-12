
using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Highlights the cell under the cursor and describes it in a tooltip that
/// follows the pointer. Builds its own canvas layer, so it works independently
/// of the editor panel (which may be hidden).
/// </summary>
public sealed class HexCellTooltip
{
    public ColorF HighlightColor = new(1f, 0.95f, 0.6f, 0.85f);

    public Vector2 CursorOffset = new(18f, 14f);

    private readonly HexCellOutline _outline;

    public HexCellTooltip()
    {
        _outline = new HexCellOutline { LineColor = HighlightColor };
    }

    private static readonly ColorF[] BiomeSwatches =
    {
        new(0.85f, 0.74f, 0.45f),   // desert
        new(0.42f, 0.68f, 0.35f),   // grassland
        new(0.35f, 0.55f, 0.45f),   // wetland
        new(0.58f, 0.58f, 0.62f),   // rock
        new(0.92f, 0.94f, 0.98f),   // snow
    };

    private static readonly ColorF WaterSwatch = new(0.25f, 0.60f, 0.72f);

    private static readonly string[] BiomeNames =
    {
        "Desert", "Grassland", "Wetland", "Rock", "Snow",
    };

    /// <summary>Add the hover mark for <paramref name="cell"/> (if any) to this frame's overlay.</summary>
    public void BuildOutline(HexCell cell, OverlayBatch overlay)
    {
        if (cell != null)
        {
            _outline.Build(cell, overlay);
        }
    }

    /// <summary>Draw the tooltip panel next to the cursor.</summary>
    public void Draw(HexCell cell)
    {
        if (cell == null)
        {
            return;
        }

        string title = Headline(cell);
        string coords = Coordinates(cell);
        string body = Details(cell);
        string[] lines = body.Length > 0 ? body.Split('\n') : Array.Empty<string>();

        // Measure, then lay out: accent bar, then a padded text column.
        float width = MathF.Max(Ui.Measure(title, 14).X, Ui.Measure(coords, 10).X);
        foreach (string line in lines)
        {
            width = MathF.Max(width, Ui.Measure(line, 12).X);
        }
        float height = 7f + 19f + 14f + lines.Length * 16f + 7f;
        var size = new Vector2(3f + 10f + width + 12f, height);

        Vector2 mouse = Ui.Mouse;
        var screen = new Vector2(Ui.Width, Ui.Height);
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
        var r = new Rectangle(MathF.Max(0f, x), MathF.Max(0f, y), size.X, size.Y);

        Raylib.DrawRectangleRounded(new Rectangle(r.X, r.Y + 2, r.Width, r.Height), 0.12f, 6, new Color(0, 0, 0, 115));
        Raylib.DrawRectangleRounded(r, 0.12f, 6, new ColorF(0.055f, 0.06f, 0.075f, 0.94f).ToRaylib());
        Raylib.DrawRectangleRoundedLinesEx(r, 0.12f, 6, 1f, new Color(255, 255, 255, 26));
        Raylib.DrawRectangle((int)r.X + 1, (int)r.Y + 4, 3, (int)r.Height - 8, Swatch(cell).ToRaylib());

        float tx = r.X + 13f, ty = r.Y + 7f;
        Ui.Text(title, new Vector2(tx, ty), 14, new ColorF(0.97f, 0.96f, 0.92f).ToRaylib());
        ty += 19f;
        Ui.Text(coords, new Vector2(tx, ty), 10, new ColorF(0.62f, 0.66f, 0.74f).ToRaylib());
        ty += 14f;
        foreach (string line in lines)
        {
            Ui.Text(line, new Vector2(tx, ty), 12, new ColorF(0.80f, 0.83f, 0.87f).ToRaylib());
            ty += 16f;
        }
    }

    private static string Headline(HexCell cell)
    {
        if (cell.IsSwamp)
        {
            return "Swamp";
        }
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
        var lines = new List<string>();

        // River gets a line of its own and is stated either way, rather than
        // being one word among road/wall/landmark. Absence is information here:
        // the channel reshapes the ground it crosses and clears its own trees,
        // so "no river" is the answer to a question actually being asked when
        // someone points at a valley floor.
        lines.Add(cell.HasRiver ? "river: " + DescribeRiver(cell) : "river: none");

        var terrain = new List<string>();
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
            terrain.Add(cell.SpecialIndex == HexCell.CapitalSpecialIndex ? $"capital of faction {cell.Owner}" : "landmark");
        }
        if (terrain.Count > 0)
        {
            lines.Add(string.Join(", ", terrain));
        }

        var resources = new List<string>();
        for (int t = 0; t < HexResources.Types.Length; t++)
        {
            if (cell.GetResource(t) > 0)
            {
                resources.Add($"{HexResources.Types[t].Name} {cell.GetResource(t)}");
            }
        }
        if (resources.Count > 0)
        {
            lines.Add("resources: " + string.Join(", ", resources));
        }

        // Settlements, farmland and vegetation density.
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
    private static ColorF Swatch(HexCell cell)
    {
        if (cell.IsUnderwater && !cell.IsSwamp)
        {
            return WaterSwatch;
        }
        int t = cell.TerrainTypeIndex;
        return t >= 0 && t < BiomeSwatches.Length ? BiomeSwatches[t] : new ColorF(0.6f, 0.6f, 0.6f);
    }

    private static string DescribeFeatures(HexCell cell)
    {
        var parts = new List<string>();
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
}
