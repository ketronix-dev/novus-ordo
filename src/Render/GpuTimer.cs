using System.Runtime.InteropServices;

namespace NovusOrdo;

/// <summary>
/// GPU time per render pass from OpenGL timer queries (GL 3.3 core), for --benchmark.
/// rlgl has no binding for queries, so the entry points come from raylib's own loader
/// (rlGetProcAddress). Results are read three frames late, so reading never stalls
/// the CPU on the GPU. Passes may not nest: GL allows one TIME_ELAPSED query at a time.
/// </summary>
public sealed unsafe class GpuTimer : System.IDisposable
{
    private const uint TimeElapsed = 0x88BF, QueryResult = 0x8866;
    private const int Latency = 3;

    [DllImport("raylib", EntryPoint = "rlGetProcAddress")]
    private static extern nint GetProcAddress([MarshalAs(UnmanagedType.LPStr)] string name);

    private readonly delegate* unmanaged<int, uint*, void> _gen;
    private readonly delegate* unmanaged<int, uint*, void> _delete;
    private readonly delegate* unmanaged<uint, uint, void> _begin;
    private readonly delegate* unmanaged<uint, void> _end;
    private readonly delegate* unmanaged<uint, uint, ulong*, void> _getU64;

    private readonly string[] _passes;
    private readonly uint[] _queries; // [frame slot, pass]
    private readonly bool[] _issued;
    private int _frame, _open = -1;

    /// <summary>Milliseconds summed per pass over every frame read so far.</summary>
    public readonly double[] TotalMs;
    public int FramesRead { get; private set; }

    public System.ReadOnlySpan<string> Passes => _passes;

    public GpuTimer(params string[] passes)
    {
        _gen = (delegate* unmanaged<int, uint*, void>)Load("glGenQueries");
        _delete = (delegate* unmanaged<int, uint*, void>)Load("glDeleteQueries");
        _begin = (delegate* unmanaged<uint, uint, void>)Load("glBeginQuery");
        _end = (delegate* unmanaged<uint, void>)Load("glEndQuery");
        _getU64 = (delegate* unmanaged<uint, uint, ulong*, void>)Load("glGetQueryObjectui64v");
        _passes = passes;
        _queries = new uint[(Latency + 1) * passes.Length];
        _issued = new bool[_queries.Length];
        TotalMs = new double[passes.Length];
        fixed (uint* q = _queries)
        {
            _gen(_queries.Length, q);
        }
    }

    private static nint Load(string name)
    {
        nint p = GetProcAddress(name);
        return p != 0 ? p : throw new System.InvalidOperationException($"OpenGL function {name} not found");
    }

    private int Slot(int frame, int pass) => (frame % (Latency + 1)) * _passes.Length + pass;

    public void Begin(int pass)
    {
        System.Diagnostics.Debug.Assert(_open < 0, "GPU timer passes may not nest");
        int i = Slot(_frame, pass);
        _begin(TimeElapsed, _queries[i]);
        _issued[i] = true;
        _open = pass;
    }

    public void End()
    {
        _end(TimeElapsed);
        _open = -1;
    }

    /// <summary>Call once a frame, after its last pass: collects the frame from <see cref="Latency"/> frames ago.</summary>
    public void EndFrame()
    {
        _frame++;
        int old = _frame - Latency;
        if (old < 0)
        {
            return;
        }
        for (int p = 0; p < _passes.Length; p++)
        {
            int i = Slot(old, p);
            if (!_issued[i])
            {
                continue;
            }
            ulong ns; // three frames on it is done; if not, this waits rather than drop the sample
            _getU64(_queries[i], QueryResult, &ns);
            TotalMs[p] += ns / 1e6;
            _issued[i] = false;
        }
        FramesRead++;
    }

    public void Reset()
    {
        System.Array.Clear(TotalMs);
        FramesRead = 0;
    }

    public void Dispose()
    {
        fixed (uint* q = _queries)
        {
            _delete(_queries.Length, q);
        }
    }
}
