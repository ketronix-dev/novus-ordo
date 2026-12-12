using System.Linq;
using System.Diagnostics;
using System.IO;

namespace NovusOrdo;

/// <summary>
/// --benchmark: renders a few fixed camera views of the current map, uncapped, and
/// prints per view the frame time (mean, P95, P99), the CPU share of it, GPU time per
/// render pass (timer queries) and what was drawn. Same map and window size each run,
/// so numbers compare across commits.
/// </summary>
public sealed class Benchmark
{
    private const int WarmupFrames = 60, MeasuredFrames = 300;

    private readonly (string Name, System.Action Place)[] _views;
    private readonly GpuTimer _timer;
    private readonly List<double> _frameMs = new(), _cpuMs = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _view, _frame;
    private long _draws, _triangles, _chunks;
    private double _frameStart, _lapStart;
    /// <summary>CPU ms per section of the frame (see <see cref="Lap"/>), summed over the measured frames.</summary>
    private readonly List<(string Name, double Ms)> _laps = new();

    private readonly HexGrid _grid;

    private long CollisionBytes() => _grid.Chunks.Sum(c => c.Terrain.CollisionBytes);

    public Benchmark(HexGrid grid, HexMapCamera camera, GpuTimer timer)
    {
        _grid = grid;
        _timer = timer;
        camera.EdgeScrollEnabled = false;
        HexCell sea = Densest(grid, c => c.IsUnderwater), peaks = Densest(grid, c => HexMetrics.IsMountainTerrain(c.TerrainTypeIndex));
        _views = new (string, System.Action)[]
        {
            ("start", () => { }), // the view the game opens with
            ("far", () => { camera.SetZoom(0f); camera.CenterOnMap(); }),
            ("sea", () => { camera.SetZoom(0.5f); camera.CenterOn(sea.Position); }),
            ("mountains", () => { camera.SetZoom(0.5f); camera.CenterOn(peaks.Position); }),
        };
        Console.WriteLine($"benchmark: map {grid.CellCountXValue}x{grid.CellCountZValue}, window {Raylib_cs.Raylib.GetScreenWidth()}x{Raylib_cs.Raylib.GetScreenHeight()}, " +
            $"{WarmupFrames} warm-up + {MeasuredFrames} measured frames per view");
    }

    /// <summary>The cell with the most cells within two steps that match, itself matching.</summary>
    private static HexCell Densest(HexGrid grid, System.Func<HexCell, bool> match)
    {
        HexCell best = grid.GetCellByIndex(0);
        int bestCount = -1;
        for (int i = 0; i < grid.CellCountXValue * grid.CellCountZValue; i++)
        {
            HexCell cell = grid.GetCellByIndex(i);
            if (!match(cell))
            {
                continue;
            }
            int count = 0;
            for (var d = HexDirection.NE; d <= HexDirection.NW; d++)
            {
                HexCell n = cell.GetNeighbor(d);
                if (n == null || !match(n))
                {
                    continue;
                }
                count++;
                for (var d2 = HexDirection.NE; d2 <= HexDirection.NW; d2++)
                {
                    HexCell m = n.GetNeighbor(d2);
                    count += m != null && match(m) ? 1 : 0;
                }
            }
            if (count > bestCount)
            {
                (best, bestCount) = (cell, count);
            }
        }
        return best;
    }

    /// <summary>Call at the top of the frame, before the camera updates.</summary>
    public void BeginFrame()
    {
        if (_frame == 0)
        {
            _views[_view].Place();
        }
        if (_frame == WarmupFrames)
        {
            _timer.Reset();
            _frameMs.Clear();
            _cpuMs.Clear();
            _laps.Clear();
            _draws = _triangles = _chunks = 0;
        }
        HexMesh.DrawCalls = HexMesh.TrianglesDrawn = 0;
        _frameStart = _lapStart = _clock.Elapsed.TotalMilliseconds;
    }

    /// <summary>Close a CPU section of the frame begun at the previous lap (or the frame's start).</summary>
    public void Lap(string name)
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        int i = _laps.FindIndex(l => l.Name == name);
        if (i < 0)
        {
            _laps.Add((name, 0));
            i = _laps.Count - 1;
        }
        _laps[i] = (name, _laps[i].Ms + now - _lapStart);
        _lapStart = now;
    }

    /// <summary>Call just before EndDrawing: the CPU's part of the frame ends here.</summary>
    public void CpuDone(int visibleChunks)
    {
        _cpuMs.Add(_clock.Elapsed.TotalMilliseconds - _frameStart);
        _draws += HexMesh.DrawCalls;
        _triangles += HexMesh.TrianglesDrawn;
        _chunks += visibleChunks;
    }

    /// <summary>Call after EndDrawing. False once every view has been measured.</summary>
    public bool EndFrame()
    {
        _frameMs.Add(_clock.Elapsed.TotalMilliseconds - _frameStart);
        _timer.EndFrame();
        if (++_frame < WarmupFrames + MeasuredFrames)
        {
            return true;
        }
        Report(_views[_view].Name);
        _frame = 0;
        if (++_view < _views.Length)
        {
            return true;
        }
        Console.WriteLine($"memory: working set {Environment.WorkingSet >> 20} MiB, live managed heap {GC.GetTotalMemory(true) >> 20} MiB, " +
            $"terrain collision geometry {CollisionBytes() >> 20} MiB");
        ReportGpuMemory();
        return false;
    }

    // Device-wide VRAM usage includes the desktop and other apps. Linux exposes
    // this process's allocations and their actual placement per DRM client.
    private static void ReportGpuMemory()
    {
        Debug.Assert(MiB("16384 KiB") == MiB("16 MiB") && MiB("0") == "0.0 MiB" && MiB(null) == "n/a");
        const string path = "/proc/self/fdinfo";
        var seen = new HashSet<(string Device, string Client)>();
        try
        {
            foreach (string file in OperatingSystem.IsLinux() ? Directory.EnumerateFiles(path) : [])
            {
                string[] lines;
                try
                {
                    lines = File.ReadAllLines(file);
                }
                catch (FileNotFoundException)
                {
                    continue; // Descriptors can close during enumeration.
                }
                string Field(string key) =>
                    lines.FirstOrDefault(s => s.StartsWith(key, StringComparison.Ordinal))?[key.Length..].Trim();
                if (Field("drm-driver:") != "amdgpu" || Field("drm-client-id:") is not string id ||
                    !seen.Add((Field("drm-pdev:"), id)))
                {
                    continue;
                }
                string Region(string name) =>
                    $"{MiB(Field($"amd-requested-{name}:"))} requested, " +
                    $"{MiB(Field($"drm-resident-{name}:") ?? Field($"drm-memory-{name}:"))} resident";
                Console.WriteLine($"GPU memory (amdgpu client {id}): VRAM {Region("vram")}; GTT {Region("gtt")}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"GPU memory: unavailable ({e.Message})");
            return;
        }
        if (seen.Count == 0)
        {
            Console.WriteLine("GPU memory: unavailable (requires Linux amdgpu fdinfo)");
        }
    }

    private static string MiB(string field)
    {
        string[] parts = field?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not [_, ..] || !long.TryParse(parts[0], out long value) || value < 0)
        {
            return "n/a";
        }
        return parts switch
        {
            [_] or [_, "B"] => $"{value / 1048576d:F1} MiB",
            [_, "KiB"] => $"{value / 1024d:F1} MiB",
            [_, "MiB"] => $"{value:F1} MiB",
            _ => "n/a",
        };
    }

    private void Report(string name)
    {
        _frameMs.Sort();
        double mean = _frameMs.Average(), p95 = _frameMs[(int)(_frameMs.Count * 0.95)], p99 = _frameMs[(int)(_frameMs.Count * 0.99)];
        int n = _cpuMs.Count;
        Console.WriteLine($"{name}: {1000 / mean:F0} FPS, frame {mean:F2} ms (P95 {p95:F2}, P99 {p99:F2}), CPU {_cpuMs.Average():F2} ms; " +
            $"{_draws / n} draws, {_triangles / n / 1000}k triangles, {_chunks / n} chunks");
        Console.WriteLine($"  CPU: {string.Join(", ", _laps.Select(l => $"{l.Name} {l.Ms / n:F2}"))}");
        int frames = Math.Max(1, _timer.FramesRead);
        double total = _timer.TotalMs.Sum() / frames;
        var passes = Renderer.TimedPasses.Select((p, i) => $"{p} {_timer.TotalMs[i] / frames:F2}");
        Console.WriteLine($"  GPU {total:F2} ms: {string.Join(", ", passes)}");
    }
}
