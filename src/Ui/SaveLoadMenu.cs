using Raylib_cs;

namespace NovusOrdo;

/// <summary>Modal dialog listing saved maps, with save/load/delete by name.</summary>
public sealed class SaveLoadMenu
{
    private const string FieldId = "map-name";
    private readonly HexMapEditor _editor;
    private bool _open;
    private bool _saveMode;
    private string _name = "";
    private string _deleteArmed; // map name the Delete button asks to confirm; a second click deletes it
    private string[] _maps = Array.Empty<string>();
    private float _scroll;

    public SaveLoadMenu(HexMapEditor editor)
    {
        _editor = editor;
    }

    public void Open(bool saveMode)
    {
        _saveMode = saveMode;
        _maps = _editor.ListMaps();
        _scroll = 0f;
        _deleteArmed = null;
        _open = true;
        Ui.ModalOpen = true;
        Ui.Focus(FieldId);
        _editor.SetCameraLocked(true);
    }

    private void Close()
    {
        _open = false;
        Ui.ModalOpen = false;
        Ui.ClearFocus();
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
            const float w = 320f, h = 380f;
            var r = new Rectangle((Ui.Width - w) * 0.5f, (Ui.Height - h) * 0.5f, w, h);
            Ui.Panel(r);
            float x = r.X + 16, y = r.Y + 14, bw = w - 32;
            Ui.CenteredText(_saveMode ? "Save Map" : "Load Map", new Rectangle(r.X, y, w, 22), 16, Ui.HeaderText);
            y += 32;

            var list = new Rectangle(x, y, bw, 200);
            Raylib.DrawRectangleRounded(list, 0.03f, 4, new Color(18, 20, 24, 255));
            if (Raylib.CheckCollisionPointRec(Ui.Mouse, list))
            {
                _scroll -= Raylib.GetMouseWheelMove() * 24f;
            }
            _scroll = Math.Clamp(_scroll, 0f, MathF.Max(0f, _maps.Length * 24f - list.Height));
            Ui.BeginScissor(list);
            for (int i = 0; i < _maps.Length; i++)
            {
                var item = new Rectangle(list.X + 3, list.Y + 3 + i * 24 - _scroll, list.Width - 6, 22);
                if (item.Y + item.Height < list.Y || item.Y > list.Y + list.Height)
                {
                    continue;
                }
                if (Ui.Button(item, _maps[i], _maps[i] == _name.Trim(), null, 13))
                {
                    _name = _maps[i];
                }
            }
            Ui.EndScissor();
            if (_maps.Length == 0)
            {
                Ui.CenteredText("no saved maps", list, 13, Ui.DimText);
            }
            y += list.Height + 10;

            bool submit = Ui.TextField(new Rectangle(x, y, bw, 28), ref _name, FieldId);
            if (_name.Length == 0)
            {
                Ui.Text("Map name", new Vector2(x + 7, y + 6), 14, Ui.DimText);
            }
            y += 38;

            float third = (bw - 8) / 3f;
            string mapName = _name.Trim();
            bool valid = HexMapEditor.IsValidMapName(mapName);
            if ((Ui.Button(new Rectangle(x, y, third, 30), _saveMode ? "Save" : "Load") || submit) && valid)
            {
                if (_saveMode)
                {
                    _editor.SaveMap(mapName);
                }
                else
                {
                    _editor.LoadMap(mapName);
                }
                Close();
                return;
            }
            if (_deleteArmed != mapName)
            {
                _deleteArmed = null; // the name changed since the first click
            }
            if (Ui.Button(new Rectangle(x + third + 4, y, third, 30), _deleteArmed != null ? "Sure?" : "Delete") && valid)
            {
                if (_deleteArmed == null)
                {
                    _deleteArmed = mapName;
                }
                else
                {
                    _editor.DeleteMap(mapName);
                    _deleteArmed = null;
                    _name = "";
                    _maps = _editor.ListMaps();
                }
            }
            if (Ui.Button(new Rectangle(x + 2 * (third + 4), y, third, 30), "Cancel") || Raylib.IsKeyPressed(KeyboardKey.Escape))
            {
                Close();
            }
        });
    }
}
