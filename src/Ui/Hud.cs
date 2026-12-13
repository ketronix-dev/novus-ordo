using System.Runtime.InteropServices;
using System.Linq;
using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// The game HUD in fly mode, a 1:1 port of the UI mockup (claude.ai artifact
/// "Novus Ordo — ігровий екран"). Every number here is the mockup's CSS pixel
/// value: with <see cref="Ui.DesignScale"/> one UI unit is one mockup CSS pixel,
/// one screen pixel at 100% DPI, as in a browser.
/// - Header: flag, stock chips with daily rates, treasury, clock (day/night
///   dial that pauses, date, five speed gems).
/// - Bubbles on the right (Construction, Diplomacy, Research) with their
///   window; a card click builds on the selected hex, hovering shows details.
/// - Construction queue and fading notices top left; hex card, resource
///   filter and the minimap with its three map modes bottom left.
/// - Building badges and construction sites over the map.
/// Owns hex selection: a left click that did not drag selects.
/// </summary>
public sealed class Hud
{
    private const string Regular = "NotoSans-Regular.ttf", Bold = "NotoSans-Bold.ttf", Serif = "CormorantSC-Bold.ttf";
    private const float HeaderHeight = 60; // 6 + 46 + 6 padding, 2 border

    private static Color C(string hex, float alpha = 1f) => new(
        Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16), (int)(alpha * 255));

    private static Color Rgba(int r, int g, int b, float a) => new(r, g, b, (int)(a * 255));

    private static readonly Color Gold = C("#f0cf7a"), GoldLight = C("#f6e2a8"), Body = C("#eadfc6"), Dim = C("#b6a88a");
    private static readonly Color Green = C("#9fd28e"), Warn = C("#f2a48d"), Bronze = C("#8a6a3a"), BronzeEdge = C("#7a5f36");
    private static readonly Color Ink = C("#0b0907"), Dark = C("#1b1712"), Rule = Rgba(201, 164, 92, 0.3f);

    /// <summary>game-icons.net icon (assets/icons) per resource name.</summary>
    private static readonly Dictionary<string, string> ResourceIcons = new()
    {
        ["Зерно"] = "wheat", ["Риба"] = "double-fish", ["Худоба"] = "cow", ["Дичина"] = "deer", ["Сіль"] = "salt-shaker",
        ["Деревина"] = "wood-pile", ["Камінь"] = "stone-pile", ["Глина"] = "brick-pile", ["Мармур"] = "ionic-column",
        ["Вугілля"] = "coal-pile", ["Торф"] = "swamp", ["Нафта"] = "oil-drum", ["Газ"] = "flame", ["Уран"] = "radioactive",
        ["Залізо"] = "metal-bar", ["Мідь"] = "ore", ["Олово"] = "melting-metal", ["Боксити"] = "rock",
        ["Сірка"] = "crystal-growth", ["Селітра"] = "powder-bag", ["Золото"] = "gold-nuggets", ["Срібло"] = "gold-bar",
        ["Самоцвіти"] = "gems", ["Перли"] = "oyster-pearl", ["Коні"] = "horse-head", ["Бавовна"] = "cotton-flower",
        ["Вино"] = "wine-bottle", ["Хутро"] = "animal-hide", ["Спеції"] = "hot-spices", ["Каучук"] = "drop",
    };

    /// <summary>The mockup's resource colours; kinds it did not have use the game's colour, lifted.</summary>
    private static readonly Dictionary<string, string> MockupColors = new()
    {
        ["Деревина"] = "#c08a4e", ["Камінь"] = "#c3c6cc", ["Глина"] = "#e08a58", ["Риба"] = "#74cdf3", ["Дичина"] = "#d6a466",
        ["Торф"] = "#a8865c", ["Залізо"] = "#e07a6a", ["Вугілля"] = "#9aa0ab", ["Золото"] = "#f2c230", ["Мармур"] = "#f4f4f4",
        ["Нафта"] = "#b884d6", ["Коні"] = "#d9a066", ["Бавовна"] = "#f5f1e6", ["Зерно"] = "#ecd060", ["Худоба"] = "#ece6d6",
    };

    private static readonly (string Name, string Icon)[] Bubbles =
        { ("Будівництво", "hammer-nails"), ("Дипломатія", "shaking-hands"), ("Дослідження", "fizzing-flask") };

    // Map mode icons: stroked polylines in a 16 x 16 box, as in the mockup.
    private static readonly (string Name, Vector2[][] Paths)[] Modes =
    {
        ("Рельєф", new[] { P(1, 13, 6, 5, 9, 9, 11, 6, 15, 13, 1, 13) }),
        ("Ресурси", new[] { P(8, 2, 13, 7, 8, 14, 3, 7, 8, 2), P(3, 7, 13, 7) }),
        ("Політична", new[] { P(3, 15, 3, 2), P(3, 3, 12, 3, 10, 6, 12, 9, 3, 9) }),
    };

    private static Vector2[] P(params float[] xy) => Enumerable.Range(0, xy.Length / 2).Select(i => new Vector2(xy[2 * i], xy[2 * i + 1])).ToArray();

    private static readonly System.Globalization.NumberFormatInfo Thousands = new() { NumberGroupSeparator = " " }; // raylib draws no-break space with no width

    public HexCell Selected;

    private readonly HexGrid _grid;
    private readonly Economy _economy;
    private readonly Dictionary<string, Texture2D> _icons = new();
    private int _window; // open bubble window, -1 none
    private int _category;
    private int _tip; // building the details block describes (last hovered card)
    private Vector2 _pressAt;
    private bool _pressOverUi;
    private string _hint;
    private Vector2 _hintAt;

    private RenderTexture2D _minimap;
    private (int mode, int version) _minimapKey = (-1, -1);
    private const int MinimapTextureWidth = 720;

    public Hud(HexGrid grid, Economy economy)
    {
        _grid = grid;
        _economy = economy;
        grid.CellShaderData.SetResourcesShown(t => !HexResources.Types[t].Produced, true);
    }

    private int Mode => _grid.CellShaderData.ResourceView ? 1 : _grid.CellShaderData.PoliticalView ? 2 : 0;

    public void Update(float dt, HexCell hovered, bool overUi)
    {
        _economy.Update(dt);
        Vector2 mouse = Raylib.GetMousePosition();
        if (Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            _pressAt = mouse;
            _pressOverUi = overUi;
        }
        // The press must have started on the map too: a button that closes a panel takes it away before release.
        if (Raylib.IsMouseButtonReleased(MouseButton.Left) && !overUi && !_pressOverUi && hovered != null && Vector2.Distance(_pressAt, mouse) < 5f)
        {
            Selected = hovered;
        }
        UpdateMinimap(); // render-texture work, so outside BeginDrawing's 2D mode
    }

    public unsafe void Unload()
    {
        foreach (Texture2D t in _icons.Values)
        {
            Raylib.UnloadTexture(t);
        }
        _icons.Clear();
        if (_minimap.Id != 0)
        {
            Raylib.UnloadRenderTexture(_minimap);
        }
        if (_boxShader.Id != 0)
        {
            Rlgl.DrawRenderBatchActive();
            Rlgl.SetRenderBatchActive(null); // back to raylib's default batch
            Rlgl.UnloadRenderBatch(*_batch);
            NativeMemory.Free(_batch);
            Raylib.UnloadShader(_boxShader);
            Rlgl.UnloadVertexArray(_quadVao);
            Rlgl.UnloadVertexBuffer(_quadVbo);
            _boxShader = default;
        }
    }

    // ================================================================ drawing kit

    private Texture2D Tex(string icon)
    {
        if (!_icons.TryGetValue(icon, out Texture2D t))
        {
            t = Raylib.LoadTexture(Assets.Path("icons/" + icon + ".png"));
            Raylib.GenTextureMipmaps(ref t);
            Raylib.SetTextureFilter(t, TextureFilter.Trilinear);
            _icons[icon] = t;
        }
        return t;
    }

    private void Icon(string icon, Vector2 center, float size, Color tint)
    {
        Texture2D t = Tex(icon);
        Raylib.DrawTexturePro(t, new Rectangle(0, 0, t.Width, t.Height),
            new Rectangle(center.X - size * 0.5f, center.Y - size * 0.5f, size, size), Vector2.Zero, 0f, tint);
    }

    private static Color Mix(Color a, Color b, float t) => new(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t), (int)(a.A + (b.A - a.A) * t));

    /// <summary>CSS radial-gradient(circle at fx% fy%, inner, outer) on a disc.</summary>
    private static void Radial(Vector2 c, float r, Color inner, Color outer, float fx = 0.35f, float fy = 0.3f)
    {
        const int steps = 14;
        var focus = new Vector2((fx - 0.5f) * 2f * r, (fy - 0.5f) * 2f * r);
        for (int i = 0; i < steps; i++)
        {
            float t = i / (float)steps;
            Disc(c + focus * t, r * (1 - t), Mix(outer, inner, t));
        }
    }

    private static Rectangle Circle(Vector2 c, float r) => new(c.X - r, c.Y - r, 2 * r, 2 * r);

    private static void Disc(Vector2 c, float r, Color color) => Box(Circle(c, r), r, color);

    /// <summary>A ring of <paramref name="width"/> inside radius <paramref name="r"/>.</summary>
    private static void Ring(Vector2 c, float r, float width, Color color) => Border(Circle(c, r), r, color, width);

    // Boxes, borders and shadows go through one signed-distance shader (assets/shaders/ui_box.fs),
    // so their edges are anti-aliased and shadows are smooth Gaussians, as the browser draws them.
    private static Shader _boxShader;
    private static uint _quadVao, _quadVbo; // a static unit quad: boxes never upload vertices
    private static int _locMvp, _locParams;
    // A render batch of our own in place of raylib's default, so we can see whether it holds
    // anything: most boxes follow other boxes, and flushing an empty batch still cost ~1 us each.
    private static unsafe RenderBatch* _batch;

    private static unsafe void DrawBox(Rectangle box, float radius, Color top, Color bottom, float border, Color borderColor,
        float blur = 0f, float shadowY = 0f)
    {
        if (_boxShader.Id == 0)
        {
            _boxShader = Raylib.LoadShader(Assets.Path("shaders/ui_box.vs"), Assets.Path("shaders/ui_box.fs"));
            if (_boxShader.Id == Rlgl.GetShaderIdDefault())
            {
                // raylib hands back its default shader when ours fails: keeping it would retry
                // this setup, a new vertex array and batch each, for every box.
                throw new InvalidOperationException("ui_box shader failed to compile; see raylib's log above");
            }
            _locMvp = Raylib.GetShaderLocation(_boxShader, "mvp");
            _locParams = Raylib.GetShaderLocation(_boxShader, "u_p");
            float* corners = stackalloc float[] { 0, 0, 0, 1, 1, 0, 1, 0, 0, 1, 1, 1 }; // counter-clockwise on screen: raylib culls the other way
            _quadVao = Rlgl.LoadVertexArray();
            Rlgl.EnableVertexArray(_quadVao);
            _quadVbo = Rlgl.LoadVertexBuffer(corners, 12 * sizeof(float), false);
            Rlgl.SetVertexAttribute(0, 2, 0x1406 /* GL_FLOAT */, false, 2 * sizeof(float), 0);
            Rlgl.EnableVertexAttribute(0);
            Rlgl.DisableVertexArray();
            Rlgl.DrawRenderBatchActive();
            _batch = (RenderBatch*)NativeMemory.Alloc((nuint)sizeof(RenderBatch));
            *_batch = Rlgl.LoadRenderBatch(1, 8192); // raylib's default size
            Rlgl.SetRenderBatchActive(_batch);
        }
        // The quad: the box plus a pixel for anti-aliasing, or the shadow's reach (3 sigma).
        float pad = 1f + 1.5f * blur;
        var quad = new Rectangle(box.X - pad, box.Y - pad + MathF.Min(shadowY, 0), box.Width + 2 * pad, box.Height + 2 * pad + MathF.Abs(shadowY));
        static Vector4 V(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);

        // Whatever raylib has batched so far lies under this box: draw it first. Then the box
        // is one draw of the static quad; raylib binds its own shader again at its next flush.
        // (Drawing boxes through raylib's batch flushed and re-uploaded it per box: 1.6 ms of
        // GPU per frame on an integrated Radeon.)
        if (_batch->DrawCounter > 1 || _batch->Draws[0].VertexCount > 0)
        {
            Rlgl.DrawRenderBatchActive();
        }
        Rlgl.EnableShader(_boxShader.Id);
        Rlgl.SetUniformMatrix(_locMvp, Raymath.MatrixMultiply(Rlgl.GetMatrixModelview(), Rlgl.GetMatrixProjection()));
        Vector4* p = stackalloc Vector4[7];
        p[0] = new Vector4(quad.X, quad.Y, quad.Width, quad.Height);
        p[1] = new Vector4(quad.Width, quad.Height, radius, border);
        p[2] = new Vector4(box.X - quad.X + box.Width / 2, box.Y - quad.Y + box.Height / 2, box.Width / 2, box.Height / 2);
        p[3] = V(top);
        p[4] = V(bottom);
        p[5] = V(borderColor);
        p[6] = new Vector4(blur, shadowY, 1f / Ui.Scale, 0f);
        Rlgl.SetUniform(_locParams, p, (int)ShaderUniformDataType.Vec4, 7);
        Rlgl.EnableVertexArray(_quadVao);
        Rlgl.DrawVertexArray(0, 6);
        Rlgl.DisableVertexArray();
        Rlgl.DisableShader();
    }

    /// <summary>Rounded box filled with a vertical gradient.</summary>
    private static void Box(Rectangle r, float radius, Color top, Color bottom) => DrawBox(r, radius, top, bottom, 0f, Color.Blank);

    private static void Box(Rectangle r, float radius, Color fill) => Box(r, radius, fill, fill);

    /// <summary>A border drawn inside the box edge, like CSS border-box.</summary>
    private static void Border(Rectangle r, float radius, Color color, float width = 1f) =>
        DrawBox(r, radius, Color.Blank, Color.Blank, width, color);

    /// <summary>CSS box-shadow: offset, blur, black at <paramref name="alpha"/>; painted only outside the box.</summary>
    private static void Shadow(Rectangle r, float radius, float dy, float blur, float alpha) =>
        DrawBox(r, radius, Rgba(0, 0, 0, alpha), Color.Blank, 0f, Color.Blank, MathF.Max(blur, 0.01f), dy);

    // raylib sizes a font by its line height (hhea ascent - descent); CSS sizes it by the em.
    private static float Em(string font) => font == Serif ? 1.211f : 1.362f;

    // raylib truncates each glyph's advance to whole atlas pixels, losing half a pixel per letter
    // on average (text came out ~6% narrower than the browser's); give it back as tracking.
    private static float Tracking(float spacing) => spacing + 0.5f / Ui.Scale;

    /// <summary>
    /// Text at a CSS font size, in a CSS line box of <paramref name="lineHeight"/>
    /// starting at <paramref name="top"/>: the glyph box is centred in it, as browsers do.
    /// </summary>
    private static void Line(string text, float x, float top, float size, float lineHeight, Color color, string font = Regular, float spacing = 0f)
    {
        float s = size * Em(font);
        Ui.Text(text, new Vector2(x, top + (lineHeight - s) * 0.5f), s, color, font, Tracking(spacing));
    }

    private static float W(string text, float size, string font = Regular, float spacing = 0f) => Ui.Measure(text, size * Em(font), font, Tracking(spacing)).X;

    private static void Cross(Vector2 c, float half, float width, Color color)
    {
        Raylib.DrawLineEx(c + new Vector2(-half, -half), c + new Vector2(half, half), width, color);
        Raylib.DrawLineEx(c + new Vector2(half, -half), c + new Vector2(-half, half), width, color);
    }

    private static void Polyline(Vector2[] pts, Vector2 origin, float scale, float width, Color color)
    {
        for (int i = 0; i + 1 < pts.Length; i++)
        {
            Raylib.DrawLineEx(origin + pts[i] * scale, origin + pts[i + 1] * scale, width, color);
        }
        foreach (Vector2 p in pts)
        {
            Raylib.DrawCircleV(origin + p * scale, width * 0.5f, color); // round joins and caps
        }
    }

    private static string Num(double v) => ((long)Math.Floor(v)).ToString("#,0", Thousands);

    private static Color ResourceColor(int type)
    {
        ResourceType t = HexResources.Types[type];
        if (MockupColors.TryGetValue(t.Name, out string hex))
        {
            return C(hex);
        }
        ColorF c = t.Color;
        Color s = c.ToSrgb().ToRaylib();
        return Mix(s, Color.White, 0.3f);
    }

    private static Color FactionColor(int owner)
    {
        if (owner == Economy.Player)
        {
            return C("#4f8ef7");
        }
        if (owner <= 0)
        {
            return C("#6b6458");
        }
        ColorF c = HexTerritory.Colors[owner - 1];
        return c.ToSrgb().ToRaylib();
    }

    /// <summary>The mockup's terrain name and colour for a cell.</summary>
    private static (string Name, Color Color) Terrain(HexCell cell)
    {
        if (cell.IsSwamp)
        {
            return ("Болото", C("#556c42"));
        }
        if (cell.IsUnderwater)
        {
            return cell.WaterLevel - cell.Elevation > 1 ? ("Глибоке море", C("#1d5672")) : ("Мілководдя", C("#2b7a92"));
        }
        return cell.TerrainTypeIndex switch
        {
            0 => ("Пустеля", C("#cfb877")),
            1 => cell.PlantLevel >= 2 ? ("Ліс", C("#4a8a3e")) : ("Луки", C("#64a04a")),
            2 => ("Заболочена земля", C("#6e6d3d")),
            3 => ("Гори", C("#8d8f94")),
            _ => ("Сніжні вершини", C("#e3e5e9")),
        };
    }

    private static string Coord(HexCell cell) => $"{cell.Coordinates.X + cell.Coordinates.Z / 2}, {cell.Coordinates.Z}";

    // ================================================================ map markers

    /// <summary>Building badges and construction sites, in window pixels (call outside Ui.Begin).</summary>
    public void DrawWorld(HexMapCamera camera)
    {
        foreach ((int cell, int b) in _economy.Built)
        {
            if (b != Economy.Farm) Marker(camera, cell, b, 1f);
        }
        foreach (Construction c in _economy.Queue)
        {
            Marker(camera, c.Cell, c.Building, c.DaysDone / Economy.Buildings[c.Building].Days);
        }
    }

    private void Marker(HexMapCamera camera, int cellIndex, int building, float progress)
    {
        HexCell cell = _grid.GetCellByIndex(cellIndex);
        Vector3 p = cell.Position + new Vector3(cell.Chunk?.OffsetX ?? 0f, building == Economy.Farm ? 8f : 3f, 0f);
        if (!camera.WorldToScreen(p, out Vector2 s, out float ppu))
        {
            return;
        }
        // The mockup's badge is r 14 on a hex of R 40.
        float r = MathF.Max(8f, 14f / 40f * HexMetrics.OuterRadius * ppu), k = r / 14f;
        Disc(s, r, Dark);
        if (progress >= 1f)
        {
            Ring(s, r + k, 2 * k, C("#c9a45c"));
            Icon(Economy.Buildings[building].Icon, s, 18 * k, Gold);
            return;
        }
        Ring(s, r + 1.5f * k, 3 * k, C("#4a4030"));
        Raylib.DrawRing(s, r - 1.5f * k, r + 1.5f * k, -90, -90 + 360 * progress, 48, Gold);
        string pct = (int)(progress * 100) + "%";
        // Every pixel size is its own font atlas: step it, or each zoom notch loads a new one.
        float size = Math.Clamp(MathF.Round(11 * k / 3) * 3, 9, 33);
        Line(pct, s.X - W(pct, size, Bold) * 0.5f, s.Y - size * 0.6f, size, size * 1.2f, Gold, Bold);
    }

    // ================================================================ HUD

    public void Draw(HexCell hovered, HexMapCamera camera)
    {
        DrawVignette();
        if (_economy.Paused)
        {
            const string text = "Пауза";
            float tw = W(text, 20, Serif, 4f);
            var r = new Rectangle(Ui.Width * 0.5f - tw * 0.5f - 25, HeaderHeight + 12, tw + 50, 24 + 10);
            Box(r, 0, Rgba(20, 16, 11, 0.92f));
            Border(r, 0, C("#9c3a26"));
            Line(text, r.X + 25, r.Y + 5, 20, 24, C("#f2b8a6"), Serif, 4f);
        }
        float leftBottom = DrawLeftColumn();
        DrawBottomLeft(hovered, camera, leftBottom);
        DrawBubbles();
        DrawHeader();

        const string credit = "Іконки: game-icons.net, CC BY 3.0";
        float cw = W(credit, 10);
        var cr = new Rectangle(Ui.Width - 10 - cw - 12, Ui.Height - 6 - 17, cw + 12, 17);
        Raylib.DrawRectangleRec(cr, Rgba(0, 0, 0, 0.5f));
        Line(credit, cr.X + 6, cr.Y + 2, 10, 13, C("#c9bc9f"));
        DrawHint();
    }

    /// <summary>The map's inset shadow (box-shadow: inset 0 0 180px rgba(0,0,0,0.7)).</summary>
    private static void DrawVignette()
    {
        float w = Ui.Width, h = Ui.Height, top = HeaderHeight, size = 180;
        Color edge = Rgba(0, 0, 0, 0.42f), clear = Rgba(0, 0, 0, 0);
        Raylib.DrawRectangleGradientEx(new Rectangle(0, top, size, h - top), edge, edge, clear, clear);
        Raylib.DrawRectangleGradientEx(new Rectangle(w - size, top, size, h - top), clear, clear, edge, edge);
        Raylib.DrawRectangleGradientEx(new Rectangle(0, top, w, size), edge, clear, clear, edge);
        Raylib.DrawRectangleGradientEx(new Rectangle(0, h - size, w, size), clear, edge, edge, clear);
    }

    // ---------------------------------------------------------------- header

    private void DrawHeader()
    {
        float w = Ui.Width;
        Economy e = _economy;
        // box-shadow: 0 3px 12px rgba(0,0,0,0.6)
        Shadow(new Rectangle(-20, 0, w + 40, HeaderHeight), 0, 3, 12, 0.6f); // wider than the window: no fade at its sides
        Box(new Rectangle(0, 0, w, HeaderHeight - 2), 0, C("#2c251b"), C("#16130e"));
        Raylib.DrawRectangleRec(new Rectangle(0, HeaderHeight - 2, w, 2), BronzeEdge);
        Ui.Block(new Rectangle(0, 0, w, HeaderHeight));

        DrawFlag(new Vector2(14, 0));

        float clockLeft = DrawClock();

        // Treasury, right against the clock (the stock list grows to fill the gap).
        (float[] perDay, float income) = e.Rates();
        string money = Num(e.Money), sub = (income >= 0 ? "+" : "") + Num(income) + " / день";
        float textW = MathF.Max(W(money, 17, Bold), W(sub, 10));
        float mx = clockLeft - 18 - (6 + 24 + 8 + textW + 6);
        var coin = new Vector2(mx + 6 + 12, 29);
        Disc(coin, 10.75f, C("#7a5a18"));
        Disc(coin, 9.25f, C("#d9a93c"));
        Ring(coin, 6.25f, 1.5f, C("#7a5a18"));
        float column = 17 * 1.05f + 10 * 1.05f;
        Line(money, mx + 38, 29 - column * 0.5f, 17, 17 * 1.05f, Gold, Bold);
        Line(sub, mx + 38, 29 - column * 0.5f + 17 * 1.05f, 10, 10 * 1.05f, Green);
        if (Ui.IsHovered(new Rectangle(mx, 6, textW + 44, 46)))
        {
            HoverHint("Казна", new Vector2(mx, 52));
        }

        // Stock chips.
        float x = 14 + 68 + 8 + 18;
        foreach (int t in Economy.Shown)
        {
            ResourceType type = HexResources.Types[t];
            string value = Num(e.Stock[t]);
            string rate = perDay[t] > 0 ? $"+{perDay[t]:0}/д" : "—";
            float tw = MathF.Max(W(value, 14, Bold), W(rate, 10));
            float cw = 1 + 2 + 26 + 6 + tw + 9 + 1;
            if (x + cw > mx - 18)
            {
                break; // the mockup wraps to a second row; a game bar drops the rest instead
            }
            var chip = new Rectangle(x, 13, cw, 32);
            Box(chip, 16, Rgba(0, 0, 0, 0.28f));
            Border(chip, 16, Rgba(201, 164, 92, 0.2f));
            var c = new Vector2(x + 3 + 13, 29);
            Radial(c, 13, C("#3a2f22"), C("#100c08"));
            Ring(c, 13, 1, Bronze);
            Icon(ResourceIcons[type.Name], c, 18, ResourceColor(t));
            float col = 14 * 1.05f + 10 * 1.05f;
            Line(value, x + 35, 29 - col * 0.5f, 14, 14 * 1.05f, Body, Bold);
            Line(rate, x + 35, 29 - col * 0.5f + 14 * 1.05f, 10, 10 * 1.05f, perDay[t] > 0 ? Green : C("#8a7f6a"));
            if (Ui.IsHovered(chip))
            {
                HoverHint(type.Name + (perDay[t] > 0 ? $": +{perDay[t]:0} на день" : ""), new Vector2(chip.X, chip.Y + chip.Height + 6));
            }
            x += cw + 4;
        }
    }

    private static readonly Vector2[] ShieldPath = BuildShield();

    // M3 3 H31 V18 C31 28 24 33 17 36 C10 33 3 28 3 18 Z, in the flag's 34 x 38 box.
    private static Vector2[] BuildShield()
    {
        var pts = new List<Vector2> { new(3, 3), new(31, 3), new(31, 18) };
        static Vector2 Bez(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
        {
            float u = 1 - t;
            return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
        }
        for (int i = 1; i <= 12; i++)
        {
            pts.Add(Bez(new(31, 18), new(31, 28), new(24, 33), new(17, 36), i / 12f));
        }
        for (int i = 1; i < 12; i++)
        {
            pts.Add(Bez(new(17, 36), new(10, 33), new(3, 28), new(3, 18), i / 12f));
        }
        pts.Add(new(3, 18));
        return pts.ToArray();
    }

    /// <summary>The faction flag: a 68 x 76 shield hanging out of the header.</summary>
    private static void DrawFlag(Vector2 at)
    {
        const float k = 2f;
        Vector2 center = at + new Vector2(17, 19) * k;
        void Fill(Vector2 offset, float grow, Color color)
        {
            // Triangle fan, counter-clockwise on screen: walk the outline backwards.
            var fan = new Vector2[ShieldPath.Length + 2];
            fan[0] = center + offset;
            for (int i = 0; i <= ShieldPath.Length; i++)
            {
                Vector2 p = at + ShieldPath[(ShieldPath.Length - i) % ShieldPath.Length] * k;
                fan[i + 1] = center + offset + (p - center) * grow;
            }
            Raylib.DrawTriangleFan(fan, fan.Length, color);
        }
        // drop-shadow(0 4px 6px rgba(0,0,0,0.65))
        Fill(new Vector2(0, 4), 1.12f, Rgba(0, 0, 0, 0.15f));
        Fill(new Vector2(0, 4), 1.06f, Rgba(0, 0, 0, 0.25f));
        Fill(new Vector2(0, 4), 1.0f, Rgba(0, 0, 0, 0.3f));
        Fill(Vector2.Zero, 1f, C("#2c5aa8"));
        var outline = ShieldPath.Select(p => at + p * k).Append(at + ShieldPath[0] * k).ToArray();
        Polyline(outline, Vector2.Zero, 1f, 2 * k, C("#e0bd6a"));
        // The house: M10 14 L17 9 L24 14 V24 H10 Z
        Vector2[] house = { new(17, 17), new(17, 9), new(10, 14), new(10, 24), new(24, 24), new(24, 14), new(17, 9) };
        Raylib.DrawTriangleFan(house.Select(p => at + p * k).ToArray(), house.Length, C("#efe4c8"));
        Ui.Block(new Rectangle(at.X, at.Y, 68, 76));
    }

    /// <summary>The clock at the header's right end; returns its left edge.</summary>
    private float DrawClock()
    {
        Economy e = _economy;
        string date = e.DateText, hour = $"{e.Date.Hour:00}:00";
        float hourW = W(hour, 11, Regular, 0.88f);
        float textW = MathF.Max(150, MathF.Max(W(date, 20, Serif, 0.4f), hourW + 8 + 60));
        float textX = Ui.Width - 14 - textW;
        float left = textX - 12 - 58;

        // Dial: 58 px with a 3 px border, its top 9 px below the header's top.
        var c = new Vector2(left + 29, 9 + 29);
        var hit = new Rectangle(left, 9, 58, 58);
        Shadow(hit, 29, 4, 10, 0.7f); // box-shadow: 0 4px 10px rgba(0,0,0,0.7)
        Disc(c, 31, Ink);
        // conic-gradient(from 180deg, #0d1630 0 20%, #d4874a 25%, #6aa2d4 32% 68%, #d4874a 75%, #0d1630 80% 100%)
        (float At, Color Col)[] stops =
        {
            (0f, C("#0d1630")), (0.20f, C("#0d1630")), (0.25f, C("#d4874a")), (0.32f, C("#6aa2d4")),
            (0.68f, C("#6aa2d4")), (0.75f, C("#d4874a")), (0.80f, C("#0d1630")), (1f, C("#0d1630")),
        };
        const int sectors = 120;
        for (int i = 0; i < sectors; i++)
        {
            float f = (i + 0.5f) / sectors;
            int s = 0;
            while (s < stops.Length - 2 && f > stops[s + 1].At)
            {
                s++;
            }
            float span = stops[s + 1].At - stops[s].At;
            Color col = span <= 0 ? stops[s].Col : Mix(stops[s].Col, stops[s + 1].Col, (f - stops[s].At) / span);
            // 0 % is straight down, going clockwise; raylib angles start at +x, clockwise on screen.
            float a0 = 90 + i * 360f / sectors, a1 = 90 + (i + 1) * 360f / sectors + 0.6f;
            Raylib.DrawCircleSector(c, 26, a0, a1, 2, col);
        }
        // inset 0 0 8px rgba(0,0,0,0.6)
        Ring(c, 26, 4, Rgba(0, 0, 0, 0.25f));
        Ring(c, 26, 2, Rgba(0, 0, 0, 0.3f));
        Ring(c, 29, 3, e.Paused ? C("#d4614a") : Bronze);

        float hourAngle = Mathf.DegToRad((180 + e.Date.Hour * 15) % 360);
        bool day = e.Date.Hour >= 6 && e.Date.Hour < 18;
        Color hand = day ? C("#ffd76a") : C("#cfd8ff");
        Vector2 dot = c + new Vector2(MathF.Sin(hourAngle), -MathF.Cos(hourAngle)) * 19;
        Disc(dot, 8, Raylib.Fade(hand, 0.3f));
        Disc(dot, 5, hand);

        Radial(c, 13, C("#3a2f22"), C("#0d0a07"), 0.4f, 0.35f);
        Ring(c, 13, 1, Bronze);
        float k = 12 / 14f;
        Vector2 o = c - new Vector2(6, 6);
        if (e.Paused)
        {
            // M3 1 L12 7 L3 13 Z in a 14 box drawn at 12 px
            Raylib.DrawTriangle(o + new Vector2(3, 1) * k, o + new Vector2(3, 13) * k, o + new Vector2(12, 7) * k, Warn);
        }
        else
        {
            Raylib.DrawRectangleRec(new Rectangle(o.X + 2 * k, o.Y + 1 * k, 3.5f * k, 12 * k), Gold);
            Raylib.DrawRectangleRec(new Rectangle(o.X + 8.5f * k, o.Y + 1 * k, 3.5f * k, 12 * k), Gold);
        }
        Ui.Block(hit);
        if (Ui.Hit(hit, "clock-dial"))
        {
            e.Paused = !e.Paused;
        }
        if (Ui.IsHovered(hit))
        {
            HoverHint(e.Paused ? "Продовжити" : "Пауза", new Vector2(hit.X, hit.Y + hit.Height + 6));
        }

        // Date, then the hour and the speed gems, centred in a 150 px column.
        float top = (58 - (21 + 18)) * 0.5f;
        float dw = W(date, 20, Serif, 0.4f);
        Line(date, textX + (textW - dw) * 0.5f, top, 20, 21, e.Paused ? Warn : Gold, Serif, 0.4f);
        float rowW = hourW + 8 + 60, rx = textX + (textW - rowW) * 0.5f, ry = top + 21;
        Line(hour, rx, ry, 11, 18, Dim, Regular, 0.88f);
        for (int s = 1; s <= 5; s++)
        {
            var button = new Rectangle(rx + hourW + 8 + (s - 1) * 12, ry, 12, 18);
            var gc = new Vector2(button.X + 6, button.Y + 9);
            bool on = s <= e.Speed;
            if (on && !e.Paused)
            {
                // box-shadow: 0 0 6px rgba(240,200,110,0.8)
                for (int g = 3; g >= 1; g--)
                {
                    Raylib.DrawPoly(gc, 4, 6.4f + g * 1.4f, 0, Rgba(240, 200, 110, 0.13f));
                }
            }
            Raylib.DrawPoly(gc, 4, 6.4f, 0, on ? C("#6e4f1c") : C("#5a4528"));
            if (on && !e.Paused)
            {
                // linear-gradient(135deg, #fff1b8, #e0a83a) across the diamond
                Raylib.DrawPoly(gc, 4, 5f, 0, C("#e0a83a"));
                Raylib.DrawPoly(gc + new Vector2(-0.8f, -0.8f), 4, 3.2f, 0, Mix(C("#fff1b8"), C("#e0a83a"), 0.4f));
                Raylib.DrawPoly(gc + new Vector2(-1.5f, -1.5f), 4, 1.6f, 0, C("#fff1b8"));
            }
            else
            {
                Raylib.DrawPoly(gc, 4, 5f, 0, on ? C("#7a6644") : C("#231d15"));
            }
            if (Ui.Hit(button, "speed" + s))
            {
                e.Speed = s;
                e.Paused = false;
            }
            if (Ui.IsHovered(button))
            {
                HoverHint("Швидкість " + s, new Vector2(button.X, button.Y + button.Height + 6));
            }
        }
        return left;
    }

    // Browser title tooltips, drawn last.
    private void HoverHint(string text, Vector2 at)
    {
        _hint = text;
        _hintAt = at;
    }

    private void DrawHint()
    {
        if (_hint == null)
        {
            return;
        }
        float tw = W(_hint, 12);
        float x = Math.Clamp(_hintAt.X, 2, Ui.Width - tw - 14);
        float y = _hintAt.Y + 22 > Ui.Height ? _hintAt.Y - 50 : _hintAt.Y;
        var r = new Rectangle(x, y, tw + 12, 20);
        Box(r, 2, Rgba(20, 17, 12, 0.96f));
        Border(r, 2, Rule);
        Line(_hint, r.X + 6, r.Y + 2, 12, 16, Body);
        _hint = null;
    }

    // ---------------------------------------------------------------- left column

    /// <summary>Queue and notices; returns the column's bottom edge.</summary>
    private float DrawLeftColumn()
    {
        float x = 14, y = HeaderHeight + 30, w = 290;
        Economy e = _economy;
        if (e.Queue.Count > 0)
        {
            const float row = 28 + 4 + 6, head = 17 * 1.25f + 16;
            float h = 1 + head + 1 + 10 + e.Queue.Count * row + (e.Queue.Count - 1) * 8 + 10 + 1;
            var r = new Rectangle(x, y, w, h);
            Shadow(r, 3, 6, 18, 0.55f);
            Box(r, 3, C("#2a2319"), C("#18140f"));
            Border(r, 3, BronzeEdge);
            Border(new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), 2, Rgba(255, 230, 180, 0.06f));
            Ui.Block(r);
            Line("Будівництво", x + 13, y + 9, 17, 17 * 1.25f, Gold, Serif);
            Raylib.DrawRectangleRec(new Rectangle(x + 1, y + 1 + head, w - 2, 1), Rule);
            float ry = y + 1 + head + 1 + 10;
            for (int i = 0; i < e.Queue.Count; i++)
            {
                Construction c = e.Queue[i];
                BuildingType b = Economy.Buildings[c.Building];
                float rx = x + 13, rw = w - 26;
                Icon(b.Icon, new Vector2(rx + 8, ry + 14), 16, Gold);
                HexCell cell = _grid.GetCellByIndex(c.Cell);
                Line(b.Name, rx + 24, ry, 13, 28, Body);
                Line(Coord(cell), rx + 24 + W(b.Name + " ", 13), ry, 13, 28, Dim);
                var cancel = new Rectangle(rx + rw - 28, ry, 28, 28);
                string left = Economy.DaysText(b.Days - c.DaysDone);
                Line(left, cancel.X - 8 - W(left, 12), ry, 12, 28, Gold);
                bool hot = Ui.IsHovered(cancel);
                if (hot)
                {
                    Box(cancel, 3, Rgba(201, 164, 92, 0.12f));
                }
                Border(cancel, 3, Rgba(201, 164, 92, 0.35f));
                Cross(new Vector2(cancel.X + 14, cancel.Y + 14), 4, 1.6f, Body);
                var bar = new Rectangle(rx, ry + 28 + 4, rw, 6);
                Raylib.DrawRectangleRec(bar, C("#0e0c09"));
                Border(bar, 0, C("#4a3b25"));
                float done = Math.Min(1f, c.DaysDone / b.Days), pw = (bar.Width - 2) * done;
                Color end = Mix(C("#a07a30"), Gold, done);
                Raylib.DrawRectangleGradientEx(new Rectangle(bar.X + 1, bar.Y + 1, pw, 4), C("#a07a30"), C("#a07a30"), end, end);
                if (hot)
                {
                    HoverHint("Скасувати будову", new Vector2(cancel.X, cancel.Y + 32));
                }
                if (Ui.Hit(cancel, "cancel" + i))
                {
                    e.Cancel(i);
                    break;
                }
                ry += row + 8;
            }
            y += h + 8;
        }
        foreach (Notice n in e.Notices)
        {
            double age = e.Now - n.Born;
            float alpha = (float)Math.Clamp((Economy.NoticeLife - age) / Economy.NoticeFade, 0, 1);
            List<string> lines = Wrap(n.Text, 13, w - 2 - 20 - 18);
            float h = 2 + 16 + lines.Count * 13 * 1.35f;
            var r = new Rectangle(x, y, w, h);
            Box(r, 3, Rgba(22, 19, 14, 0.9f * alpha));
            Border(r, 3, Rgba(201, 164, 92, 0.35f * alpha));
            Disc(new Vector2(x + 11 + 4, y + 9 + 5 + 4), 4, Raylib.Fade(n.Color, alpha));
            for (int l = 0; l < lines.Count; l++)
            {
                Line(lines[l], x + 11 + 18, y + 9 + l * 13 * 1.35f, 13, 13 * 1.35f, Raylib.Fade(Body, alpha));
            }
            y += h + 6;
        }
        return y;
    }

    private static List<string> Wrap(string text, int size, float width)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' '))
        {
            string next = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && W(next, size) > width)
            {
                lines.Add(line);
                line = word;
            }
            else
            {
                line = next;
            }
        }
        lines.Add(line);
        return lines;
    }

    // ---------------------------------------------------------------- bubbles and window

    private void DrawBubbles()
    {
        float x = Ui.Width - 22 - 52, y = HeaderHeight + 16;
        for (int i = 0; i < Bubbles.Length; i++)
        {
            var r = new Rectangle(x, y + i * 62, 52, 52);
            var c = new Vector2(r.X + 26, r.Y + 26);
            bool active = _window == i;
            Shadow(r, 26, 4, 10, 0.6f); // box-shadow: 0 4px 10px rgba(0,0,0,0.6)
            Disc(c, 28, Ink);
            if (active)
            {
                Radial(c, 26, GoldLight, C("#c99a45"), 0.4f, 0.35f);
            }
            else
            {
                Radial(c, 26, C("#3a2f22"), C("#100c08"), 0.4f, 0.35f);
            }
            Ring(c, 24, 4, Rgba(0, 0, 0, active ? 0.12f : 0.25f));
            Ring(c, 26, 2, active ? GoldLight : Bronze);
            Icon(Bubbles[i].Icon, c, 26, active ? Dark : Gold);
            Ui.Block(r);
            if (Ui.IsHovered(r))
            {
                HoverHint(Bubbles[i].Name, new Vector2(r.X - 40, r.Y + r.Height + 6));
            }
            if (Ui.Hit(r, "bubble" + i))
            {
                _window = active ? -1 : i;
            }
        }
        if (_window >= 0)
        {
            DrawWindow();
        }
    }

    private void DrawWindow()
    {
        float w = MathF.Min(560, Ui.Width - 104), x = Ui.Width - 90 - w, y = HeaderHeight + 12;
        const float header = 8 + 32 + 8 + 1;
        int count = Economy.Buildings.Count(b => b.Category == Economy.Categories[_category]);
        float innerW = w - 2 - 28;
        int cols = Math.Max(1, (int)((innerW + 8) / (220 + 8)));
        float cardW = (innerW - (cols - 1) * 8) / cols;
        int rows = (count + cols - 1) / cols;
        float gridH = rows * 70 + (rows - 1) * 8;
        const float tipH = 1 + 10 + 18 * 1.25f + 3 * (4 + 12 * 1.35f) + 10 + 1;
        float h = _window == 0 ? 1 + header + 10 + 36 + 10 + gridH + 10 + tipH + 14 + 1 : 1 + header + 18 + 13 * 1.35f + 18 + 1;
        var r = new Rectangle(x, y, w, h);
        Shadow(r, 4, 12, 30, 0.7f);
        Box(new Rectangle(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), 5, Ink);
        Box(r, 4, C("#2a2319"), C("#15120d"));
        Border(r, 4, Bronze);
        Raylib.DrawRectangleRec(new Rectangle(r.X + 4, r.Y + 1, r.Width - 8, 1), Rgba(255, 225, 170, 0.12f));
        Ui.Block(r);

        // Title bar.
        float hy = y + 1 + 8;
        Icon(Bubbles[_window].Icon, new Vector2(x + 1 + 14 + 11, hy + 16), 22, Gold);
        Line(Bubbles[_window].Name, x + 1 + 14 + 22 + 10, hy, 21, 32, Gold, Serif);
        var close = new Rectangle(x + w - 1 - 10 - 32, hy, 32, 32);
        var cc = new Vector2(close.X + 16, close.Y + 16);
        Disc(cc, 16, Ui.IsHovered(close) ? C("#2a2319") : Dark);
        Ring(cc, 16, 1, Bronze);
        Cross(cc, 4, 1.8f, Gold);
        Raylib.DrawRectangleRec(new Rectangle(x + 1, y + 1 + header - 1, w - 2, 1), Rule);
        if (Ui.Hit(close, "window-close"))
        {
            _window = -1;
            return;
        }
        float cy = y + 1 + header;
        if (_window != 0)
        {
            Line("Розділ ще в розробці.", x + 1 + 14, cy + 18, 13, 13 * 1.35f, Dim);
            return;
        }

        // Category tabs.
        cy += 10;
        float tabW = (innerW - 8) / 3f;
        for (int t = 0; t < Economy.Categories.Length; t++)
        {
            var tab = new Rectangle(x + 1 + 14 + t * (tabW + 4), cy, tabW, 36);
            bool on = _category == t;
            if (on)
            {
                Box(tab, 4, C("#5a4526"), C("#3a2d1c"));
            }
            else
            {
                Box(tab, 4, Dark);
            }
            Border(tab, 4, on ? C("#e0bd6a") : C("#4e3c24"));
            string label = Economy.Categories[t];
            Line(label, tab.X + (tab.Width - W(label, 15, Serif)) * 0.5f, tab.Y, 15, 36, on ? GoldLight : C("#a89a7e"), Serif);
            if (Ui.Hit(tab, "cat" + t))
            {
                _category = t;
                _tip = Array.FindIndex(Economy.Buildings, b => b.Category == Economy.Categories[t]);
            }
        }
        cy += 36 + 10;
        if (Economy.Buildings[_tip].Category != Economy.Categories[_category])
        {
            _tip = Array.FindIndex(Economy.Buildings, b => b.Category == Economy.Categories[_category]);
        }

        // Building cards: a click builds on the selected hex, hovering describes it below.
        int n = 0;
        for (int i = 0; i < Economy.Buildings.Length; i++)
        {
            BuildingType b = Economy.Buildings[i];
            if (b.Category != Economy.Categories[_category])
            {
                continue;
            }
            var card = new Rectangle(x + 1 + 14 + (n % cols) * (cardW + 8), cy + (n / cols) * 78, cardW, 70);
            n++;
            string reason = _economy.CannotBuild(i, Selected);
            bool hover = Ui.IsHovered(card);
            if (hover)
            {
                _tip = i;
            }
            if (reason == null && hover)
            {
                Box(card, 4, C("#3a3125"));
            }
            else if (reason == null)
            {
                Box(card, 4, C("#352b1e"), C("#1d1812"));
                Raylib.DrawRectangleGradientEx(new Rectangle(card.X + 2, card.Y + 2, card.Width - 4, 10),
                    Rgba(255, 225, 170, 0.05f), Rgba(255, 225, 170, 0), Rgba(255, 225, 170, 0), Rgba(255, 225, 170, 0.05f));
            }
            else
            {
                Box(card, 4, C("#14110d"));
            }
            Border(card, 4, _tip == i || (reason == null && hover) ? C("#e8c97a") : reason != null ? C("#3d3427") : Bronze);
            Border(new Rectangle(card.X + 1, card.Y + 1, card.Width - 2, card.Height - 2), 3, Rgba(0, 0, 0, 0.6f));

            var mc = new Vector2(card.X + 1 + 10 + 23, card.Y + 35);
            Radial(mc, 23, C("#3a2f22"), C("#100c08"));
            Ring(mc, 23, 2, reason != null ? C("#3d3427") : C("#c9a45c"));
            Icon(b.Icon, mc, 26, reason != null ? C("#6b6252") : Gold);

            float tx = card.X + 1 + 10 + 46 + 10, tr = card.X + card.Width - 1 - 10;
            float block = 14 * 1.35f + 5 + 11 * 1.35f, ty = card.Y + 35 - block * 0.5f;
            Line(b.Name, tx, ty, 14, 14 * 1.35f, reason != null ? C("#8a7f6a") : GoldLight, Bold);
            float ly = ty + 14 * 1.35f + 5;
            Color costColor = reason != null ? C("#6b6252") : Body;
            Disc(new Vector2(tx + 4, ly + 7.4f), 4, C("#d9a93c"));
            string price = Num(b.Money);
            Line(price, tx + 11, ly, 11, 11 * 1.35f, costColor, Bold);
            float px = tx + 11 + W(price, 11, Bold) + 9;
            foreach ((int t, int amount) in b.Cost)
            {
                Icon(ResourceIcons[HexResources.Types[t].Name], new Vector2(px + 6.5f, ly + 7.4f), 13, ResourceColor(t));
                Line(amount.ToString(), px + 16, ly, 11, 11 * 1.35f, costColor, Bold);
                px += 16 + W(amount.ToString(), 11, Bold) + 9;
            }
            string time = Economy.DaysText(b.Days);
            Line(time, tr - W(time, 11), ly, 11, 11 * 1.35f, C("#9d917a"));
            if (Ui.Hit(card, "card" + i) && reason == null)
            {
                _economy.Build(i, Selected);
            }
        }
        cy += gridH + 10;

        // Details of the hovered building.
        BuildingType sel = Economy.Buildings[_tip];
        var tip = new Rectangle(x + 1 + 14, cy, innerW, tipH);
        Box(tip, 3, Rgba(0, 0, 0, 0.3f));
        Border(tip, 3, Rgba(201, 164, 92, 0.25f));
        float ky = cy + 1 + 10, kx = tip.X + 1 + 12;
        Line(sel.Name, kx, ky, 18, 18 * 1.25f, Gold, Serif);
        ky += 18 * 1.25f + 4;
        string yields = sel.Yields.Length > 0
            ? string.Join(", ", sel.Yields.Select(v => $"+{v.Amount} {HexResources.Types[v.Type].Name.ToLowerInvariant()} на день"))
            : $"+{sel.Income} крон на день";
        Line(yields, kx, ky, 12, 12 * 1.35f, Green);
        ky += 12 * 1.35f + 4;
        string cost = string.Join(" · ", new[] { Num(sel.Money) + " крон" }.Concat(sel.Cost.Select(v => $"{v.Amount} {HexResources.Types[v.Type].Name.ToLowerInvariant()}")));
        Line($"{cost} · будується {Economy.DaysText(sel.Days)}", kx, ky, 12, 12 * 1.35f, Body);
        ky += 12 * 1.35f + 4;
        string reasonText = _economy.CannotBuild(_tip, Selected);
        Line(reasonText ?? "Можна будувати на цьому гексі", kx, ky, 12, 12 * 1.35f, reasonText != null ? Warn : Green, Bold);
    }

    // ---------------------------------------------------------------- bottom left

    private void DrawBottomLeft(HexCell hovered, HexMapCamera camera, float leftBottom)
    {
        Rectangle minimap = DrawMinimap(camera);
        // The mockup's spot, 9 px above its minimap's outer ring (r.Y - 1); a taller minimap than the mockup's pushes it up.
        float bottom = MathF.Min(Ui.Height - 190, minimap.Y - 10);
        HexCell cell = Selected ?? hovered;
        if (cell != null)
        {
            bottom = DrawHexCard(cell, bottom) - 8;
        }
        if (Mode == 1)
        {
            // The game lists more resources than the mockup did: where the filter would run into
            // the notices above, it stands beside the minimap instead.
            float x = 14;
            if (bottom - FilterHeight < leftBottom + 8)
            {
                x = minimap.X + minimap.Width + 8;
                bottom = minimap.Y + minimap.Height;
            }
            DrawFilter(x, bottom);
        }
    }

    private (float W, float H) MinimapWorld =>
        ((_grid.CellCountXValue + 0.5f) * HexMetrics.InnerDiameter, HexMetrics.OuterRadius * (1.5f * _grid.CellCountZValue + 0.5f));

    private void UpdateMinimap()
    {
        HexCellShaderData data = _grid.CellShaderData;
        var key = (Mode, data.ResourceVersion);
        (float ww, float wh) = MinimapWorld;
        int tw = MinimapTextureWidth, th = (int)MathF.Round(tw * wh / ww);
        if (_minimap.Id != 0 && key == _minimapKey && _minimap.Texture.Height == th)
        {
            return;
        }
        if (_minimap.Id == 0 || _minimap.Texture.Height != th)
        {
            if (_minimap.Id != 0)
            {
                Raylib.UnloadRenderTexture(_minimap);
            }
            _minimap = Raylib.LoadRenderTexture(tw, th);
            Raylib.SetTextureFilter(_minimap.Texture, TextureFilter.Bilinear);
        }
        _minimapKey = key;
        int mode = Mode;
        float k = tw / ww;
        Raylib.BeginTextureMode(_minimap);
        Raylib.ClearBackground(C("#10303f"));
        int count = _grid.CellCountXValue * _grid.CellCountZValue;
        for (int i = 0; i < count; i++)
        {
            HexCell cell = _grid.GetCellByIndex(i);
            var center = new Vector2((cell.Position.X + HexMetrics.InnerRadius) * k, (cell.Position.Z + HexMetrics.OuterRadius) * k);
            Raylib.DrawPoly(center, 6, HexMetrics.OuterRadius * 1.02f * k, 30, CellFill(cell, mode, data));
        }
        Raylib.EndTextureMode();
    }

    /// <summary>A cell's colour in the mockup's map modes.</summary>
    private static Color CellFill(HexCell cell, int mode, HexCellShaderData data)
    {
        Color baseColor = Terrain(cell).Color;
        if (mode == 0)
        {
            return baseColor;
        }
        bool water = cell.IsUnderwater;
        Color muted = water ? C("#1e2329") : Mix(baseColor, C("#3a3833"), 0.8f);
        if (mode == 1)
        {
            int t = data.ShownResourceAt(cell.Index);
            if (t < 0)
            {
                return muted;
            }
            float amount = Math.Min(1f, cell.GetResource(t) / (float)HexResources.MaxAmount(t));
            return Mix(muted, ResourceColor(t), 0.35f + 0.65f * amount);
        }
        return cell.Owner > 0 ? Mix(muted, FactionColor(cell.Owner), water ? 0.45f : 0.65f) : muted;
    }

    private Rectangle DrawMinimap(HexMapCamera camera)
    {
        (float ww, float wh) = MinimapWorld;
        float mw = 236, mh = mw * wh / ww;
        float modesH = 3 * 44 + 2 * 6;
        float innerH = MathF.Max(1 + 3 + mh + 3 + 1, modesH);
        float width = 1 + 12 + (1 + 3 + mw + 3 + 1) + 8 + 44 + 12 + 1, height = 1 + 10 + innerH + 10 + 1;
        var r = new Rectangle(14, Ui.Height - 14 - height, width, height);
        Shadow(r, 4, 10, 26, 0.6f);
        Box(new Rectangle(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), 5, Ink);
        Box(r, 4, C("#2c2419"), C("#16120d"));
        Border(r, 4, Bronze);
        Raylib.DrawRectangleRec(new Rectangle(r.X + 4, r.Y + 1, r.Width - 8, 1), Rgba(255, 225, 170, 0.12f));
        Ui.Block(r);

        var frame = new Rectangle(r.X + 1 + 12, r.Y + 1 + 10, 1 + 3 + mw + 3 + 1, 1 + 3 + mh + 3 + 1);
        Raylib.DrawRectangleRec(new Rectangle(frame.X - 1, frame.Y - 1, frame.Width + 2, frame.Height + 2), Ink);
        Raylib.DrawRectangleRec(frame, Ink);
        Border(frame, 0, Bronze);
        Border(new Rectangle(frame.X + 1, frame.Y + 1, frame.Width - 2, frame.Height - 2), 0, C("#2a2117"));
        var dst = new Rectangle(frame.X + 4, frame.Y + 4, mw, mh);
        if (_minimap.Id != 0)
        {
            Texture2D tex = _minimap.Texture;
            Raylib.DrawTexturePro(tex, new Rectangle(0, 0, tex.Width, -tex.Height), dst, Vector2.Zero, 0f, Color.White);
        }

        // What the camera sees, projected on the ground (the mockup's view rectangle, 10 of 1282 units wide).
        float scale = Ui.Scale;
        Vector2[] corners =
        {
            new(0, HeaderHeight * scale), new(Raylib.GetScreenWidth(), HeaderHeight * scale),
            new(Raylib.GetScreenWidth(), Raylib.GetScreenHeight()), new(0, Raylib.GetScreenHeight()),
        };
        // The mockup draws an upright rectangle: the bounds of the four ground points, kept on the map.
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (Vector2 corner in corners)
        {
            (Vector3 o, Vector3 d) = camera.ScreenRay(corner);
            float t = d.Y < -1e-4f ? MathF.Min(-o.Y / d.Y, camera.Far) : camera.Far;
            Vector3 g = o + d * t;
            var p = new Vector2((g.X + HexMetrics.InnerRadius) / ww, (g.Z + HexMetrics.OuterRadius) / wh);
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
        }
        lo = Vector2.Clamp(lo, Vector2.Zero, Vector2.One);
        hi = Vector2.Clamp(hi, Vector2.Zero, Vector2.One);
        float stroke = 10f / 1282f * 236f;
        var view = new Rectangle(dst.X + lo.X * mw, dst.Y + lo.Y * mh, (hi.X - lo.X) * mw, (hi.Y - lo.Y) * mh);
        Raylib.DrawRectangleLinesEx(new Rectangle(view.X - stroke * 0.5f, view.Y - stroke * 0.5f, view.Width + stroke, view.Height + stroke), stroke, GoldLight);

        // Map modes, bottom-aligned beside the minimap.
        float bx = frame.X + frame.Width + 8, by = r.Y + r.Height - 1 - 10 - modesH;
        for (int m = 0; m < Modes.Length; m++)
        {
            var b = new Rectangle(bx, by + m * 50, 44, 44);
            var c = new Vector2(b.X + 22, b.Y + 22);
            bool on = Mode == m;
            if (on)
            {
                Radial(c, 22, GoldLight, C("#c99a45"), 0.4f, 0.35f);
            }
            else
            {
                Disc(c, 22, Dark);
            }
            Ring(c, 20, 2, Rgba(0, 0, 0, 0.25f));
            Ring(c, 22, 2, on ? GoldLight : Bronze);
            foreach (Vector2[] path in Modes[m].Paths)
            {
                Polyline(path, c - new Vector2(10, 10), 20f / 16f, 1.5f * 20f / 16f, on ? Dark : C("#e0bd6a"));
            }
            if (Ui.IsHovered(b))
            {
                HoverHint(Modes[m].Name, new Vector2(b.X, b.Y - 30));
            }
            if (Ui.Hit(b, "mode" + m) && !on)
            {
                _grid.CellShaderData.SetView(m == 1, m == 2);
            }
        }
        return r;
    }

    /// <summary>Card for one hex, its bottom at <paramref name="bottom"/>; returns its top.</summary>
    private float DrawHexCard(HexCell cell, float bottom)
    {
        float x = 14, w = 290, innerX = x + 1 + 10, innerW = w - 2 - 20;
        var chips = new List<(float X, float Y, float W, int Type, string Amount)>();
        float px = 0, py = 0;
        for (int t = 0; t < HexResources.Types.Length; t++)
        {
            int amount = cell.GetResource(t);
            if (amount <= 0)
            {
                continue;
            }
            string text = Num(amount);
            string name = HexResources.Types[t].Name;
            float cw = 1 + 1 + 20 + 5 + W(name + " ", 11) + W(text, 11, Bold) + 8 + 1;
            if (px > 0 && px + cw > innerW)
            {
                px = 0;
                py += 24 + 4;
            }
            chips.Add((px, py, cw, t, text));
            px += cw + 4;
        }
        float chipsH = chips.Count > 0 ? py + 24 : 11 * 1.35f;
        float h = 1 + 8 + 20 + 6 + 11 * 1.35f + 6 + chipsH + 8 + 1;
        var r = new Rectangle(x, bottom - h, w, h);
        Shadow(r, 3, 4, 14, 0.5f);
        Box(r, 3, Rgba(22, 18, 13, 0.92f));
        Border(r, 3, BronzeEdge);
        Ui.Block(r);

        (string title, Color color) = Terrain(cell);
        float y = r.Y + 1 + 8;
        var hc = new Vector2(innerX + 9, y + 10);
        Raylib.DrawPoly(hc, 6, 9.6f, 30, C("#e0bd6a"));
        Raylib.DrawPoly(hc, 6, 8.6f, 30, color);
        Line(title, innerX + 18 + 8, y, 16, 20, Gold, Serif);
        y += 20 + 6;

        // Owner shield (M1 1 H11 V9 L6 14 L1 9 Z, a 12 x 15 box drawn 10 x 12) · owner · building.
        float k = 10f / 12f;
        var o = new Vector2(innerX, y + (11 * 1.35f - 12) * 0.5f);
        Vector2[] shield = { new(6, 7), new(1, 1), new(1, 9), new(6, 14), new(11, 9), new(11, 1), new(1, 1) };
        Raylib.DrawTriangleFan(shield.Select(p => o + p * k).ToArray(), shield.Length, FactionColor(cell.Owner));
        Polyline(shield.Skip(1).ToArray(), o, k, 1f, Ink);
        float lx = innerX + 10 + 6;
        string owner = Economy.FactionName(cell.Owner);
        Color meta = C("#c9bc9f");
        Line(owner, lx, y, 11, 11 * 1.35f, meta);
        lx += W(owner, 11) + 6;
        Line("·", lx, y, 11, 11 * 1.35f, C("#7d725e"));
        lx += W("·", 11) + 6;
        Line(BuildingText(cell), lx, y, 11, 11 * 1.35f, meta);
        y += 11 * 1.35f + 6;

        if (chips.Count == 0)
        {
            Line("Ресурсів немає", innerX, y, 11, 11 * 1.35f, C("#9d917a"));
        }
        foreach ((float cx, float cy, float cw, int t, string amount) in chips)
        {
            var chip = new Rectangle(innerX + cx, y + cy, cw, 24);
            Box(chip, 12, Rgba(0, 0, 0, 0.3f));
            Border(chip, 12, Rgba(201, 164, 92, 0.2f));
            var c = new Vector2(chip.X + 2 + 10, chip.Y + 12);
            Disc(c, 10, C("#100c08"));
            Ring(c, 10, 1, Bronze);
            string name = HexResources.Types[t].Name;
            Icon(ResourceIcons[name], c, 14, ResourceColor(t));
            float tx = chip.X + 2 + 20 + 5;
            Line(name + " ", tx, chip.Y, 11, 24, Body);
            Line(amount, tx + W(name + " ", 11), chip.Y, 11, 24, Body, Bold);
        }
        return r.Y;
    }

    private string BuildingText(HexCell cell)
    {
        if (cell.SpecialIndex == HexCell.CapitalSpecialIndex)
        {
            return "столиця";
        }
        if (_economy.Built.TryGetValue(cell.Index, out int b))
        {
            return Economy.Buildings[b].Name.ToLowerInvariant();
        }
        Construction c = _economy.Queue.Find(q => q.Cell == cell.Index);
        return c != null ? $"будова, {(int)(100 * c.DaysDone / Economy.Buildings[c.Building].Days)}%" : "без будівель";
    }

    private static readonly int[] Listed = Enumerable.Range(0, HexResources.Types.Length).Where(t => !HexResources.Types[t].Produced).ToArray();

    private static float FilterHeight => 1 + 10 + 28 + 2 + (Listed.Length + 1) / 2 * 28 - 2 + 10 + 1;

    private void DrawFilter(float x, float bottom)
    {
        HexCellShaderData data = _grid.CellShaderData;
        int[] listed = Listed;
        float w = 290, colW = (w - 2 - 24 - 10) / 2f, h = FilterHeight;
        var r = new Rectangle(x, bottom - h, w, h);
        Box(r, 3, Rgba(24, 20, 15, 0.95f));
        Border(r, 3, BronzeEdge);
        Ui.Block(r);
        float ix = x + 1 + 12, iy = r.Y + 1 + 10;
        bool all = listed.All(t => data.ShownResources[t]);
        if (Check(new Rectangle(ix, iy, w - 26, 28), all, "all"))
        {
            data.SetResourcesShown(t => !HexResources.Types[t].Produced, !all);
        }
        Line("Усі ресурси", ix + 4 + 13 + 4 + 8, iy, 13, 28, Gold, Bold);
        iy += 28 + 2;
        for (int i = 0; i < listed.Length; i++)
        {
            int t = listed[i];
            var cell = new Rectangle(ix + (i % 2) * (colW + 10), iy + (i / 2) * 28, colW, 26);
            if (Check(cell, data.ShownResources[t], "res" + t))
            {
                data.SetResourceShown(t, !data.ShownResources[t]);
            }
            float sx = cell.X + 4 + 13 + 4 + 6;
            Raylib.DrawRectangleRec(new Rectangle(sx, cell.Y + 8.5f, 9, 9), ResourceColor(t));
            Line(HexResources.Types[t].Name, sx + 9 + 6, cell.Y, 12, 26, Body);
        }
    }

    /// <summary>A browser checkbox (13 px, light scheme) at the start of <paramref name="row"/>; true when clicked.</summary>
    private static bool Check(Rectangle row, bool value, string id)
    {
        var box = new Rectangle(row.X + 4, row.Y + (row.Height - 13) * 0.5f, 13, 13);
        bool hot = Ui.IsHovered(row);
        if (value)
        {
            Box(box, 2, hot ? C("#005cc8") : C("#0075ff"));
            Raylib.DrawLineEx(new Vector2(box.X + 3, box.Y + 6.8f), new Vector2(box.X + 5.4f, box.Y + 9.2f), 1.8f, Color.White);
            Raylib.DrawLineEx(new Vector2(box.X + 5.4f, box.Y + 9.2f), new Vector2(box.X + 10.2f, box.Y + 3.8f), 1.8f, Color.White);
        }
        else
        {
            Box(box, 2, Color.White);
            Border(box, 2, hot ? C("#4f4f4f") : C("#767676"));
        }
        return Ui.Hit(row, "chk" + id);
    }
}
