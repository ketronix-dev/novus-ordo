using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Top-centre switch between the normal map view and the resource view. In
/// the resource view a panel below lists all resources by category with a
/// checkbox each, plus one per category and one for all; the zones of every
/// checked one are tinted over a muted map
/// (<see cref="HexCellShaderData.SetResourceShown"/>).
/// </summary>
public sealed class ViewModeBar
{
    private const float ButtonWidth = 96, Height = 26, Gap = 6, Pad = 6;
    private const float ColumnWidth = 118, HeaderHeight = 20, RowHeight = 20, Swatch = 10;

    private readonly HexCellShaderData _data;

    public ViewModeBar(HexCellShaderData data) => _data = data;

    public void Draw()
    {
        bool resources = _data.ResourceView;
        float width = Pad * 2 + ButtonWidth * 2 + Gap;
        float x = (Ui.Width - width) * 0.5f, y = 8;
        Ui.Panel(new Rectangle(x, y, width, Height + Pad * 2));
        if (Ui.Button(new Rectangle(x + Pad, y + Pad, ButtonWidth, Height), "Normal", !resources) && resources)
        {
            _data.SetResourceView(false);
        }
        if (Ui.Button(new Rectangle(x + Pad + ButtonWidth + Gap, y + Pad, ButtonWidth, Height), "Resources", resources) && !resources)
        {
            _data.SetResourceView(true);
        }
        if (resources)
        {
            DrawPicker(y + Height + Pad * 2 + Gap);
        }
    }

    private void DrawPicker(float top)
    {
        ResourceCategory[] categories = Enum.GetValues<ResourceCategory>();
        int rows = 0;
        foreach (ResourceCategory category in categories)
        {
            rows = Math.Max(rows, Array.FindAll(HexResources.Types, t => t.Category == category && !t.Produced).Length);
        }
        float width = Pad * 2 + ColumnWidth * categories.Length;
        float left = (Ui.Width - width) * 0.5f;
        Ui.Panel(new Rectangle(left, top, width, Pad * 2 + RowHeight + HeaderHeight + RowHeight * rows));

        bool all = true;
        for (int t = 0; t < HexResources.Types.Length; t++)
        {
            all &= !Listed(t) || _data.ShownResources[t];
        }
        if (Ui.Checkbox(new Rectangle(left + Pad, top + Pad, ColumnWidth * 2, RowHeight), "All resources", ref all))
        {
            _data.SetResourcesShown(Listed, all);
        }

        for (int c = 0; c < categories.Length; c++)
        {
            float x = left + Pad + c * ColumnWidth, y = top + Pad + RowHeight;
            ResourceCategory category = categories[c];
            bool whole = true;
            for (int t = 0; t < HexResources.Types.Length; t++)
            {
                whole &= HexResources.Types[t].Category != category || !Listed(t) || _data.ShownResources[t];
            }
            if (Ui.Checkbox(new Rectangle(x, y, ColumnWidth - 8, HeaderHeight), category.ToString(), ref whole))
            {
                _data.SetResourcesShown(t => HexResources.Types[t].Category == category && Listed(t), whole);
            }
            y += HeaderHeight;
            for (int t = 0; t < HexResources.Types.Length; t++)
            {
                ResourceType type = HexResources.Types[t];
                if (type.Category != categories[c] || !Listed(t))
                {
                    continue;
                }
                Raylib.DrawRectangleRounded(new Rectangle(x, y + (RowHeight - Swatch) * 0.5f, Swatch, Swatch), 0.3f, 4, SwatchColor(type.Color));
                bool shown = _data.ShownResources[t];
                if (Ui.Checkbox(new Rectangle(x + Swatch + 4, y, ColumnWidth - Swatch - 8, RowHeight), type.Name, ref shown))
                {
                    _data.SetResourceShown(t, shown);
                }
                y += RowHeight;
            }
        }
    }

    // Produced kinds (grain, cattle, wine...) never lie on the map, so there is nothing to show.
    private static bool Listed(int type) => !HexResources.Types[type].Produced;

    // Resource colours are linear; the 2D UI draws sRGB (gamma 2.2 is close enough for a swatch).
    private static Color SwatchColor(ColorF c) =>
        new ColorF(MathF.Pow(c.R, 1 / 2.2f), MathF.Pow(c.G, 1 / 2.2f), MathF.Pow(c.B, 1 / 2.2f)).ToRaylib();
}
