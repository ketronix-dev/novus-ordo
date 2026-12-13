using Raylib_cs;

namespace NovusOrdo;

public static class Program
{
    public static int Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
        if (options.Check)
        {
            return MeshCheck.Run(options.SizeX, options.SizeZ, options.Seed, options.Wrap, options.MaxOpen, options.MaxFaceDown);
        }
        return Game.Run(options);
    }
}

/// <summary>Window, main loop and the wiring between map, input, renderer and UI.</summary>
public static class Game
{
    public static int Run(Options options)
    {
        // No vsync: it would pin the frame rate to the monitor (60 Hz); cap in software instead.
        Raylib.SetConfigFlags(ConfigFlags.ResizableWindow);
        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.InitWindow(1280, 720, "Novus Ordo");
        Raylib.SetTargetFPS(options.Uncapped || options.Benchmark ? 0 : 60);
        Raylib.SetExitKey(KeyboardKey.Null); // Escape closes dialogs instead
        Raylib.SetWindowMinSize(640, 400);
        if (options.ShotPath == null && !options.Benchmark) // those two keep a fixed 1280x720 window
        {
            // Borderless full screen, pixel for pixel. Under xwayland-satellite a desktop maximize
            // never resizes the X window (nor says so): a 1280x720 window was stretched, pixelated,
            // and a monitor-sized one is cut off under Glide's bar. F11 gives the (monitor-sized) window.
            int monitor = Raylib.GetCurrentMonitor();
            Raylib.SetWindowSize(Raylib.GetMonitorWidth(monitor), Raylib.GetMonitorHeight(monitor));
            Raylib.ToggleBorderlessWindowed();
        }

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
        if (options.ShotPath != null)
        {
            camera.EdgeScrollEnabled = false; // wherever the real pointer sits, the shot stays put
        }

        var renderer = new Renderer { WaterQuality = options.WaterQuality, Fxaa = !options.Off.Contains("fxaa"), Shadows = !options.Off.Contains("shadows"), Haze = !options.Off.Contains("haze"), Detail = !options.Off.Contains("detail") };
        var newMapMenu = new NewMapMenu(editor);
        var saveLoadMenu = new SaveLoadMenu(editor);
        var tooltip = new HexCellTooltip();
        var fps = new FpsCounter();
        if (!options.Edit)
        {
            fps.Bottom = true; // the HUD's top bar and bubbles fill the top right; free above the credit line
            fps.Margin.Y = 28;
        }
        // Fly mode (the default for now): camera only. Edit mode stays on
        // underneath because that is what reveals the whole map -- the fog of
        // war only applies in game mode -- but nothing reads input to edit it.
        bool fly = !options.Edit;
        EditorPanel panel = fly ? null : new EditorPanel(editor, newMapMenu, saveLoadMenu);
        var viewModes = new ViewModeBar(grid.CellShaderData);
        var economy = new Economy();
        Hud hud = null;
        var zoneLabels = new ResourceZoneLabels();
        if (fly)
        {
            editor.SetEditMode(true);
            camera.DragButton = MouseButton.Left;
            economy.Reset(grid);
            hud = new Hud(grid, economy);
            Ui.DesignScale = true;
            HexCell capital = FindCapital(grid, Economy.Player);
            if (capital != null)
            {
                // Start with a hex next to the capital selected, a wooded one if there is one (as the mockup does).
                for (int d = 0; d < 6; d++)
                {
                    HexCell n = capital.GetNeighbor((HexDirection)d);
                    if (n != null && n.Owner == Economy.Player && !n.IsUnderwater && (hud.Selected == null || n.GetResource(Economy.Wood) > 0))
                    {
                        hud.Selected = n;
                    }
                }
                camera.CenterOn(capital.Position);
                // Zoom so a hex is as wide as in the mockup, whose map fits the window: 78 of 900 px (unless --zoom says otherwise).
                if (options.Zoom == null)
                {
                    float best = 0f, bestError = float.MaxValue;
                    float target = 78f / HexMetrics.InnerDiameter * Raylib.GetScreenHeight() / 900f;
                    for (int i = 0; i <= 40; i++)
                    {
                        camera.SetZoom(i / 40f);
                        camera.CenterOn(capital.Position);
                        if (camera.WorldToScreen(capital.Position, out _, out float ppu) && MathF.Abs(ppu - target) < bestError)
                        {
                            best = i / 40f;
                            bestError = MathF.Abs(ppu - target);
                        }
                    }
                    camera.SetZoom(best);
                    camera.CenterOn(capital.Position);
                }
                // Then move it left of centre, clear of the build window that starts open on the right.
                if (camera.WorldToScreen(capital.Position, out _, out float pixelsPerUnit))
                {
                    camera.CenterOn(capital.Position + new Vector3(Raylib.GetScreenWidth() * 0.2f / pixelsPerUnit, 0f, 0f));
                }
            }
        }

        var selectedOutline = new HexCellOutline { LineColor = new ColorF(0.92f, 0.76f, 0.39f), FillAlpha = 0f };
        HexCell hovered = null;
        editor.CellUnderCursor = () => hovered;
        gameUI.CellUnderCursor = () => hovered;

        Benchmark bench = null;
        if (options.Benchmark)
        {
            renderer.Timer = new GpuTimer(Renderer.TimedPasses);
            bench = new Benchmark(grid, camera, renderer.Timer);
        }

        if (options.Focus is (int fx, int fz))
        {
            HexCell focus = grid.GetCellByOffset(Math.Clamp(fx, 0, grid.CellCountXValue - 1), Math.Clamp(fz, 0, grid.CellCountZValue - 1));
            camera.CenterOn(focus.Position);
        }

        int frame = 0;
        while (!Raylib.WindowShouldClose())
        {
            bench?.BeginFrame();
            float dt = Raylib.GetFrameTime();
            if (Raylib.IsKeyPressed(KeyboardKey.F11))
            {
                Raylib.ToggleBorderlessWindowed();
            }
            Ui.BeginFrame();
            bool overUi = Ui.PointerOverUi;
            bool keyboard = Ui.KeyboardCaptured || Ui.ModalOpen;

            camera.Update(dt, overUi, keyboard);
            // Triangulate anything edited last frame before picking against it.
            grid.Update(dt);

            hovered = null;
            // The benchmark picks at the window's centre, so the user's pointer can't change its numbers.
            Vector2 pointer = bench != null ? new Vector2(Raylib.GetScreenWidth(), Raylib.GetScreenHeight()) / 2 : Raylib.GetMousePosition();
            // A shot leaves the pointer out: it would draw a hover outline wherever the real pointer sits.
            if ((!overUi || bench != null) && options.ShotPath == null)
            {
                (Vector3 origin, Vector3 direction) = camera.ScreenRay(pointer);
                if (grid.Raycast(origin, direction, out Vector3 hit))
                {
                    hovered = grid.GetCell(hit);
                }
            }
            if (!fly)
            {
                editor.Update(overUi, keyboard);
                gameUI.Update(overUi);
            }
            hud?.Update(dt, hovered, overUi || keyboard);
            tooltip.BuildOutline(hovered, renderer.Overlay);
            if (hud?.Selected != null && hud.Selected != hovered)
            {
                selectedOutline.Build(hud.Selected, renderer.Overlay);
            }

            bench?.Lap("update");
            Raylib.BeginDrawing();
            // A shot animates by frame, not wall clock, so the same command draws the same image.
            renderer.Render(grid, camera, options.ShotPath != null ? frame / 60f : (float)(Raylib.GetTime() % 3600.0), fly ? economy : null);
            bench?.Lap("render");
            renderer.Timer?.Begin(Renderer.UiPass);
            DrawLabels(grid, camera);
            zoneLabels.Draw(grid, camera);
            hud?.DrawWorld(camera);
            bench?.Lap("labels");
            Ui.Begin();
            if (hud != null)
            {
                hud.Draw(hovered, camera);
            }
            else
            {
                tooltip.Draw(hovered);
                viewModes.Draw();
            }
            panel?.Draw();
            newMapMenu.Draw();
            saveLoadMenu.Draw();
            fps.Draw(dt);
            Ui.End();
            Ui.EndFrame();

            if (bench != null)
            {
                bench.Lap("ui");
                Rlgl.DrawRenderBatchActive(); // the UI's GPU work happens at this flush
                renderer.Timer.End();
                bench.Lap("flush");
                bench.CpuDone(renderer.VisibleChunks);
                Raylib.EndDrawing();
                if (!bench.EndFrame())
                {
                    break;
                }
                continue;
            }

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
        renderer.Timer?.Dispose();
        renderer.Dispose();
        hud?.Unload();
        Ui.UnloadFonts();
        Raylib.CloseWindow();
        return 0;
    }


    private static HexCell FindCapital(HexGrid grid, int owner)
    {
        for (int i = 0; i < grid.CellCountXValue * grid.CellCountZValue; i++)
        {
            HexCell cell = grid.GetCellByIndex(i);
            if (cell.SpecialIndex == HexCell.CapitalSpecialIndex && cell.Owner == owner)
            {
                return cell;
            }
        }
        return null;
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
    /// <summary>--check passes with at most this many interior open edges / face-down triangles (the known baseline).</summary>
    public int MaxOpen, MaxFaceDown;
    /// <summary>No 60 FPS cap.</summary>
    public bool Uncapped;
    /// <summary>Water quality profile: 0 low, 1 medium, 2 high (<c>--water</c>, see Renderer.WaterQuality).</summary>
    public int WaterQuality = 2;
    /// <summary>Effects turned off (<c>--off fxaa</c>), to see or time what each costs.</summary>
    public string[] Off = Array.Empty<string>();
    /// <summary>Measure fixed camera views uncapped in a 1280x720 window, print the numbers, quit.</summary>
    public bool Benchmark;
    /// <summary>Save a screenshot to this path after <see cref="ShotFrames"/> frames, then exit.</summary>
    public string ShotPath;
    public int ShotFrames = 90;
    public int SizeX = 105, SizeZ = 75;
    public int? Seed;
    public bool Wrap;
    /// <summary>Editor panel, painting, units and fog of war; off = fly-around camera only.</summary>
    public bool Edit;
    /// <summary>Start zoomed (0 = farthest, 1 = closest) instead of the default.</summary>
    public float? Zoom;
    /// <summary>Centre the camera on this cell (offset column, row) at startup.</summary>
    public (int X, int Z)? Focus;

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
                case "--max-open": o.MaxOpen = int.Parse(Next()); break;
                case "--uncapped": o.Uncapped = true; break;
                case "--water":
                    string water = Next();
                    o.WaterQuality = Array.IndexOf(new[] { "low", "medium", "high" }, water);
                    if (o.WaterQuality < 0)
                    {
                        throw new ArgumentException("--water is low, medium or high");
                    }
                    break;
                case "--off":
                    string[] off = Next().Split(',');
                    if (System.Linq.Enumerable.FirstOrDefault(System.Linq.Enumerable.Except(off, new[] { "fxaa", "shadows", "haze", "detail" })) is string unknown)
                    {
                        throw new ArgumentException($"--off takes a comma list of: fxaa, shadows, haze, detail (not {unknown})");
                    }
                    o.Off = [.. o.Off, .. off];
                    break;
                case "--graphics":
                    // A preset of --water and --off; either, given after it, still adjusts it.
                    switch (Next())
                    {
                        case "low": o.WaterQuality = 0; o.Off = ["fxaa", "shadows", "haze", "detail"]; break;
                        case "medium": o.WaterQuality = 1; o.Off = ["haze"]; break;
                        case "high": o.WaterQuality = 2; o.Off = []; break;
                        default: throw new ArgumentException("--graphics is low, medium or high");
                    }
                    break;
                case "--benchmark": o.Benchmark = true; break;
                case "--max-facedown": o.MaxFaceDown = int.Parse(Next()); break;
                case "--shot": o.ShotPath = Next(); break;
                case "--frames":
                    o.ShotFrames = int.Parse(Next());
                    if (o.ShotFrames < 1)
                    {
                        throw new ArgumentException("--frames must be at least 1");
                    }
                    break;
                case "--seed": o.Seed = int.Parse(Next()); break;
                case "--wrap": o.Wrap = true; break;
                case "--edit": o.Edit = true; break;
                case "--zoom": o.Zoom = float.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                case "--focus":
                    string[] cell = Next().Split(',');
                    if (cell.Length != 2 || !int.TryParse(cell[0], out int cx) || !int.TryParse(cell[1], out int cz))
                    {
                        throw new ArgumentException("--focus is COLUMN,ROW, e.g. 40,30");
                    }
                    o.Focus = (cx, cz);
                    break;
                case "--size":
                    string[] parts = Next().Split('x');
                    if (parts.Length != 2 || !int.TryParse(parts[0], out o.SizeX) || !int.TryParse(parts[1], out o.SizeZ) ||
                        o.SizeX < HexMapGenerator.MinSize || o.SizeZ < HexMapGenerator.MinSize ||
                        o.SizeX % HexMetrics.ChunkSizeX != 0 || o.SizeZ % HexMetrics.ChunkSizeZ != 0)
                    {
                        throw new ArgumentException(
                            $"--size is WIDTHxHEIGHT, both multiples of 5 and at least {HexMapGenerator.MinSize}, e.g. 80x60");
                    }
                    break;
                default: throw new ArgumentException($"Unknown option {a}");
            }
        }
        return o;
    }
}
