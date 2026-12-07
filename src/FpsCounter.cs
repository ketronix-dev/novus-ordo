using Raylib_cs;

namespace NovusOrdo;

/// <summary>Frame rate and frame time in the top-right corner, refreshed four times a second.</summary>
public sealed class FpsCounter
{
    public float UpdateInterval = 0.25f;

    public Vector2 Margin = new(10f, 8f);

    private float _timer;
    private int _frames;
    private float _elapsed;
    private string _text = "";

    public void Draw(float delta)
    {
        _timer += delta;
        _elapsed += delta;
        _frames++;
        if (_timer >= UpdateInterval)
        {
            float fps = _frames / _elapsed;
            _text = $"{fps:0} FPS  ({1000f / Math.Max(fps, 0.001f):0.0} ms)";
            _timer = 0f;
            _frames = 0;
            _elapsed = 0f;
        }
        float width = Ui.Measure(_text, 13).X;
        var position = new Vector2(Raylib.GetScreenWidth() - Margin.X - width, Margin.Y);
        Ui.OutlinedText(_text, position, 13, new ColorF(0.85f, 0.95f, 1f).ToRaylib(), new Color(0, 0, 0, 204));
    }
}
