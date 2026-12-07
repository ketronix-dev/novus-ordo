using Raylib_cs;

namespace NovusOrdo;

public static class Program
{
    public static int Main(string[] args)
    {
        var options = Options.Parse(args);
        if (options.Check)
        {
            return MeshCheck.Run(options.SizeX, options.SizeZ, options.Seed, options.Wrap);
        }
        return Game.Run(options);
    }
}

/// <summary>Window, main loop and the wiring between map, input, renderer and UI.</summary>
public static class Game
{
    public static int Run(Options options)
    {
        Raylib.SetConfigFlags(ConfigFlags.ResizableWindow | ConfigFlags.VSyncHint);
        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.InitWindow(1280, 720, "Novus Ordo");
        Raylib.SetExitKey(KeyboardKey.Null); // Escape closes dialogs instead
        Raylib.SetWindowMinSize(640, 400);

        var grid = new HexGrid();
        var gameUI = new HexGameUI { Grid = grid };
        var editor = new HexMapEditor(grid, gameUI);
        var camera = new HexMapCamera(grid);
        editor.SetWrapping(options.Wrap);
        if (options.Seed is int seed)
        {
            editor.SetUseFixedSeed(true);
            editor.SetMapSeed(seed);
            editor.CreateNewMap(options.SizeX, options.SizeZ);
            editor.SetUseFixedSeed(false);
        }
        else
        {
            editor.GenerateStartupMap();
        }
        camera.CenterOnMap();
        if (options.Zoom is float zoom)
        {
            camera.SetZoom(zoom);
        }

        var renderer = new Renderer();
        var newMapMenu = new NewMapMenu(editor);
        var saveLoadMenu = new SaveLoadMenu(editor);
        var panel = new EditorPanel(editor, newMapMenu, saveLoadMenu);
        var tooltip = new HexCellTooltip();
        var fps = new FpsCounter();

        HexCell hovered = null;
        editor.CellUnderCursor = () => hovered;
        gameUI.CellUnderCursor = () => hovered;

        int frame = 0;
        while (!Raylib.WindowShouldClose())
        {
            float dt = Raylib.GetFrameTime();
            Ui.BeginFrame();
            bool overUi = Ui.PointerOverUi;
            bool keyboard = Ui.KeyboardCaptured || Ui.ModalOpen;

            camera.Update(dt, overUi, keyboard);
            // Triangulate anything edited last frame before picking against it.
            grid.Update(dt);

            hovered = null;
            if (!overUi)
            {
                (Vector3 origin, Vector3 direction) = camera.ScreenRay(Ui.Mouse);
                if (grid.Raycast(origin, direction, out Vector3 hit))
                {
                    hovered = grid.GetCell(hit);
                }
            }
            editor.Update(overUi, keyboard);
            gameUI.Update(overUi);
            tooltip.BuildOutline(hovered, renderer.Overlay);

            Raylib.BeginDrawing();
            renderer.Render(grid, camera, (float)(Raylib.GetTime() % 3600.0));
            DrawLabels(grid, camera);
            tooltip.Draw(hovered);
            panel.Draw();
            newMapMenu.Draw();
            saveLoadMenu.Draw();
            fps.Draw(dt);
            Ui.EndFrame();

            frame++;
            if (options.ShotPath != null && frame == options.ShotFrames)
            {
                Rlgl.DrawRenderBatchActive(); // the UI is still queued in raylib's batch
                Image image = Raylib.LoadImageFromScreen();
                Raylib.ExportImage(image, options.ShotPath);
                Raylib.UnloadImage(image);
                Console.WriteLine($"Saved {options.ShotPath}");
                Raylib.EndDrawing();
                break;
            }
            Raylib.EndDrawing();
        }

        foreach (HexGridChunk chunk in grid.Chunks)
        {
            chunk.Release();
        }
        renderer.Dispose();
        Ui.UnloadFonts();
        Raylib.CloseWindow();
        return 0;
    }

    /// <summary>
    /// Cell labels (path turn counts), drawn as screen text at each cell,
    /// sized as if lying on the ground: about 4.8 world units tall.
    /// </summary>
    private static void DrawLabels(HexGrid grid, HexMapCamera camera)
    {
        foreach (HexGridChunk chunk in grid.Chunks)
        {
            foreach (HexCell cell in chunk.Cells)
            {
                if (cell?.Label == null || !cell.LabelVisible)
                {
                    continue;
                }
                Vector3 p = cell.Position + new Vector3(chunk.OffsetX, 0.1f, 0f);
                if (!camera.WorldToScreen(p, out Vector2 screen, out float pixelsPerUnit))
                {
                    continue;
                }
                // Rounded to steps of 4 px: each size is its own font atlas.
                int size = Math.Clamp((int)(4.8f * pixelsPerUnit) / 4 * 4, 8, 72);
                Vector2 s = Ui.Measure(cell.Label, size);
                Ui.Text(cell.Label, screen - s * 0.5f, size, Color.Black);
            }
        }
    }
}

/// <summary>Command-line switches.</summary>
public sealed class Options
{
    /// <summary>Generate, triangulate and verify the terrain mesh, then exit (no window).</summary>
    public bool Check;
    /// <summary>Save a screenshot to this path after <see cref="ShotFrames"/> frames, then exit.</summary>
    public string ShotPath;
    public int ShotFrames = 90;
    public int SizeX = 40, SizeZ = 30;
    public int? Seed;
    public bool Wrap;
    /// <summary>Start zoomed (0 = farthest, 1 = closest) instead of the default.</summary>
    public float? Zoom;

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
            switch (a)
            {
                case "--check": o.Check = true; break;
                case "--shot": o.ShotPath = Next(); break;
                case "--frames": o.ShotFrames = int.Parse(Next()); break;
                case "--seed": o.Seed = int.Parse(Next()); break;
                case "--wrap": o.Wrap = true; break;
                case "--zoom": o.Zoom = float.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                case "--size":
                    string[] parts = Next().Split('x');
                    o.SizeX = int.Parse(parts[0]);
                    o.SizeZ = int.Parse(parts[1]);
                    break;
                default: throw new ArgumentException($"Unknown option {a}");
            }
        }
        return o;
    }
}
