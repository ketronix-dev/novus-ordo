using Raylib_cs;

namespace NovusOrdo;

/// <summary>
/// Draws the map. One frame is:
///
/// 1. Opaque pass into an HDR target (RGBA16F colour + depth texture):
///    terrain, features, border, units, then the road decals blended on top.
/// 2. Snapshot of that pass for the water: colour (refraction, reflections)
///    and raw depth into a float texture, so the
///    water can read both while still depth-testing against the live buffer.
/// 3. Transparent pass into the same target: sea, shore and estuary water,
///    then rivers over them (blended, depth-tested, no depth writes).
/// 4. Overlays drawn over everything without depth: path highlights and the
///    hover outline.
/// 5. Filmic tonemap (to an LDR target when FXAA is on).
/// 6. FXAA to the window; 2D UI is drawn after by the caller.
///
/// Lighting is a single sun plus flat ambient, matching the original scene:
/// light along -(-0.3687, 0.7660, 0.5265), colour (1, 0.96, 0.9), ambient
/// (0.55, 0.72, 0.85) at 0.3, background (0.55, 0.72, 0.85).
/// </summary>
public sealed unsafe class Renderer : IDisposable
{
    private const int GlTextureWrapS = 0x2802, GlTextureWrapT = 0x2803;
    private const int GlMagFilter = 0x2800, GlMinFilter = 0x2801;
    private const int GlNearest = 0x2600, GlLinear = 0x2601, GlLinearMipmapLinear = 0x2703;
    private const int GlRepeat = 0x2901, GlClampToEdge = 0x812F;
    private const int AnisotropicFilter = 0x3000;

    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(-0.36868784f, 0.76604444f, 0.5265408f));
    private static readonly Vector3 LightColor = new ColorF(1f, 0.96f, 0.9f).SrgbToLinear().ToVector3();
    private static readonly Vector3 Background = new ColorF(0.55f, 0.72f, 0.85f).SrgbToLinear().ToVector3();
    private static readonly Vector3 Ambient = Background * 0.3f;
    private static readonly ColorF UnitColor = new(0f, 0f, 1f);

    private readonly ShaderProgram _terrain, _road, _water, _estuary, _river, _lit;
    private readonly FarmModels _farms = new();
    private readonly ShaderProgram _sceneCopy, _tonemap, _overlay, _fxaa;
    private readonly ShaderProgram[] _sceneShaders;

    private readonly uint _terrain0, _terrain1, _noise, _waveSlopeA, _waveSlopeB, _gridCoordinates, _detailSlope;
    private readonly Texture2D _gridTexture, _highlightTexture;
    private readonly Vector3[] _terrainTints;
    private readonly uint _emptyVao;
    private readonly HexMesh _unitMesh = new() { UseCellData = true, UseUv = true };

    private uint _cellData;
    private int _cellDataWidth, _cellDataHeight;
    private uint _resourceData; // resource view, same size and layout as _cellData

    private int _width, _height;
    private uint _sceneFbo, _sceneColor, _sceneDepth;
    private uint _copyFbo, _screenColor, _depthCopy;
    private uint _ldrFbo, _ldrColor; // the tonemapped frame, for FXAA

    public OverlayBatch Overlay { get; } = new();

    /// <summary>--benchmark only: GPU time per pass, in the order of <see cref="TimedPasses"/>.</summary>
    public GpuTimer Timer;

    /// <summary>
    /// Water quality profile, 0-2. Low (0) reflects the sky alone and drops the
    /// caustics, medium (1) marches the reflection in 12 coarser steps, high (2)
    /// in 20. Water pass with a coast in view on an integrated GPU: about 0.9,
    /// 1.3 and 1.6 ms (the screen-space march is the costly part).
    /// </summary>
    public int WaterQuality = 2;

    private float _seaSurfaceY;
    private uint _offshore;
    private int _offshoreVersion = -1;
    private Vector4 _offshoreRect;
    private uint _lakeField;
    private int _lakeVersion = -1;
    public static readonly string[] TimedPasses = { "terrain", "features", "roads", "copy", "water", "borders", "overlay", "tonemap", "fxaa", "ui" };
    public const int UiPass = 9;

    /// <summary>Anti-alias the tonemapped frame (fxaa.fs) before the UI goes on (<c>--off fxaa</c> skips it).</summary>
    public bool Fxaa = true;

    /// <summary>Sun shadows and baked ambient occlusion (<c>--off shadows</c> turns both off).</summary>
    public bool Shadows = true;
    private readonly ShadowBake _bakeMaps = new();

    /// <summary>Far ground fades towards the sky colour (tonemap.fs Haze; <c>--off haze</c>).</summary>
    public bool Haze = true;

    /// <summary>The terrain's detail relief and per-type roughness (terrain.fs; <c>--off detail</c>).</summary>
    public bool Detail = true;
    public int VisibleChunks { get; private set; }

    private void Pass(int pass)
    {
        if (Timer != null)
        {
            if (pass > 0)
            {
                Timer.End();
            }
            Timer.Begin(pass);
        }
    }

    /// <summary>Territory border half-width on screen, in pixels (the rim adds to it).</summary>
    public float BorderHalfWidthPixels = 2.5f;

    /// <summary>...and never thinner than this in world units, up close.</summary>
    public float BorderHalfWidthMin = 0.45f;

    public Renderer()
    {
        _terrain = new ShaderProgram("hex.vs", "terrain.fs");
        _road = new ShaderProgram("hex.vs", "road.fs");
        _water = new ShaderProgram("hex.vs", "water.fs", "water.glsl");
        _estuary = new ShaderProgram("hex.vs", "estuary.fs", "water.glsl");
        _river = new ShaderProgram("hex.vs", "river.fs", "water.glsl");
        _lit = new ShaderProgram("lit.vs", "lit.fs");
        _sceneCopy = new ShaderProgram("fullscreen.vs", "scenecopy.fs");
        _tonemap = new ShaderProgram("fullscreen.vs", "tonemap.fs");
        _fxaa = new ShaderProgram("fullscreen.vs", "fxaa.fs");
        _overlay = new ShaderProgram("overlay.vs", "overlay.fs");
        _sceneShaders = new[] { _terrain, _road, _water, _estuary, _river, _lit, _overlay };

        byte[][] shades = HexMetrics.BuildTerrainShadeData();
        _terrain0 = CreateTexture(shades[0], HexMetrics.TerrainTextureSize, HexMetrics.TerrainTextureSize, true, true);
        _terrain1 = CreateTexture(shades[1], HexMetrics.TerrainTextureSize, HexMetrics.TerrainTextureSize, true, true);
        byte[] noise = HexMetrics.BuildNoiseTextureData();
        _noise = CreateTexture(noise, HexMetrics.NoiseTextureSize, HexMetrics.NoiseTextureSize, true, true);
        (Half[] slopeA, Half[] slopeB) = HexMetrics.BuildWaveSlopeData(noise);
        _waveSlopeA = CreateTexture(slopeA, HexMetrics.NoiseTextureSize);
        _waveSlopeB = CreateTexture(slopeB, HexMetrics.NoiseTextureSize);
        _detailSlope = CreateDetailSlope(slopeB, HexMetrics.NoiseTextureSize);
        _gridCoordinates = CreateTexture(HexMetrics.BuildGridCoordinatesData(),
            HexMetrics.GridCoordinatesTextureSize, HexMetrics.GridCoordinatesTextureSize, false, true);
        _terrainTints = Array.ConvertAll(HexMetrics.TerrainTints, c => c.ToVector3());

        _gridTexture = Raylib.LoadTexture(Assets.Path("textures/grid.png"));
        Raylib.GenTextureMipmaps(ref _gridTexture);
        Raylib.SetTextureFilter(_gridTexture, TextureFilter.Trilinear);
        Raylib.SetTextureWrap(_gridTexture, TextureWrap.Repeat);
        _highlightTexture = Raylib.LoadTexture(Assets.Path("textures/highlight.png"));
        Raylib.SetTextureFilter(_highlightTexture, TextureFilter.Bilinear);
        Raylib.SetTextureWrap(_highlightTexture, TextureWrap.Clamp);

        _emptyVao = Rlgl.LoadVertexArray();

        _unitMesh.Clear();
        LitGeometry.AddBox(_unitMesh, new Vector3(0f, HexUnit.Size * 0.5f, 0f), new Vector3(HexUnit.Size),
            Vector3.UnitX, Vector3.UnitZ, UnitColor, 0.5f);
        _unitMesh.Apply();
    }

    private static uint CreateTexture(byte[] rgba, int width, int height, bool mipmaps, bool repeat)
    {
        fixed (byte* p = rgba)
        {
            return CreateTexture(p, PixelFormat.UncompressedR8G8B8A8, width, height, mipmaps, repeat);
        }
    }

    /// <summary>A square RGBA16F tile, mipmapped and repeating like the noise.</summary>
    private static uint CreateTexture(Half[] rgba, int size)
    {
        fixed (Half* p = rgba)
        {
            return CreateTexture(p, PixelFormat.UncompressedR16G16B16A16, size, size, true, true);
        }
    }

    /// <summary>
    /// The terrain's detail relief (terrain.fs DetailNormal): the fine noise slope of the
    /// water's ripple layer (slope B's BA) as two signed bytes, mipmapped but not
    /// anisotropic. Read from the RGBA16F original with 4x anisotropy, as the water does,
    /// it cost the terrain pass 1.45 ms over a screen of ground.
    /// </summary>
    private static uint CreateDetailSlope(Half[] slopeB, int size)
    {
        float max = 1e-6f;
        for (int i = 0; i < size * size; i++)
        {
            max = MathF.Max(max, MathF.Max(MathF.Abs((float)slopeB[i * 4 + 2]), MathF.Abs((float)slopeB[i * 4 + 3])));
        }
        var rgba = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            rgba[i * 4] = (byte)MathF.Round(127.5f + 127.5f * (float)slopeB[i * 4 + 2] / max);
            rgba[i * 4 + 1] = (byte)MathF.Round(127.5f + 127.5f * (float)slopeB[i * 4 + 3] / max);
            rgba[i * 4 + 2] = (byte)MathF.Round(max * 255f / 4f); // the scale, for the shader to undo (max < 4)
            rgba[i * 4 + 3] = 255;
        }
        uint id = CreateTexture(rgba, size, size, true, true);
        Rlgl.TextureParameters(id, AnisotropicFilter, 1);
        return id;
    }

    private static uint CreateTexture(void* data, PixelFormat format, int width, int height, bool mipmaps, bool repeat)
    {
        uint id = Rlgl.LoadTexture(data, width, height, format, 1);
        if (mipmaps)
        {
            int levels;
            Rlgl.GenTextureMipmaps(id, width, height, format, &levels);
            Rlgl.TextureParameters(id, GlMinFilter, GlLinearMipmapLinear);
            Rlgl.TextureParameters(id, GlMagFilter, GlLinear);
            Rlgl.TextureParameters(id, AnisotropicFilter, 4);
        }
        else
        {
            Rlgl.TextureParameters(id, GlMinFilter, GlNearest);
            Rlgl.TextureParameters(id, GlMagFilter, GlNearest);
        }
        int wrap = repeat ? GlRepeat : GlClampToEdge;
        Rlgl.TextureParameters(id, GlTextureWrapS, wrap);
        Rlgl.TextureParameters(id, GlTextureWrapT, wrap);
        return id;
    }

    private void EnsureTargets(int width, int height)
    {
        if (width == _width && height == _height && _sceneFbo != 0)
        {
            return;
        }
        ReleaseTargets();
        _width = width;
        _height = height;

        _sceneFbo = Rlgl.LoadFramebuffer();
        _sceneColor = Rlgl.LoadTexture(null, width, height, PixelFormat.UncompressedR16G16B16A16, 1);
        _sceneDepth = Rlgl.LoadTextureDepth(width, height, false);
        Rlgl.FramebufferAttach(_sceneFbo, _sceneColor, FramebufferAttachType.ColorChannel0, FramebufferAttachTextureType.Texture2D, 0);
        Rlgl.FramebufferAttach(_sceneFbo, _sceneDepth, FramebufferAttachType.Depth, FramebufferAttachTextureType.Texture2D, 0);
        if (!Rlgl.FramebufferComplete(_sceneFbo))
        {
            throw new InvalidOperationException("Scene framebuffer is incomplete.");
        }
        SetFilter(_sceneColor, GlLinear, GlLinear);
        SetFilter(_sceneDepth, GlNearest, GlNearest);

        _copyFbo = Rlgl.LoadFramebuffer();
        _screenColor = Rlgl.LoadTexture(null, width, height, PixelFormat.UncompressedR16G16B16A16, 1);
        _depthCopy = Rlgl.LoadTexture(null, width, height, PixelFormat.UncompressedR32, 1);
        Rlgl.FramebufferAttach(_copyFbo, _screenColor, FramebufferAttachType.ColorChannel0, FramebufferAttachTextureType.Texture2D, 0);
        Rlgl.FramebufferAttach(_copyFbo, _depthCopy, FramebufferAttachType.ColorChannel1, FramebufferAttachTextureType.Texture2D, 0);
        if (!Rlgl.FramebufferComplete(_copyFbo))
        {
            throw new InvalidOperationException("Scene-copy framebuffer is incomplete.");
        }
        SetFilter(_screenColor, GlLinear, GlLinear);
        SetFilter(_depthCopy, GlNearest, GlNearest);

        _ldrFbo = Rlgl.LoadFramebuffer();
        _ldrColor = Rlgl.LoadTexture(null, width, height, PixelFormat.UncompressedR8G8B8A8, 1);
        Rlgl.FramebufferAttach(_ldrFbo, _ldrColor, FramebufferAttachType.ColorChannel0, FramebufferAttachTextureType.Texture2D, 0);
        if (!Rlgl.FramebufferComplete(_ldrFbo))
        {
            throw new InvalidOperationException("Tonemap framebuffer is incomplete.");
        }
        SetFilter(_ldrColor, GlLinear, GlLinear);
    }

    private static void SetFilter(uint id, int min, int mag)
    {
        Rlgl.TextureParameters(id, GlMinFilter, min);
        Rlgl.TextureParameters(id, GlMagFilter, mag);
        Rlgl.TextureParameters(id, GlTextureWrapS, GlClampToEdge);
        Rlgl.TextureParameters(id, GlTextureWrapT, GlClampToEdge);
    }

    private void ReleaseTargets()
    {
        foreach (uint fbo in new[] { _sceneFbo, _copyFbo, _ldrFbo })
        {
            if (fbo != 0)
            {
                Rlgl.UnloadFramebuffer(fbo);
            }
        }
        foreach (uint tex in new[] { _sceneColor, _sceneDepth, _screenColor, _depthCopy, _ldrColor })
        {
            if (tex != 0)
            {
                Rlgl.UnloadTexture(tex);
            }
        }
        _sceneFbo = _copyFbo = _sceneColor = _sceneDepth = _screenColor = _depthCopy = _ldrFbo = _ldrColor = 0;
    }

    private void UploadCellData(HexCellShaderData data)
    {
        if (data.Width != _cellDataWidth || data.Height != _cellDataHeight || _cellData == 0)
        {
            if (_cellData != 0)
            {
                Rlgl.UnloadTexture(_cellData);
                Rlgl.UnloadTexture(_resourceData);
            }
            _cellDataWidth = data.Width;
            _cellDataHeight = data.Height;
            _cellData = LoadCellTexture(data.Data, data.Width, data.Height);
            _resourceData = LoadCellTexture(data.ResourceData, data.Width, data.Height);
            data.Dirty = false;
            data.ResourceDirty = false;
        }
        else if (data.Dirty)
        {
            fixed (byte* p = data.Data)
            {
                Rlgl.UpdateTexture(_cellData, 0, 0, data.Width, data.Height, PixelFormat.UncompressedR8G8B8A8, p);
            }
            data.Dirty = false;
        }
        if (data.ResourceDirty)
        {
            fixed (byte* p = data.ResourceData)
            {
                Rlgl.UpdateTexture(_resourceData, 0, 0, data.Width, data.Height, PixelFormat.UncompressedR8G8B8A8, p);
            }
            data.ResourceDirty = false;
        }
    }

    private static uint LoadCellTexture(byte[] pixels, int width, int height)
    {
        uint tex;
        fixed (byte* p = pixels)
        {
            tex = Rlgl.LoadTexture(p, width, height, PixelFormat.UncompressedR8G8B8A8, 1);
        }
        Rlgl.TextureParameters(tex, GlMinFilter, GlNearest);
        Rlgl.TextureParameters(tex, GlMagFilter, GlNearest);
        // Repeat in U so lookups by world position wrap with the map.
        Rlgl.TextureParameters(tex, GlTextureWrapS, GlRepeat);
        Rlgl.TextureParameters(tex, GlTextureWrapT, GlClampToEdge);
        return tex;
    }

    /// <summary>Render the map into the window. Call between BeginDrawing and the 2D UI.</summary>
    public void Render(HexGrid grid, HexMapCamera camera, float time, Economy economy = null)
    {
        _farms.Update(grid, economy);
        _seaSurfaceY = grid.SeaSurfaceY;
        UploadOffshore(grid);
        UploadLakeField();
        int width = Raylib.GetRenderWidth(), height = Raylib.GetRenderHeight();
        if (width <= 0 || height <= 0)
        {
            return;
        }
        Rlgl.DrawRenderBatchActive();
        if (Shadows)
        {
            _bakeMaps.Update(grid, LightDirection, _farms);
        }
        EnsureTargets(width, height);
        UploadCellData(grid.CellShaderData);

        Matrix4x4 view = camera.View, proj = camera.Projection;
        Matrix4x4 viewProj = Raymath.MatrixMultiply(view, proj);
        Matrix4x4 invView = Raymath.MatrixInvert(view), invProj = Raymath.MatrixInvert(proj);
        var cellTexel = new Vector4(1f / _cellDataWidth, 1f / _cellDataHeight, _cellDataWidth, _cellDataHeight);
        foreach (ShaderProgram s in _sceneShaders)
        {
            s.Use();
            s.Set("u_view", view);
            s.Set("u_proj", proj);
            s.Set("u_viewProj", viewProj);
            s.Set("u_invView", invView);
            s.Set("u_invProj", invProj);
            s.Set("u_cameraPos", camera.EyePosition);
            s.Set("u_time", time);
            s.Set("u_lightDir", LightDirection);
            s.Set("u_lightColor", LightColor);
            s.Set("u_ambient", Ambient);
            s.Set("u_background", Background);
            s.Set("u_cellDataTexel", cellTexel);
            s.Set("u_editMode", HexGridChunk.EditMode ? 1 : 0);
            s.Set("u_screenSize", new Vector2(width, height));
            s.Set("u_resourceMode", grid.CellShaderData.ResourceView || grid.CellShaderData.PoliticalView ? 1 : 0);
        }

        var visible = new List<HexGridChunk>();
        float chunkProjection = HexMetrics.ChunkSizeX * HexMetrics.InnerDiameter * height * 0.5f * proj.M22;
        foreach (HexGridChunk chunk in grid.Chunks)
        {
            if (IsVisible(chunk, camera, out float depth))
            {
                chunk.SelectTerrainLod(chunkProjection / MathF.Max(depth, camera.Near));
                visible.Add(chunk);
            }
        }

        VisibleChunks = visible.Count;

        // --- 1. Opaque ---------------------------------------------------------
        Pass(0);
        Rlgl.EnableFramebuffer(_sceneFbo);
        Rlgl.Viewport(0, 0, width, height);
        Color bg = new ColorF(Background.X, Background.Y, Background.Z).ToRaylib();
        Rlgl.ClearColor(bg.R, bg.G, bg.B, 255);
        Rlgl.ClearScreenBuffers();
        Rlgl.EnableDepthTest();
        Rlgl.EnableDepthMask();
        Rlgl.DisableColorBlend();
        Rlgl.DisableBackfaceCulling();

        _terrain.Use();
        _terrain.Texture("u_cellData", _cellData);
        _terrain.Texture("u_resourceData", _resourceData);
        _terrain.Texture("u_terrain0", _terrain0);
        _terrain.Texture("u_terrain1", _terrain1);
        _terrain.Texture("u_gridTex", _gridTexture.Id);
        _terrain.Texture("u_detailSlope", _detailSlope);
        _terrain.Texture("u_noise", _noise);
        _terrain.Set("u_detailOn", Detail ? 1 : 0);
        _terrain.Set("u_terrainTints", _terrainTints);
        _terrain.Set("u_showGrid", HexGridChunk.ShowGrid ? 1 : 0);
        _terrain.Set("u_normalOffset", 0f);
        _bakeMaps.Bind(_terrain, Shadows);
        foreach (HexGridChunk chunk in visible)
        {
            _terrain.Set("u_offset", new Vector3(chunk.OffsetX, 0f, 0f));
            chunk.Terrain.Draw(chunk.FarTerrain);
        }

        Pass(1);
        _lit.Use();
        _lit.Texture("u_cellData", _cellData);
        _lit.Texture("u_gridCoordinates", _gridCoordinates);
        _lit.Set("u_model", Matrix4x4.Identity);
        _lit.Set("u_buildRise", 0f);
        _lit.Set("u_fog", 1);
        _bakeMaps.Bind(_lit, Shadows);
        foreach (HexGridChunk chunk in visible)
        {
            _lit.Set("u_offset", new Vector3(chunk.OffsetX, 0f, 0f));
            chunk.Features.Mesh.Draw();
        }
        _farms.Draw(grid, _lit, true);
        Rlgl.EnableBackfaceCulling();
        _lit.Set("u_fog", 0);
        _lit.Set("u_offset", Vector3.Zero);
        grid.Border.Mesh.Draw();
        foreach (HexUnit unit in grid.Units)
        {
            Vector3 p = unit.Position + new Vector3(grid.GetColumnOffset(unit.ColumnIndex), 0f, 0f);
            _lit.Set("u_model", Raymath.MatrixMultiply(
                Raymath.MatrixRotateY(Mathf.DegToRad(unit.Yaw)), Raymath.MatrixTranslate(p.X, p.Y, p.Z)));
            _unitMesh.Draw();
        }
        Rlgl.DisableBackfaceCulling();

        Pass(2);
        Rlgl.EnableColorBlend();
        Rlgl.SetBlendMode(BlendMode.Alpha);
        Rlgl.DisableDepthMask();
        _road.Use();
        _road.Texture("u_cellData", _cellData);
        _road.Texture("u_noise", _noise);
        _bakeMaps.Bind(_road, Shadows);
        // Nudged up along the normal so the decal never z-fights the ground.
        _road.Set("u_normalOffset", 0.06f);
        foreach (HexGridChunk chunk in visible)
        {
            _road.Set("u_offset", new Vector3(chunk.OffsetX, 0f, 0f));
            chunk.Roads.Draw();
        }

        // --- 2. Snapshot for the water (only the water reads it) ------------------
        Pass(3);
        bool water = visible.Exists(c => c.Water.VertexCount + c.WaterShore.VertexCount + c.Estuaries.VertexCount + c.Rivers.VertexCount > 0);
        if (water)
        {
            Rlgl.DisableColorBlend();
            Rlgl.DisableDepthTest();
            Rlgl.EnableFramebuffer(_copyFbo);
            Rlgl.ActiveDrawBuffers(2);
            Rlgl.Viewport(0, 0, width, height);
            _sceneCopy.Use();
            _sceneCopy.Texture("u_color", _sceneColor);
            _sceneCopy.Texture("u_depth", _sceneDepth);
            DrawFullscreen();
        }

        // --- 3. Water ---------------------------------------------------------------
        Pass(4);
        Rlgl.EnableFramebuffer(_sceneFbo);
        Rlgl.Viewport(0, 0, width, height);
        Rlgl.EnableDepthTest();
        Rlgl.DisableDepthMask();
        Rlgl.EnableColorBlend();
        Rlgl.SetBlendMode(BlendMode.Alpha);
        if (water)
        {
            DrawWater(_water, visible, c => c.Water);
            DrawWater(_water, visible, c => c.WaterShore);
            DrawWater(_estuary, visible, c => c.Estuaries);
            DrawWater(_river, visible, c => c.Rivers);
        }

        // Territory borders: depth-tested so hills in front hide them, and after
        // the water so its surface doesn't wash out a border on the shore.
        Pass(5);
        _overlay.Use();
        _overlay.Set("u_textured", 0);
        _overlay.Set("u_widePixels", BorderHalfWidthPixels);
        _overlay.Set("u_wideMinWorld", BorderHalfWidthMin);
        foreach (HexGridChunk chunk in visible)
        {
            _overlay.Set("u_offset", new Vector3(chunk.OffsetX, 0f, 0f));
            chunk.Decals.DrawFlat();
        }

        _overlay.Set("u_widePixels", 0f);

        // --- 4. Overlays ------------------------------------------------------------
        Pass(6);
        Rlgl.DisableDepthTest();
        BuildHighlights(grid);
        _overlay.Use();
        _overlay.Texture("u_texture", _highlightTexture.Id);
        _overlay.Set("u_offset", Vector3.Zero);
        _overlay.Set("u_textured", 0);
        Overlay.DrawFlat();
        _overlay.Set("u_textured", 1);
        Overlay.DrawTextured();
        Overlay.Clear();

        // --- 5. Tonemap to the window -----------------------------------------------
        Pass(7);
        if (Fxaa)
        {
            Rlgl.EnableFramebuffer(_ldrFbo);
        }
        else
        {
            Rlgl.DisableFramebuffer();
        }
        Rlgl.Viewport(0, 0, width, height);
        Rlgl.DisableColorBlend();
        _tonemap.Use();
        _tonemap.Texture("u_hdr", _sceneColor);
        _tonemap.Texture("u_depth", _sceneDepth);
        _tonemap.Set("u_invProjHaze", invProj);
        _tonemap.Set("u_hazeColor", Background);
        _tonemap.Set("u_hazeOn", Haze ? 1 : 0);
        DrawFullscreen();

        // --- 6. FXAA to the window ----------------------------------------------------
        Pass(8);
        if (Fxaa)
        {
            Rlgl.DisableFramebuffer();
            _fxaa.Use();
            _fxaa.Texture("u_ldr", _ldrColor);
            _fxaa.Set("u_texel", new Vector2(1f / width, 1f / height));
            DrawFullscreen();
        }

        // Hand raylib back the state its 2D batch expects.
        Rlgl.ActiveTextureSlot(0);
        Rlgl.DisableShader();
        Rlgl.EnableColorBlend();
        Rlgl.SetBlendMode(BlendMode.Alpha);
        Rlgl.EnableDepthMask();
        Rlgl.EnableBackfaceCulling();
        Timer?.End();
    }

    /// <summary>Re-upload the grid's distance-from-land field after it was rebuilt.</summary>
    private void UploadOffshore(HexGrid grid)
    {
        if (grid.OffshoreVersion == _offshoreVersion || grid.OffshoreData.Length == 0)
        {
            return;
        }
        _offshoreVersion = grid.OffshoreVersion;
        if (_offshore != 0)
        {
            Rlgl.UnloadTexture(_offshore);
        }
        fixed (Half* p = grid.OffshoreData)
        {
            _offshore = Rlgl.LoadTexture(p, grid.OffshoreWidth, grid.OffshoreHeight, PixelFormat.UncompressedR16, 1);
        }
        Rlgl.TextureParameters(_offshore, GlMinFilter, GlLinear);
        Rlgl.TextureParameters(_offshore, GlMagFilter, GlLinear);
        Rlgl.TextureParameters(_offshore, GlTextureWrapS, grid.Wrapping ? GlRepeat : GlClampToEdge);
        Rlgl.TextureParameters(_offshore, GlTextureWrapT, GlClampToEdge);
        _offshoreRect = grid.OffshoreRect;
    }

    /// <summary>Re-upload the shoreline distance field after it was rebuilt.</summary>
    private void UploadLakeField()
    {
        if (LakeShapes.Version == _lakeVersion || LakeShapes.GpuData.Length == 0)
        {
            return;
        }
        _lakeVersion = LakeShapes.Version;
        if (_lakeField != 0)
        {
            Rlgl.UnloadTexture(_lakeField);
        }
        fixed (Half* p = LakeShapes.GpuData)
        {
            _lakeField = Rlgl.LoadTexture(p, LakeShapes.Width, LakeShapes.Height, PixelFormat.UncompressedR16, 1);
        }
        Rlgl.TextureParameters(_lakeField, GlMinFilter, GlLinear);
        Rlgl.TextureParameters(_lakeField, GlMagFilter, GlLinear);
        Rlgl.TextureParameters(_lakeField, GlTextureWrapS, HexMetrics.Wrapping ? GlRepeat : GlClampToEdge);
        Rlgl.TextureParameters(_lakeField, GlTextureWrapT, GlClampToEdge);
    }

    private void DrawWater(ShaderProgram program, List<HexGridChunk> chunks, Func<HexGridChunk, HexMesh> mesh)
    {
        program.Use();
        _bakeMaps.Bind(program, Shadows);
        program.Texture("u_cellData", _cellData);
        program.Texture("u_resourceData", _resourceData);
        program.Texture("u_noise", _noise);
        program.Texture("u_waveSlopeA", _waveSlopeA);
        program.Texture("u_waveSlopeB", _waveSlopeB);
        program.Texture("u_sceneColor", _screenColor);
        program.Texture("u_sceneDepth", _depthCopy);
        program.Set("u_normalOffset", 0f);
        program.Set("u_waterQuality", WaterQuality);
        program.Set("u_seaSurfaceY", _seaSurfaceY);
        program.Texture("u_offshore", _offshore);
        program.Set("u_offshoreRect", _offshoreRect);
        program.Texture("u_lakeField", _lakeField);
        program.Set("u_lakeRect", LakeShapes.Rect);
        foreach (HexGridChunk chunk in chunks)
        {
            program.Set("u_offset", new Vector3(chunk.OffsetX, 0f, 0f));
            mesh(chunk).Draw();
        }
    }

    private void DrawFullscreen()
    {
        Rlgl.EnableVertexArray(_emptyVao);
        Rlgl.DrawVertexArray(0, 3);
        Rlgl.DisableVertexArray();
    }

    /// <summary>Path highlights: the highlight ring texture, flat on each marked cell.</summary>
    private void BuildHighlights(HexGrid grid)
    {
        // Sized as the original 256-pixel sprite at 0.05 units per pixel.
        const float half = 256f * 0.05f * 0.5f;
        foreach (HexGridChunk chunk in grid.Chunks)
        {
            foreach (HexCell cell in chunk.Cells)
            {
                if (cell?.Highlight is ColorF color)
                {
                    Vector3 c = cell.Position + new Vector3(chunk.OffsetX, 0.2f, 0f);
                    Overlay.AddTexturedQuad(
                        c + new Vector3(-half, 0f, -half), c + new Vector3(half, 0f, -half),
                        c + new Vector3(-half, 0f, half), c + new Vector3(half, 0f, half), color);
                }
            }
        }
    }

    /// <summary>Cull a chunk whose bounds sit wholly outside the view frustum.</summary>
    private static bool IsVisible(HexGridChunk chunk, HexMapCamera camera, out float depth)
    {
        HexMesh t = chunk.Terrain;
        if (t.VertexCount == 0)
        {
            depth = 0f;
            return true; // not triangulated yet; let the draw sort it out
        }
        Vector3 min = t.BoundsMin, max = t.BoundsMax;
        // Features and water can stand above the ground mesh.
        max.Y += 12f;
        min.Y = MathF.Min(min.Y, -2f);
        Vector3 center = (min + max) * 0.5f + new Vector3(chunk.OffsetX, 0f, 0f);
        float radius = (max - min).Length() * 0.5f;

        Vector3 v = Raymath.Vector3Transform(center, camera.View);
        depth = -v.Z;
        if (depth < -radius || depth > camera.Far + radius)
        {
            return false;
        }
        float halfV = Mathf.DegToRad(camera.FieldOfView * 0.5f);
        float aspect = (float)Raylib.GetScreenWidth() / Math.Max(1, Raylib.GetScreenHeight());
        float halfH = MathF.Atan(MathF.Tan(halfV) * aspect);
        // Signed distance from each side plane of the frustum.
        if (MathF.Abs(v.Y) * MathF.Cos(halfV) - depth * MathF.Sin(halfV) > radius)
        {
            return false;
        }
        if (MathF.Abs(v.X) * MathF.Cos(halfH) - depth * MathF.Sin(halfH) > radius)
        {
            return false;
        }
        return true;
    }

    public void Dispose()
    {
        _farms.Dispose();
        ReleaseTargets();
        _bakeMaps.Dispose();
        foreach (uint tex in new[] { _terrain0, _terrain1, _noise, _waveSlopeA, _waveSlopeB, _gridCoordinates, _detailSlope, _cellData, _resourceData, _offshore, _lakeField })
        {
            if (tex != 0)
            {
                Rlgl.UnloadTexture(tex);
            }
        }
        Raylib.UnloadTexture(_gridTexture);
        Raylib.UnloadTexture(_highlightTexture);
        Rlgl.UnloadVertexArray(_emptyVao);
        _unitMesh.Release();
        Overlay.Release();
    }
}
