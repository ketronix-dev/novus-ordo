using Raylib_cs;

namespace NovusOrdo;

/// <summary>Modal dialog for creating a map: size, generated or blank, wrapping.</summary>
public sealed class NewMapMenu
{
    private readonly HexMapEditor _editor;
    private bool _open;
    private bool _generate;
    private bool _wrapping;

    public NewMapMenu(HexMapEditor editor)
    {
        _editor = editor;
        _generate = editor.GenerateMaps;
        _wrapping = editor.Wrapping;
    }

    public bool IsOpen => _open;

    public void Open()
    {
        _open = true;
        Ui.ModalOpen = true;
        _editor.SetCameraLocked(true);
    }

    private void Close()
    {
        _open = false;
        Ui.ModalOpen = false;
        _editor.SetCameraLocked(false);
    }

    public void Draw()
    {
        if (!_open)
        {
            return;
        }
        Ui.Modal(() =>
        {
            const float w = 220f, h = 290f;
            var r = new Rectangle((Raylib.GetScreenWidth() - w) * 0.5f, (Raylib.GetScreenHeight() - h) * 0.5f, w, h);
            Ui.Panel(r);
            float x = r.X + 20, y = r.Y + 14, bw = w - 40;
            Ui.CenteredText("New Map", new Rectangle(r.X, y, w, 22), 16, Ui.HeaderText);
            y += 30;
            if (Ui.Checkbox(new Rectangle(x, y, bw, 22), "Generate map", ref _generate))
            {
                _editor.SetGenerateMaps(_generate);
            }
            y += 26;
            if (Ui.Checkbox(new Rectangle(x, y, bw, 22), "Wrapping", ref _wrapping))
            {
                _editor.SetWrapping(_wrapping);
            }
            y += 32;
            // Dimensions must stay multiples of the 5x5 chunk size.
            foreach (var (label, sx, sz) in new[] { ("Small", 40, 30), ("Medium", 80, 60), ("Large", 160, 120) })
            {
                if (Ui.Button(new Rectangle(x, y, bw, 30), label))
                {
                    Close();
                    _editor.CreateNewMap(sx, sz);
                    return;
                }
                y += 36;
            }
            if (Ui.Button(new Rectangle(x, y, bw, 30), "Cancel") || Raylib.IsKeyPressed(KeyboardKey.Escape))
            {
                Close();
                return;
            }
            y += 38;
            // Surface the seed so a map worth keeping can be regenerated later.
            Ui.CenteredText($"seed: {_editor.GetMapSeed()}", new Rectangle(r.X, y, w, 14), 11, Ui.DimText);
        });
    }
}
