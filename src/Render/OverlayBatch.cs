using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Per-frame triangles drawn over the finished scene: flat-coloured ones
/// (the hover outline) and ones masked by the highlight texture (path
/// markers). Rebuilt every frame; small enough to stream.
/// </summary>
public sealed unsafe class OverlayBatch
{
    private const int FloatsPerVertex = 9; // position 3, colour 4, uv 2

    private readonly List<float> _flat = new();
    private readonly List<float> _textured = new();
    private uint _vao, _vbo;

    public void AddTriangle(Vector3 a, Vector3 b, Vector3 c, ColorF color)
    {
        Add(_flat, a, color, Vector2.Zero);
        Add(_flat, b, color, Vector2.Zero);
        Add(_flat, c, color, Vector2.Zero);
    }

    /// <summary>A textured quad: corners in the order (u0,v0) (u1,v0) (u0,v1) (u1,v1).</summary>
    public void AddTexturedQuad(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 v4, ColorF color)
    {
        Add(_textured, v1, color, new Vector2(0f, 0f));
        Add(_textured, v2, color, new Vector2(1f, 0f));
        Add(_textured, v3, color, new Vector2(0f, 1f));
        Add(_textured, v2, color, new Vector2(1f, 0f));
        Add(_textured, v4, color, new Vector2(1f, 1f));
        Add(_textured, v3, color, new Vector2(0f, 1f));
    }

    private static void Add(List<float> list, Vector3 p, ColorF c, Vector2 uv)
    {
        list.Add(p.X); list.Add(p.Y); list.Add(p.Z);
        list.Add(c.R); list.Add(c.G); list.Add(c.B); list.Add(c.A);
        list.Add(uv.X); list.Add(uv.Y);
    }

    public void DrawFlat() => Draw(_flat);

    public void DrawTextured() => Draw(_textured);

    public void Clear()
    {
        _flat.Clear();
        _textured.Clear();
    }

    private void Draw(List<float> data)
    {
        if (data.Count == 0)
        {
            return;
        }
        Release();
        float[] array = data.ToArray();
        _vao = Rlgl.LoadVertexArray();
        Rlgl.EnableVertexArray(_vao);
        fixed (float* p = array)
        {
            _vbo = Rlgl.LoadVertexBuffer(p, array.Length * sizeof(float), true);
        }
        const int stride = FloatsPerVertex * sizeof(float), glFloat = 0x1406;
        Rlgl.SetVertexAttribute(0, 3, glFloat, false, stride, 0);
        Rlgl.SetVertexAttribute(1, 4, glFloat, false, stride, 3 * sizeof(float));
        Rlgl.SetVertexAttribute(2, 2, glFloat, false, stride, 7 * sizeof(float));
        for (uint i = 0; i < 3; i++)
        {
            Rlgl.EnableVertexAttribute(i);
        }
        Rlgl.DrawVertexArray(0, array.Length / FloatsPerVertex);
        Rlgl.DisableVertexArray();
    }

    public void Release()
    {
        if (_vao != 0)
        {
            Rlgl.UnloadVertexArray(_vao);
            _vao = 0;
        }
        if (_vbo != 0)
        {
            Rlgl.UnloadVertexBuffer(_vbo);
            _vbo = 0;
        }
    }
}
