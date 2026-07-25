using Godot;

namespace NovusOrdo;

/// <summary>
/// Frame rate readout in a screen corner. Owns its canvas layer so it survives
/// the editor UI being hidden, and samples on a timer rather than every frame so
/// the number stays readable instead of flickering.
/// </summary>
public partial class FpsCounter : Node
{
    /// <summary>Seconds between readings.</summary>
    [Export] public float UpdateInterval = 0.25f;

    [Export] public Vector2 Margin = new(10f, 8f);

    private Label _label;
    private float _timer;

    public override void _Ready()
    {
        var layer = new CanvasLayer { Layer = 4 };
        AddChild(layer);

        _label = new Label
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Position = Margin,
        };
        _label.AddThemeFontSizeOverride("font_size", 13);
        _label.AddThemeColorOverride("font_color", new Color(0.85f, 0.95f, 1f));
        // An outline keeps it legible over both bright terrain and dark water.
        _label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.8f));
        _label.AddThemeConstantOverride("outline_size", 4);
        layer.AddChild(_label);

        Refresh();
    }

    public override void _Process(double delta)
    {
        _timer += (float)delta;
        if (_timer < UpdateInterval)
        {
            return;
        }
        _timer = 0f;
        Refresh();
    }

    private void Refresh()
    {
        double fps = Performance.GetMonitor(Performance.Monitor.TimeFps);
        double frameMs = Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0;
        _label.Text = $"{fps:0} FPS  ({frameMs:0.0} ms)";
    }
}
