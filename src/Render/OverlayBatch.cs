using System.Runtime.InteropServices;
using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Per-frame triangles drawn over the finished scene: flat-coloured ones
/// (the hover outline) and ones masked by the highlight texture (path
/// markers), and each chunk's decals (borders). The GPU copy is re-uploaded
/// only after the triangles change.
/// </summary>
public sealed unsafe class OverlayBatch
{
    private const int FloatsPerVertex = 9; // position 3, colour 4, uv 2

    private readonly List<float> _flat = new();
    // Drawn before _flat: line rims, so no rim ever lands on another line's fill.
    private readonly List<float> _under = new();
    private readonly List<float> _textured = new();
    private readonly Slot _flatSlot = new(), _texturedSlot = new();
    private readonly List<float> _both = new();

    public void AddTriangle(Vector3 a, Vector3 b, Vector3 c, ColorF color)
    {
        Add(_flat, a, color, Vector2.Zero);
        Add(_flat, b, color, Vector2.Zero);
        Add(_flat, c, color, Vector2.Zero);
    }

    /// <summary>
    /// A strip segment of a "wide" line: both ends sit on the centre line, and
    /// <paramref name="side"/> (an XZ direction, scaled by the relative width)
    /// rides in the uv slot. The overlay shader pushes each corner out along it
    /// by a width it works out per vertex from the camera distance.
    /// </summary>
    public void AddWideQuad(Vector3 a, Vector3 b, Vector2 side, ColorF color, bool under = false)
    {
        List<float> list = under ? _under : _flat;
        Add(list, a, color, side);
        Add(list, a, color, -side);
        Add(list, b, color, side);
        Add(list, b, color, side);
        Add(list, a, color, -side);
        Add(list, b, color, -side);
    }

    /// <summary>A round cap for wide lines, radius in the same relative units.</summary>
    public void AddWideDisc(Vector3 center, float radius, ColorF color, bool under = false)
    {
        List<float> list = under ? _under : _flat;
        const int segments = 10;
        for (int s = 0; s < segments; s++)
        {
            float a0 = s * MathF.Tau / segments, a1 = (s + 1) * MathF.Tau / segments;
            Add(list, center, color, Vector2.Zero);
            Add(list, center, color, new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * radius);
            Add(list, center, color, new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * radius);
        }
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

    private void Add(List<float> list, Vector3 p, ColorF c, Vector2 uv)
    {
        (list == _textured ? _texturedSlot : _flatSlot).Dirty = true;
        list.Add(p.X); list.Add(p.Y); list.Add(p.Z);
        list.Add(c.R); list.Add(c.G); list.Add(c.B); list.Add(c.A);
        list.Add(uv.X); list.Add(uv.Y);
    }

    public void DrawFlat()
    {
        if (_flatSlot.Dirty)
        {
            // Rims first, so no rim ever lands on another line's fill.
            _both.Clear();
            _both.AddRange(_under);
            _both.AddRange(_flat);
            _flatSlot.Upload(_both);
        }
        _flatSlot.Draw();
    }

    public void DrawTextured()
    {
        if (_texturedSlot.Dirty)
        {
            _texturedSlot.Upload(_textured);
        }
        _texturedSlot.Draw();
    }

    public void Clear()
    {
        // An empty batch stays clean: no buffer rebuilt every frame nothing is highlighted.
        _flatSlot.Dirty |= _flat.Count + _under.Count > 0;
        _texturedSlot.Dirty |= _textured.Count > 0;
        _flat.Clear();
        _under.Clear();
        _textured.Clear();
    }

    public void Release()
    {
        _flatSlot.Release();
        _texturedSlot.Release();
    }

    /// <summary>
    /// One GPU copy of a vertex list, uploaded only after the list changes:
    /// chunk decals (borders) are drawn every frame but rebuilt rarely, and
    /// re-uploading all of them per frame halved the frame rate.
    /// </summary>
    private sealed class Slot
    {
        public bool Dirty = true;
        private uint _vao, _vbo;
        private int _vertices, _capacity; // capacity in floats

        // The per-frame overlays (hover outline, path) change every frame: keep the buffer and
        // overwrite it, growing it only when the triangles outgrow it.
        public void Upload(List<float> data)
        {
            Dirty = false;
            _vertices = data.Count / FloatsPerVertex;
            if (_vertices == 0)
            {
                return;
            }
            Span<float> floats = CollectionsMarshal.AsSpan(data);
            fixed (float* p = floats)
            {
                if (data.Count <= _capacity)
                {
                    Rlgl.UpdateVertexBuffer(_vbo, p, data.Count * sizeof(float), 0);
                    return;
                }
                Release();
                _vertices = data.Count / FloatsPerVertex;
                _capacity = data.Count;
                _vao = Rlgl.LoadVertexArray();
                Rlgl.EnableVertexArray(_vao);
                _vbo = Rlgl.LoadVertexBuffer(p, data.Count * sizeof(float), true);
            }
            const int stride = FloatsPerVertex * sizeof(float), glFloat = 0x1406;
            Rlgl.SetVertexAttribute(0, 3, glFloat, false, stride, 0);
            Rlgl.SetVertexAttribute(1, 4, glFloat, false, stride, 3 * sizeof(float));
            Rlgl.SetVertexAttribute(2, 2, glFloat, false, stride, 7 * sizeof(float));
            for (uint i = 0; i < 3; i++)
            {
                Rlgl.EnableVertexAttribute(i);
            }
            Rlgl.DisableVertexArray();
        }

        public void Draw()
        {
            if (_vertices == 0)
            {
                return;
            }
            Rlgl.EnableVertexArray(_vao);
            Rlgl.DrawVertexArray(0, _vertices);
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
            _vertices = _capacity = 0;
        }
    }
}
