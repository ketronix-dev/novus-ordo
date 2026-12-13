using System.Numerics;
using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Sun shadows and ambient occlusion for a static sun: two height maps of the whole map,
/// drawn from the terrain and feature meshes whenever they change (<see cref="HexGrid.MeshVersion"/>)
/// and read by common.glsl's SunShadow and BakedOcclusion, one texture read each per pixel.
/// <list type="bullet">
/// <item>The sun map (0.5 world units a texel) projects every point along the sun onto the
/// ground plane and keeps the highest: whatever on a point's ray to the sun stands above it
/// shadows it.</item>
/// <item>The top map (1 unit a texel, mipmapped) keeps the highest surface straight up; its
/// mips' averages say how far a point sits below its surroundings.</item>
/// </list>
/// Both are in canonical (unwrapped) world coordinates; on a wrapping map they span exactly
/// the wrap width and repeat, and every chunk is drawn three times to cover the seam.
/// </summary>
public sealed unsafe class ShadowBake : IDisposable
{
    private const float SunTexel = 0.5f, TopTexel = 1f;
    private const int GlLinear = 0x2601, GlRepeat = 0x2901, GlClampToEdge = 0x812F;
    private const int GlMinFilter = 0x2801, GlMagFilter = 0x2800, GlWrapS = 0x2802, GlWrapT = 0x2803;

    private readonly ShaderProgram _bake = new("bake.vs", "bake.fs");
    private Target _sun, _top;
    private int _version = -1;
    private int _farmVersion = -1;
    private Vector4 _rect;
    private Vector2 _y, _slope;
    private bool _wrapping;

    private struct Target
    {
        public uint Fbo, Color, Depth;
        public int Width, Height;
    }

    /// <summary>Re-bake if the meshes changed since the last bake. Leaves the default framebuffer bound.</summary>
    public void Update(HexGrid grid, Vector3 lightDir, FarmModels farms)
    {
        if (grid.MeshVersion == _version && farms.Version == _farmVersion)
        {
            return;
        }
        _version = grid.MeshVersion;
        _farmVersion = farms.Version;
        _slope = new Vector2(lightDir.X / lightDir.Y, lightDir.Z / lightDir.Y);

        float yMin = float.MaxValue, yMax = float.MinValue;
        foreach (HexGridChunk chunk in grid.Chunks)
        {
            if (chunk.Terrain.VertexCount > 0)
            {
                yMin = MathF.Min(yMin, chunk.Terrain.BoundsMin.Y);
                yMax = MathF.Max(yMax, chunk.Terrain.BoundsMax.Y);
            }
        }
        if (yMin > yMax)
        {
            return;
        }
        yMin -= 1f;
        yMax += 14f; // trees, buildings and walls stand above the ground
        _y = new Vector2(yMin, 1f / (yMax - yMin));

        // The map's extent, plus room for the sun to carry the tallest point sideways.
        _wrapping = grid.Wrapping;
        float mapWidth = grid.CellCountXValue * HexMetrics.InnerDiameter;
        float x0 = -HexMetrics.InnerDiameter, width = mapWidth + 2f * HexMetrics.InnerDiameter;
        float reachX = MathF.Abs(_slope.X) * (yMax - yMin), reachZ = MathF.Abs(_slope.Y) * (yMax - yMin);
        if (_wrapping)
        {
            (x0, width) = (0f, mapWidth);
        }
        else
        {
            x0 -= reachX;
            width += 2f * reachX;
        }
        float z0 = -2f * HexMetrics.OuterRadius - reachZ;
        float height = (grid.CellCountZValue * 1.5f + 4f) * HexMetrics.OuterRadius + 2f * reachZ;
        _rect = new Vector4(x0, z0, 1f / width, 1f / height);

        Ensure(ref _sun, (int)MathF.Round(width / SunTexel), (int)MathF.Round(height / SunTexel));
        Ensure(ref _top, (int)MathF.Round(width / TopTexel), (int)MathF.Round(height / TopTexel));

        Rlgl.DrawRenderBatchActive();
        Rlgl.DisableColorBlend();
        Rlgl.DisableBackfaceCulling();
        Rlgl.EnableDepthTest();
        Rlgl.EnableDepthMask();
        _bake.Use();
        _bake.Set("u_bakeRect", _rect);
        _bake.Set("u_bakeY", _y);
        Draw(grid, _sun, _slope, mapWidth, farms);
        Draw(grid, _top, Vector2.Zero, mapWidth, farms);
        Rlgl.DisableFramebuffer();
        int mips = 1;
        Rlgl.GenTextureMipmaps(_top.Color, _top.Width, _top.Height, PixelFormat.UncompressedR16, &mips);
        Rlgl.TextureParameters(_top.Color, GlWrapS, _wrapping ? GlRepeat : GlClampToEdge);
        Rlgl.TextureParameters(_sun.Color, GlWrapS, _wrapping ? GlRepeat : GlClampToEdge);
    }

    private void Draw(HexGrid grid, Target target, Vector2 slope, float mapWidth, FarmModels farms)
    {
        Rlgl.EnableFramebuffer(target.Fbo);
        Rlgl.Viewport(0, 0, target.Width, target.Height);
        Rlgl.ClearColor(0, 0, 0, 0); // the lowest height: open sky
        Rlgl.ClearScreenBuffers();
        _bake.Set("u_bakeSlope", slope);
        ReadOnlySpan<float> copies = _wrapping ? stackalloc float[] { -mapWidth, 0f, mapWidth } : stackalloc float[] { 0f };
        foreach (float shift in copies)
        {
            _bake.Set("u_offset", new Vector3(shift, 0f, 0f));
            foreach (HexGridChunk chunk in grid.Chunks)
            {
                chunk.Terrain.Draw();
                chunk.Features.Mesh.Draw();
            }
            farms.DrawBake();
        }
    }

    private static void Ensure(ref Target t, int width, int height)
    {
        if (t.Fbo != 0 && t.Width == width && t.Height == height)
        {
            return;
        }
        Release(ref t);
        t.Width = width;
        t.Height = height;
        t.Fbo = Rlgl.LoadFramebuffer();
        t.Color = Rlgl.LoadTexture(null, width, height, PixelFormat.UncompressedR16, 1);
        t.Depth = Rlgl.LoadTextureDepth(width, height, true);
        Rlgl.FramebufferAttach(t.Fbo, t.Color, FramebufferAttachType.ColorChannel0, FramebufferAttachTextureType.Texture2D, 0);
        Rlgl.FramebufferAttach(t.Fbo, t.Depth, FramebufferAttachType.Depth, FramebufferAttachTextureType.Renderbuffer, 0);
        if (!Rlgl.FramebufferComplete(t.Fbo))
        {
            throw new InvalidOperationException("Shadow bake framebuffer is incomplete.");
        }
        Rlgl.TextureParameters(t.Color, GlMinFilter, GlLinear);
        Rlgl.TextureParameters(t.Color, GlMagFilter, GlLinear);
        Rlgl.TextureParameters(t.Color, GlWrapT, GlClampToEdge);
    }

    /// <summary>Hand a scene shader the maps; call after its Use().</summary>
    public void Bind(ShaderProgram s, bool on)
    {
        on &= _sun.Fbo != 0;
        s.Set("u_bakeOn", on ? 1 : 0);
        if (!on)
        {
            return;
        }
        s.Texture("u_sunMap", _sun.Color);
        s.Texture("u_topMap", _top.Color);
        s.Set("u_bakeRect", _rect);
        s.Set("u_bakeSlope", _slope);
        s.Set("u_bakeY", _y);
    }

    private static void Release(ref Target t)
    {
        if (t.Fbo != 0)
        {
            Rlgl.UnloadFramebuffer(t.Fbo); // deletes the attached depth renderbuffer too
            Rlgl.UnloadTexture(t.Color);
        }
        t = default;
    }

    public void Dispose()
    {
        Release(ref _sun);
        Release(ref _top);
    }
}
