using System.Text;
using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// A small immediate-mode UI on top of raylib's 2D drawing: panels, labels,
/// buttons, toggles, sliders, checkboxes and a text field. Widgets are called
/// every frame from the draw code and report interaction through their return
/// values. Rectangles drawn with <see cref="Panel"/> mark the area the UI
/// owns, so world input can ignore clicks that land on it.
/// </summary>
public static class Ui
{
    public static readonly Color PanelColor = new(28, 30, 36, 235);
    public static readonly Color ButtonColor = new(52, 56, 66, 255);
    public static readonly Color ButtonHover = new(68, 74, 88, 255);
    public static readonly Color ButtonActive = new(86, 112, 160, 255);
    public static readonly Color TextColor = new(224, 228, 234, 255);
    public static readonly Color DimText = new(150, 158, 172, 255);
    public static readonly Color HeaderText = new(191, 217, 255, 255);
    public static readonly Color Accent = new(110, 160, 240, 255);

    private static readonly Dictionary<(string file, int size), Font> Fonts = new();
    private static readonly List<Rectangle> Blocking = new();
    private static readonly List<Rectangle> BlockingLastFrame = new();
    private static int _activeId;
    private static int _focusId;
    private static bool _mouseConsumed;
    private static int _modalDepth;
    private static bool _pressOwnedByUi;

    /// <summary>A text field has keyboard focus: world shortcuts must stay quiet.</summary>
    public static bool KeyboardCaptured => _focusId != 0;

    /// <summary>The pointer is over UI drawn last frame (or a modal is open).</summary>
    public static bool PointerOverUi { get; private set; }

    /// <summary>While set, only widgets drawn inside the modal react.</summary>
    public static bool ModalOpen { get; set; }

    /// <summary>
    /// UI zoom: everything between <see cref="Begin"/> and <see cref="End"/> is
    /// laid out in UI units and drawn this many pixels per unit, so text and
    /// widgets grow together. Larger on tall windows. Quantized, since every
    /// font pixel size is its own atlas.
    /// </summary>
    public static float Scale { get; private set; } = 1f;

    private const float BaseScale = 1.4f;

    /// <summary>
    /// One UI unit per CSS pixel, as a browser at 100% shows the UI mockup (the game
    /// HUD is laid out in its CSS pixels), instead of the editor's rule. Below the
    /// mockup's 760 px minimum height it shrinks rather than overflow.
    /// </summary>
    public static bool DesignScale { get; set; }

    // Scale while drawing UI, 1 outside it (labels drawn straight over the map).
    private static float _drawScale = 1f;

    /// <summary>The pointer in UI units. World picking wants Raylib.GetMousePosition (pixels).</summary>
    public static Vector2 Mouse => Raylib.GetMousePosition() / Scale;

    /// <summary>Window size in UI units.</summary>
    public static float Width => Raylib.GetScreenWidth() / Scale;
    public static float Height => Raylib.GetScreenHeight() / Scale;

    /// <summary>Start drawing UI: zooms raylib's 2D drawing by <see cref="Scale"/>.</summary>
    public static void Begin()
    {
        Raylib.BeginMode2D(new Camera2D { Zoom = Scale });
        _drawScale = Scale;
    }

    public static void End()
    {
        Raylib.EndMode2D();
        _drawScale = 1f;
    }

    // The open scissor in UI units: widgets clipped away by it don't react either.
    private static Rectangle? _clip;

    /// <summary>Scissor in UI units (raylib's takes window pixels). Close it with <see cref="EndScissor"/>.</summary>
    public static void BeginScissor(Rectangle r)
    {
        _clip = r;
        Raylib.BeginScissorMode((int)(r.X * _drawScale), (int)(r.Y * _drawScale), (int)(r.Width * _drawScale), (int)(r.Height * _drawScale));
    }

    public static void EndScissor()
    {
        _clip = null;
        Raylib.EndScissorMode();
    }

    /// <summary>Call once per frame before any world input is processed.</summary>
    public static void BeginFrame()
    {
        Scale = DesignScale
            ? Raylib.GetWindowScaleDPI().Y * MathF.Max(0.75f, MathF.Min(1f, Raylib.GetScreenHeight() / 760f))
            : MathF.Round(BaseScale * MathF.Max(1f, Raylib.GetScreenHeight() / 1080f) * 10f) / 10f;
        Vector2 m = Mouse;
        bool over = ModalOpen;
        foreach (Rectangle r in BlockingLastFrame)
        {
            if (Raylib.CheckCollisionPointRec(m, r))
            {
                over = true;
            }
        }
        // A press that starts on the UI stays the UI's until release, so
        // dragging a slider off the panel or closing a dialog with a click
        // never paints the map underneath.
        bool anyDown = Raylib.IsMouseButtonDown(MouseButton.Left) || Raylib.IsMouseButtonDown(MouseButton.Right);
        if (!anyDown)
        {
            _pressOwnedByUi = false;
        }
        else if (over && (Raylib.IsMouseButtonPressed(MouseButton.Left) || Raylib.IsMouseButtonPressed(MouseButton.Right)))
        {
            _pressOwnedByUi = true;
        }
        PointerOverUi = over || _pressOwnedByUi;
        Blocking.Clear();
        _mouseConsumed = false;
        if (!Raylib.IsMouseButtonDown(MouseButton.Left))
        {
            _activeId = 0;
        }
    }

    /// <summary>Call once per frame after all widgets are drawn.</summary>
    public static void EndFrame()
    {
        BlockingLastFrame.Clear();
        BlockingLastFrame.AddRange(Blocking);
        // A click outside every text field drops keyboard focus.
        if (Raylib.IsMouseButtonPressed(MouseButton.Left) && !_mouseConsumed)
        {
            _focusId = 0;
        }
    }

    /// <summary>A font from assets/fonts at one pixel size; each (file, size) pair is its own atlas.</summary>
    public static Font Font(string file, int size)
    {
        if (!Fonts.TryGetValue((file, size), out Font font))
        {
            // Latin-1, Cyrillic (map names), and the few marks the UI uses.
            var codepoints = new List<int>();
            for (int c = 32; c < 256; c = c == 126 ? 160 : c + 1) // skip DEL and C1 controls
            {
                codepoints.Add(c);
            }
            for (int c = 0x400; c < 0x500; c++)
            {
                codepoints.Add(c);
            }
            codepoints.AddRange(new[] { 0x2014, 0x2026, 0x2212 });
            font = Raylib.LoadFontEx(Assets.Path("fonts/" + file), size, codepoints.ToArray(), codepoints.Count);
            Raylib.SetTextureFilter(font.Texture, TextureFilter.Bilinear);
            Fonts[(file, size)] = font;
        }
        return font;
    }

    public static void UnloadFonts()
    {
        foreach (Font f in Fonts.Values)
        {
            Raylib.UnloadFont(f);
        }
        Fonts.Clear();
    }

    // The atlas is rasterized at the pixel size the text ends up on screen.
    private static Font ScaledFont(float size, string file = "NotoSans-Regular.ttf") => Font(file, (int)MathF.Round(size * _drawScale));

    // raylib's DrawTextEx and MeasureTextEx find each glyph by a linear search of the font's
    // ~450 (Cyrillic last), after converting the string to UTF-8: 0.7 ms of CPU a frame for the
    // HUD's text. These do the same maths with a codepoint lookup.
    private static readonly Dictionary<uint, Dictionary<int, int>> GlyphIndices = new();
    private const float LineSpacing = 2f; // raylib's default textLineSpacing

    private static unsafe int GlyphIndex(Font font, Dictionary<int, int> map, int codepoint)
    {
        if (!map.TryGetValue(codepoint, out int index))
        {
            index = -1;
            for (int i = 0; i < font.GlyphCount; i++)
            {
                if (font.Glyphs[i].Value == codepoint)
                {
                    index = i;
                    break;
                }
            }
            map[codepoint] = index = index >= 0 ? index : (codepoint == '?' ? 0 : GlyphIndex(font, map, '?'));
        }
        return index;
    }

    private static Dictionary<int, int> GlyphMap(Font font)
    {
        if (!GlyphIndices.TryGetValue(font.Texture.Id, out var map))
        {
            GlyphIndices[font.Texture.Id] = map = new Dictionary<int, int>();
        }
        return map;
    }

    /// <summary>raylib's MeasureTextEx.</summary>
    public static unsafe Vector2 Measure(string text, float size, string file = "NotoSans-Regular.ttf", float spacing = 0f)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Vector2.Zero;
        }
        Font font = ScaledFont(size, file);
        var map = GlyphMap(font);
        float width = 0f, widest = 0f, height = size;
        int count = 0, most = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            count++;
            if (rune.Value == '\n')
            {
                widest = MathF.Max(widest, width);
                width = 0f;
                height += size + LineSpacing;
                count = 0;
                continue;
            }
            int i = GlyphIndex(font, map, rune.Value);
            width += font.Glyphs[i].AdvanceX != 0 ? font.Glyphs[i].AdvanceX : font.Recs[i].Width + font.Glyphs[i].OffsetX;
            most = Math.Max(most, count);
        }
        widest = MathF.Max(widest, width);
        return new Vector2(widest * size / font.BaseSize + (most - 1) * spacing, height);
    }

    /// <summary>raylib's DrawTextEx, the position snapped to whole pixels.</summary>
    public static unsafe void Text(string text, Vector2 position, float size, Color color, string file = "NotoSans-Regular.ttf", float spacing = 0f)
    {
        Font font = ScaledFont(size, file);
        var map = GlyphMap(font);
        position = new Vector2(MathF.Round(position.X * _drawScale) / _drawScale, MathF.Round(position.Y * _drawScale) / _drawScale);
        float scale = size / font.BaseSize, pad = font.GlyphPadding;
        float x = 0f, y = 0f;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value == '\n')
            {
                y += size + LineSpacing;
                x = 0f;
                continue;
            }
            int i = GlyphIndex(font, map, rune.Value);
            GlyphInfo glyph = font.Glyphs[i];
            Rectangle rec = font.Recs[i];
            if (rune.Value != ' ' && rune.Value != '\t')
            {
                var dst = new Rectangle(position.X + x + (glyph.OffsetX - pad) * scale, position.Y + y + (glyph.OffsetY - pad) * scale,
                    (rec.Width + 2 * pad) * scale, (rec.Height + 2 * pad) * scale);
                var src = new Rectangle(rec.X - pad, rec.Y - pad, rec.Width + 2 * pad, rec.Height + 2 * pad);
                Raylib.DrawTexturePro(font.Texture, src, dst, Vector2.Zero, 0f, color);
            }
            x += (glyph.AdvanceX != 0 ? glyph.AdvanceX : rec.Width) * scale + spacing;
        }
    }

    /// <summary>Text with a dark outline, for drawing straight over the map.</summary>
    public static void OutlinedText(string text, Vector2 position, int size, Color color, Color outline)
    {
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                if (dx != 0 || dy != 0)
                {
                    Text(text, position + new Vector2(dx, dy), size, outline);
                }
            }
        }
        Text(text, position, size, color);
    }

    public static void CenteredText(string text, Rectangle r, int size, Color color)
    {
        Vector2 s = Measure(text, size);
        Text(text, new Vector2(r.X + (r.Width - s.X) * 0.5f, r.Y + (r.Height - s.Y) * 0.5f), size, color);
    }

    /// <summary>A background panel; also claims its area from world input.</summary>
    public static void Panel(Rectangle r, Color? color = null)
    {
        Raylib.DrawRectangleRounded(r, 6f / MathF.Min(r.Width, r.Height), 6, color ?? PanelColor);
        Blocking.Add(r);
    }

    /// <summary>Claim an area from world input without drawing anything (custom-drawn UI).</summary>
    public static void Block(Rectangle r) => Blocking.Add(r);

    /// <summary>The pointer is over this rectangle (and no modal hides it).</summary>
    public static bool IsHovered(Rectangle r) => Hovered(r);

    /// <summary>A custom-drawn control was clicked this frame.</summary>
    public static bool Hit(Rectangle r, string id) => Clicked(r, Id(r, id));

    public static void Separator(float x, float y, float width) =>
        Raylib.DrawRectangle((int)x, (int)y, (int)width, 1, new Color(255, 255, 255, 30));

    private static bool Interactive => !ModalOpen || _modalDepth > 0;

    /// <summary>Run widget code that stays live while a modal is open.</summary>
    public static void Modal(Action draw)
    {
        // Dim everything behind the dialog and swallow clicks on it.
        Raylib.DrawRectangle(0, 0, (int)Width + 1, (int)Height + 1, new Color(0, 0, 0, 140));
        _modalDepth++;
        try
        {
            draw();
        }
        finally
        {
            _modalDepth--;
        }
    }

    private static bool Hovered(Rectangle r)
    {
        Vector2 m = Mouse;
        if (!Interactive || !Raylib.CheckCollisionPointRec(m, r) || (_clip is Rectangle clip && !Raylib.CheckCollisionPointRec(m, clip)))
        {
            return false;
        }
        // UI that claimed this spot later in the frame (last frame's order) is drawn over this widget:
        // it takes the pointer, so one click never fires a hidden widget too.
        for (int i = Blocking.Count; i < BlockingLastFrame.Count; i++)
        {
            if (Raylib.CheckCollisionPointRec(m, BlockingLastFrame[i]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool Clicked(Rectangle r, int id)
    {
        if (Hovered(r) && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            _activeId = id;
            _mouseConsumed = true;
            return true;
        }
        return false;
    }

    private static int Id(Rectangle r, string label) => HashCode.Combine((int)r.X, (int)r.Y, label);

    public static bool Button(Rectangle r, string label, bool selected = false, Color? textColor = null, int size = 13)
    {
        bool hover = Hovered(r);
        Color bg = selected ? ButtonActive : hover ? ButtonHover : ButtonColor;
        Raylib.DrawRectangleRounded(r, 0.25f, 4, bg);
        CenteredText(label, r, size, textColor ?? TextColor);
        return Clicked(r, Id(r, label));
    }

    /// <summary>A labelled on/off switch. Returns true when it flips.</summary>
    public static bool Switch(Rectangle r, string label, ref bool value)
    {
        bool changed = false;
        if (Clicked(r, Id(r, label)))
        {
            value = !value;
            changed = true;
        }
        Text(label, new Vector2(r.X, r.Y + (r.Height - 15) * 0.5f), 14, TextColor);
        var track = new Rectangle(r.X + r.Width - 36, r.Y + (r.Height - 16) * 0.5f, 34, 16);
        Raylib.DrawRectangleRounded(track, 1f, 8, value ? Accent : ButtonColor);
        float knobX = value ? track.X + track.Width - 9 : track.X + 9;
        Raylib.DrawCircle((int)knobX, (int)(track.Y + 8), 6, TextColor);
        return changed;
    }

    public static bool Checkbox(Rectangle r, string label, ref bool value)
    {
        bool changed = false;
        if (Clicked(r, Id(r, label)))
        {
            value = !value;
            changed = true;
        }
        var box = new Rectangle(r.X, r.Y + (r.Height - 14) * 0.5f, 14, 14);
        Raylib.DrawRectangleRounded(box, 0.3f, 4, Hovered(r) ? ButtonHover : ButtonColor);
        if (value)
        {
            Raylib.DrawRectangleRounded(new Rectangle(box.X + 3, box.Y + 3, 8, 8), 0.3f, 4, Accent);
        }
        if (label.Length > 0)
        {
            Text(label, new Vector2(box.X + 20, r.Y + (r.Height - 14) * 0.5f), 13, TextColor);
        }
        return changed;
    }

    /// <summary>Integer slider. Returns true while the value changes.</summary>
    public static bool Slider(Rectangle r, ref int value, int min, int max)
    {
        int id = Id(r, "slider");
        if (Clicked(r, id))
        {
            _activeId = id;
        }
        int before = value;
        if (_activeId == id && Raylib.IsMouseButtonDown(MouseButton.Left))
        {
            float t = Math.Clamp((Mouse.X - r.X - 6) / (r.Width - 12), 0f, 1f);
            value = min + (int)MathF.Round(t * (max - min));
        }
        float y = r.Y + r.Height * 0.5f;
        Raylib.DrawRectangleRounded(new Rectangle(r.X + 6, y - 2, r.Width - 12, 4), 1f, 4, ButtonColor);
        float frac = max > min ? (float)(value - min) / (max - min) : 0f;
        float kx = r.X + 6 + frac * (r.Width - 12);
        Raylib.DrawRectangleRounded(new Rectangle(r.X + 6, y - 2, kx - r.X - 6, 4), 1f, 4, Accent);
        Raylib.DrawCircle((int)kx, (int)y, _activeId == id || Hovered(r) ? 7 : 6, TextColor);
        return value != before;
    }

    /// <summary>Single-line text input. Returns true when Enter is pressed.</summary>
    public static bool TextField(Rectangle r, ref string text, string id, int maxLength = 48)
    {
        int key = HashCode.Combine(id);
        if (Clicked(r, key))
        {
            _focusId = key;
        }
        bool focused = _focusId == key;
        Raylib.DrawRectangleRounded(r, 0.2f, 4, new Color(18, 20, 24, 255));
        Raylib.DrawRectangleRoundedLinesEx(r, 0.2f, 4, 1f, focused ? Accent : ButtonColor);
        bool submitted = false;
        if (focused)
        {
            for (int c = Raylib.GetCharPressed(); c > 0; c = Raylib.GetCharPressed())
            {
                if (c >= 32 && c < 0x500 && c != 127 && text.Length < maxLength)
                {
                    text += (char)c;
                }
            }
            if ((Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace)) && text.Length > 0)
            {
                text = text[..^1];
            }
            if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter))
            {
                submitted = true;
            }
        }
        BeginScissor(new Rectangle(r.X + 4, r.Y, r.Width - 8, r.Height));
        Text(text, new Vector2(r.X + 7, r.Y + (r.Height - 15) * 0.5f), 14, TextColor);
        if (focused && (int)(Raylib.GetTime() * 2) % 2 == 0)
        {
            float cx = r.X + 8 + Measure(text, 14).X;
            Raylib.DrawRectangle((int)cx, (int)r.Y + 5, 1, (int)r.Height - 10, TextColor);
        }
        EndScissor();
        return submitted;
    }

    /// <summary>Give a text field focus without a click (dialogs opening).</summary>
    public static void Focus(string id) => _focusId = HashCode.Combine(id);

    public static void ClearFocus() => _focusId = 0;
}

/// <summary>Locates files shipped next to the executable.</summary>
public static class Assets
{
    public static string Path(string relative) =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "assets", relative);
}
