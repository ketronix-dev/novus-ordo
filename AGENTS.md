# AGENTS.md

Hex-map strategy prototype in C# 14 / .NET 10 on **Raylib-cs 8.1.0**
(raylib 6).

**Setting: a post-apocalyptic game.** Survivors rebuild on the ruins of a
modern world, so buildings, props and UI art should look like modern
technology salvaged and cobbled together by hand (mismatched panels,
rust, patches, things slightly off true), not historical or pristine. No game engine: the app owns its loop, its renderer (custom VAOs and
framebuffers through `Rlgl`), and an immediate-mode UI drawn with raylib 2D.

It began as a port of Catlike Coding's Unity "Hex Map" tutorial (27 stages).
On top of that sit custom worldgen (mountain ranges, biomes), reworked water
shaders and mesh-integrity fixes; the tutorial won't explain those. The
tutorial reference material (PDF + HTML per stage) is in `hexmap/`, which git
ignores but is present locally. Read it only if you touch core hex-grid math
such as triangulation or terracing.

## Build / run

```sh
dotnet build
dotnet run                                 # fly-around camera over the startup map
dotnet run -- --edit                       # editor panel, painting, units, fog of war
dotnet run -- --seed 1234 --size 80x60     # specific generated map (size: multiples of 5, at least 15x15)
dotnet run -- --wrap                       # wrapping map
dotnet run -- --check [--seed N] [--wrap] [--max-open N --max-facedown N]  # headless mesh check, exit 1 if worse
dotnet run -- --shot shots/a.png --frames 60 --zoom 0.5   # render N frames, save PNG, quit
dotnet run -- --shot shots/b.png --focus 27,16 --zoom 0.85 # centred on a cell (offset column,row)
dotnet run -- --uncapped                   # no 60 FPS cap
dotnet run -- --water low                  # low: sky reflection, no caustics; medium: shorter reflection march (default high)
dotnet run -- --benchmark [--seed N --size WxH]   # fixed views, uncapped, 1280x720: print frame and GPU-pass times
dotnet run -- --off fxaa,shadows,haze,detail  # turn effects off (comma list), to see or time what each costs
dotnet run -- --graphics low               # preset: low = --water low --off fxaa,shadows,haze,detail; medium = --water medium --off haze; high (default) = all
```

`--benchmark` renders four views (the start view, zoomed all the way out,
open sea, mountains), 60 warm-up and 300 measured frames each, and prints
FPS, frame time (mean, P95, P99), the CPU's share, draws, triangles and
visible chunks, the CPU's milliseconds per section of the frame (update and
picking, render, world labels, UI, final flush), then GPU milliseconds per render pass from timer queries
(`Render/GpuTimer`), and at the end the working set, managed heap and the
terrain's CPU collision geometry. On Linux with amdgpu it also prints the
process's requested and resident VRAM and GTT (GPU-accessible system memory)
from `/proc/self/fdinfo`, once per DRM client. These are snapshots, not
peaks; requested and resident are two views of the same allocations.
Meshes upload on first draw and drop
their CPU vertex arrays then, so chunks never seen still hold theirs. Run it before and after a performance change.

To verify a visual change, use `--shot` and look at the PNG. A shot is
deterministic: animation runs on the frame count, not the clock, and the
pointer is ignored (no hover outline), so two runs of one command give the
same pixels and `magick compare -metric AE` between before and after counts
only real changes. On the default map, `--focus 27,16` frames a river mouth
into the sea, `--focus 61,7` a lake with one, `--edit --focus 61,8 --zoom 1`
two sharp river turns, `--edit --focus 56,14 --zoom 1`
the surf and caustics on a cape, and `--edit --focus 66,13 --zoom 0.88`
a swamp. `shots/` is
git-ignored. `--shot` opens a real window, so it needs a display. Frames are
capped at 60 FPS (`SetTargetFPS`), with vsync off.

Shaders and other `assets/` are copied into `bin/` by the build. After editing
a shader, run `dotnet build` (or a plain `dotnet run`) before
`dotnet run --no-build`, or you will be looking at the old shader.

### Controls

The default is fly mode: the game HUD (`Ui/Hud`) over the whole map revealed,
no editing. Left click (without dragging) selects a hex to build on; the
camera starts over the player's (faction 1, blue) capital. The game opens
borderless full screen (except with `--shot`), F11 toggles a window: under
xwayland-satellite a desktop maximize never resizes the X window, so a
1280x720 one was stretched and a monitor-sized one cut off under the bar. It
is a temporary default while the editor and game rules are not in use; `--edit`
restores everything below.

- F11: borderless full screen or window.
- WASD or arrows, or the pointer at a window edge: pan.
- Q / E: rotate.
- Mouse wheel: zoom, toward the cursor.
- Drag to pan: left button in fly mode, middle button with `--edit`.
- Tab: show or hide the editor panel.
- Edit mode on: left-click paints with the panel's settings.
- Edit mode off:
  - left-click selects a unit;
  - hovering shows a path;
  - right-click moves the unit.
- U: spawn a unit. Shift+U: remove it.

Maps are saved to `LocalApplicationData/NovusOrdo/maps/*.map` (on Linux that
is `~/.local/share/NovusOrdo/maps`).

## The working tree may hold someone else's uncommitted changes

Do not run `git add -A` or `git commit -am`. Before committing, `git diff` each
file. If your hunks sit next to unrelated ones, stage only yours with
`git add -p` (or `git apply --cached`). Confirm with `git diff --cached` that
nothing else is staged.

## Commit style

Use Conventional Commits: `feat(scope): ...`, `fix(scope): ...`,
`refactor(scope): ...`, `tune(scope): ...`.

Bodies are unusually detailed here by convention. Explain the root cause, not
just the change. For a behavioural tune, include before/after numbers. `git
log` on `src/HexMapGenerator.cs` shows the pattern.

## Code map

`src/`:

- `Program.cs`: CLI options, window, main loop (input, picking, update,
  render, UI).
- `HexMetrics.cs`: every geometry, noise and hash constant, plus the
  procedural textures (terrain shading, noise, grid coordinates). Start here
  to find a magic number.
- `HexGrid.cs`: map lifecycle (`CreateMap`, chunks, save/load), pathfinding,
  visibility, CPU ray picking (`Raycast`), wrapping column offsets, and the
  mountain height field.
- `HexGridChunk.cs`: **all mesh triangulation**. Covers terrain, terraces,
  rivers, roads, water, shore, estuary and walls. It owns six `HexMesh`
  layers per chunk. `HexMetrics.RiverReach` gives both halves of a through
  channel the same centre and tangent. Sample the bed, water and territory
  line along it. The water ends under the bank at V2 and V4. Never copy
  the lowered corner of a tight bend to the far edge of a connection:
  its intermediate points must match the neighbour's own fan.
- `HexMesh.cs`: CPU mesh builder plus upload. The vertex layout is 16
  interleaved floats: position, normal, cell indices, cell weights, uv, uv2.
  Winding is flipped at `Apply` so that GL front faces are CCW. `Apply`
  also welds bit-identical vertex records (about 3.9x fewer vertices) and
  draws through a 16-bit index buffer. The terrain (`CompactVertices`)
  uploads 32 bytes a vertex instead: 10-bit packed normal, integer cell
  indices, 8-bit weights with wet-bank mask in the fourth byte, no uvs;
  the CPU copy keeps the float layout. Terrain is vertex-bound, so this
  matters more than any fragment-side saving.
  - Smooth normals are pooled per position, then averaged over two passes of
    neighbours. Points on a chunk's open boundary are left out of the
    averaging. Instead, `HexGrid.StitchTerrainSeams` sums every chunk's
    share at those points and writes one normal back, so chunk borders don't
    show as shading lines.
  - The terrain layer then splits edges whose end normals turn by more than
    about 7 degrees, twice (`CurveSubdivisions`). The new vertex is lifted
    onto the endpoints' tangent planes (Phong tessellation, Y only), which
    rounds slope tops and feet, hex corners and summits. On the old 40x30
    default map this took the terrain from 523k to 806k triangles; the
    current 105x75 default has about 4.8M. Triangulating it takes ~4 s:
    `HexGrid.Update` runs dirty chunks in parallel (24 s on one thread).
    Keep triangulation free of shared writes: a chunk reads cells and the
    shared noise, hash grid and mountain field, and writes only its own
    meshes; `ListPool` is per thread. It stays watertight
    because of four rules:
    - only edges two triangles of the same mesh share are split, never
      chunk-border edges;
    - zero-area slivers don't count towards "shared";
    - every copy of a point starts from one canonical position, so both
      sides of an edge compute the same bits;
    - each edge is split or not as a whole, so no T-junctions form.
  - Terrain LOD: `Split` tracks the original corners so the unsplit triangles
    can use the same welded vertices and stitched normals. `Upload` appends
    their indices to the same element buffer. `HexGridChunk.SelectTerrainLod`
    switches to that range below 200 px of projected chunk width and back
    at 240 px. Only the terrain pass switches; collision, ground probes and
    shadow baking always use full detail. Zooming never dirties the mesh.
  - After copying collision indices, `Apply` reorders both terrain draw
    lists for the GPU vertex cache on the chunk workers. The native
    meshoptimizer library ships with `Alimer.Bindings.MeshOptimizer` via
    NuGet. Keep this out of the single-threaded first draw.
- `HexMapGenerator.cs`: procedural worldgen. Covers elevation, biomes,
  rivers, and mountain ranges (`CreateMountainRanges`, `PaintRidge`,
  `BuildMountainSectors`), plus small swamp pools (`CreateSwamps`, on its
  own random stream). After `NormalizeSeabed`, flood wet grassland only
  where all six banks are at plain level, clear of peaks and open water.
  `HexGrid.FitSwampsToBanks` raises the bed and water together before
  triangulation, once per connected pool, using the lowest sampled bank.
  Flooded mud (terrain 2) is `HexCell.IsSwamp`: peat, no fish. Dry mud in
  old saves stays dry.
- `LakeShapes.cs`: lake shorelines that ignore the hex grid. Lakes stay
  per-cell water in the data (`HexCell.IsLake`, set on every
  `HexGrid.Update`: same-level non-swamp water that never reaches the rim);
  only the drawing follows a world-space signed-distance field (texel
  InnerDiameter/16), built before triangulation: discs on the lake cells
  joined by bands, bent by two scales of noise, with a channel to each river
  mouth. `HexMesh.Place` and `Midpoint` pass ground meshes through
  `LakeShapes.Apply` (a pure function of position): inside the outline the
  ground sinks under the surface, outside it slopes up to the bank, fading
  out between 4 and 10 units above the surface so mountains keep their
  shape. Keep its height gradient below ~3 per unit or `--check` finds
  cracks (copies of one vertex differ by ~3e-4 in X/Z). A lake's water is one
  flat lattice (`AddSurface`, InnerDiameter/8 squares) instead of the hex
  water, shore and estuary meshes; `LakeShore()` in `water.glsl` clips it to
  the outline per pixel, and `river.fs` hides the stretch of a river under a
  lake. Territory borders run over the water (`HexGrid.GroundHeight`), and
  no props stand within 2.5 units of the outline. The generator's
  `GrowLakes` makes every lake 3-4 cells and lowers its banks to the water
  level. Swamp pools get the same disc outline but keep their hex water
  and shore meshes (`IsLake` stays false; they carry the mud shading); the
  shore mesh reaches 0.2 of the land cell's corner for every water cell, and
  `ShoreBand()` clips swamps to the field like lakes and sea.
- `HexTerritory.cs`: faction territory. Each cell has an `Owner` (0 means no
  one, at most `MaxFactions`). The generator's `CreateTerritories` founds 3
  capitals on a default-size map, scaled with area: a house (special feature
  `HexCell.CapitalSpecialIndex`, drawn by `HexFeatureManager.AddHouse`) on
  dry, river-free land away from the rim, with no mountain within
  `CapitalMountainClearance` (2) steps, bare or holding only building
  resources, which the capital clears. Every cell within `CapitalRadius`
  (2) steps of a capital, water included, becomes its faction's. A river flowing through a
  cell splits it into two banks (`HexTerritory.OwnerAt`, per half-edge), each
  taking its neighbours' owner when they agree, so borders can follow rivers.
  Each chunk keeps a
  dashed border line along the hex boundary between different owners. It is
  drawn as a centre line whose width the overlay shader sets from the
  camera distance (a few pixels, with a dark rim), so it reads at any zoom. It
  is draped on the finished terrain via `HexGrid.GroundHeight`, which uses
  `HexMesh`'s per-chunk triangle buckets, and rebuilt only when an owner or
  the terrain under it changes. Map format 6 stores the owner.
- `HexResources.cs`: the 30 natural resources (rules, rarity, deposit size,
  colour). A cell can hold any number of kinds, each with its own amount
  (`GetResource`/`SetResource`), so a common kind never displaces a rarer one,
  and the hexes of one deposit are never pooled.
  `HexMapGenerator.CreateResources` places them on its own random stream:
  - zone kinds (`Everywhere`: fish, game, wood, stone, clay, peat) cover
    every cell that fits, with amounts from smooth noise; with `Coverage`
    below 1 only the noise's richest patches (fish in a quarter of the
    water, game in about a third of the forest);
  - `Produced` kinds (grain, cattle, wine, fur, spices, rubber) stay in the
    table but are never placed: people will make them on farms, plantations
    and in workshops;
  - wood is every land cell with trees, its amount following `PlantLevel`;
  - the rest are separate seeded deposits.

  Nothing marks resources in the normal view. The HUD's minimap mode
  buttons (`Ui/Hud`; `Ui/ViewModeBar` with `--edit`) switch to the resource view, with checkboxes per resource, per category
  and for all of them. For the checked
  kinds, `HexCellShaderData` fills a second per-cell texture (colour plus
  strength; the rarest wins where several share a cell). `ResourceView` in
  `common.glsl` (terrain and water shaders) tints those zones over a muted
  map, stronger where there is more. `ResourceZoneLabels` writes the
  resource names over those zones (one per small zone, one per 10x10-cell
  block of a big one, overlapping labels dropped). Map format 8 stores a count and (kind, amount) pairs (format 9 adds the
  hill flag in the walled byte);
  format 7's single resource still loads.
- `HexFeatureManager.cs`, `LitGeometry.cs`, `HexMapBorder.cs`: props, walls
  and the map frame. They are built from lit boxes; albedo goes in the weights
  slot and roughness in uv.x. Hexes with horses or cotton get brown or white
  cubes on spots no other feature took, more of them the richer the hex.
- `HexMapEditor.cs`, `HexGameUI.cs`, `HexMapCamera.cs`, `HexUnit.cs`: input
  handling and game state.
- `HexCellTooltip.cs`, `HexCellOutline.cs`, `FpsCounter.cs`: hover info and
  overlays.
- `Economy.cs`: fly-mode game state, no drawing. A real-time clock (pause,
  five speeds, from 1 March 1820), money, a stock keyed by
  `HexResources.Types` index, 12 building kinds, the construction queue and
  fading notices. The player is faction 1 (blue, as in the mockup; every map has it); a building needs a hex of its
  territory (and a resource or grassland for most kinds). Costs and yields
  are placeholders from the UI mockup; none of it is saved with the map.
- `Render/FarmModels.cs`: completed economy farms use the Blender asset in
  `assets/models/` (`blender -b --python assets/models/create_farm.py`
  regenerates the blend, GLB, preview and per-part JSON). A hex is
  kilometres across, so the farm is a strategy-game tile: a patchwork of
  crop fields over the whole hex (patchy rows of wheat, barley, greens,
  sprouts, furrows; an orchard, a pasture with sheep, polytunnels, fields
  gone to scrub), a miniature post-apocalyptic farmstead (shipping
  container house with a lean-to, quonset hangar, solar panels, a wind
  turbine on a lattice mast, raised water tank, dead tractor, scrap fence)
  and a track to the hex edge. Each part's `group` is `ground` (every vertex follows the
  terrain), `prop` (rigid, on the ground under its origin) or a building
  name: all of a building's parts stand level on the highest ground under
  its footprint, and foundations extend down.
  Construction reveals four cached stages as queue progress advances; only
  finished farms enter the static shadow bake. Farm placement rejects water,
  rivers, roads and slopes over 4 units; the mesh
  rebuilds when terrain changes and contributes to the baked shadows. Run
  `dotnet run --project tools/FarmCheck` with a display to check construction,
  a slope, the wrapping seam, terrain edits and reset.
- `Render/`:
  - `Renderer` runs the frame pipeline.
  - `ShaderProgram` loads GLSL and handles uniforms.
  - `ShadowBake` bakes the sun shadow and occlusion height maps (see the
    end of "Frame pipeline").
  - `OverlayBatch` holds overlay triangles: the per-frame ones, and each
    chunk's decals. Its GPU copy is re-uploaded only after the triangles
    change.
- `Ui/`:
  - `Ui` is the immediate-mode widget kit. UI code works in UI units: draw
    it between `Ui.Begin()` and `Ui.End()`, which zoom by `Ui.Scale` (1.4,
    more on windows taller than 1080 px). Use `Ui.Width`/`Ui.Height`,
    `Ui.Mouse` and `Ui.BeginScissor` rather than raylib's pixel versions.
  - `EditorPanel`, `NewMapMenu`, `SaveLoadMenu` and `ViewModeBar` (the
    normal / resource view switch at the top, with resource checkboxes) are built on it;
    `--edit` uses them.
  - `Hud` is the fly-mode interface, a 1:1 port of the claude.ai UI mockup:
    its numbers are the mockup's CSS pixels, and in fly mode `Ui.DesignScale`
    makes one UI unit one CSS pixel (one screen pixel at 100% DPI, as the
    browser shows the mockup; smaller below 760 px of height). raylib sizes
    fonts by line height (hhea ascent - descent) where CSS uses the em, so
    `Hud` multiplies CSS sizes by 1.362 (Noto Sans) or 1.211 (Cormorant SC),
    and adds half an atlas pixel of tracking because raylib truncates glyph
    advances. It has a top bar (flag, stock, money, day/night
    clock dial with speed gems), the Construction / Diplomacy / Research
    bubbles and their window, the queue and notices, the hex card, the
    minimap with the terrain / resources / political modes
    (`HexCellShaderData.SetView`; political reuses the resource texture,
    tinted by owner) and building badges over the map. It draws its own
    bronze widgets and claims their area with `Ui.Block`. Its boxes,
    borders, discs, rings and shadows go through `assets/shaders/ui_box.fs`
    (a signed-distance rounded box: anti-aliased like the browser, Gaussian
    `box-shadow`): one draw of a static unit quad each, its parameters in
    one uniform array, outside raylib's batch (through it, every box flushed
    and re-uploaded the batch). The app runs on a render batch of its own
    (created on the first box), so a box flushes raylib only when something
    is queued under it; headings use
    `fonts/CormorantSC-Bold.ttf` through `Ui.Text`'s font argument. Icons are
    game-icons.net SVGs rasterized to white PNGs in `assets/icons/` and
    tinted at draw time; `assets/icons/CREDITS.txt` lists their authors
    (CC BY 3.0, credited on screen too).
- `Core/MathUtil.cs`: `Mathf`, `ColorF`, `Rng`, and the Vector3 helper
  extensions (C# 14 extension blocks).
- `Core/MeshCheck.cs`: the `--check` sweep.
- `FastNoiseLite.cs`: vendored noise (MIT).

`assets/shaders/` contains GLSL 330 shaders. `ShaderProgram` prepends
`#version 330 core` and `common.glsl` to every stage. Water shaders also get
`water.glsl`. The shared uniforms are camera, light and cell data, and
`common.glsl`'s `Shade()` does the lighting.

### Frame pipeline (`Renderer.Render`)

1. Opaque pass into an RGBA16F scene target with a depth texture:
   - terrain;
   - features, border and units;
   - road decals, alpha-blended without depth writes.
2. Scene copy: colour goes to a texture (water refraction and reflections),
   and depth goes to an R32F texture. It has no mipmaps: the water reads it
   sharp. With no water, shore, estuary or river mesh in view, the copy and
   the water draws are skipped.
3. Transparent pass:
   - water, shore and estuary;
   - then rivers;
   - then territory borders, depth-tested so hills hide them.

   It depth-tests against the live buffer and reads the copies. The copies
   give refraction, the depth-based colour, and screen-space reflections
   (`SeaReflection` in `water.glsl`), which fall back to a sky gradient.

   The four water shaders meet along shared mesh edges. Any shading
   difference between them shows as a seam, so shared maths lives in
   `water.glsl`, and so do the standing water's constants (`WaterMaterial`,
   read through `StandingWater`; the river crossfades its own into them
   towards the mouth). `SWAMP` takes priority over height: `hex.vs` blends
   the mud mask between water cells and keeps it up to the bank. Duckweed
   drifts in world space across open water and shore. Otherwise, use `LAKE`
   where the surface stands a water level above `HexGrid.SeaSurfaceY` (the
   most common water level); a lake at sea level shades as sea. The river
   calls it too, so a reach upstream of a sea mouth, already above sea
   level, takes a little of the lake tint where it starts to blend.
   Every generated sea cell is one step deep, so the open sea gets a virtual
   depth (`WaterMaterial.shelf`) from `HexGrid.OffshoreData`, a blurred
   world-space distance-from-land field rebuilt when land and water change
   (`Offshore()` in `water.glsl`). The sea absorbs per channel (after
   Clearwater, MIT); lakes keep their own formula. The sea's surface is
   twelve analytic wind waves (`WindWaveSlope`) whose crests scatter
   turquoise (`SeaScatter`); lakes keep the noise surface
   (`LakeSurfaceNormal`). `WaveNormal` reads
   the noise's finite differences baked per wave layer
   (`HexMetrics.BuildWaveSlopeData`); change its scales or steps in both.
   `WaterBed` reconstructs the refracted floor for absorption and caustics.
   On shallow sea floors, ties between the two strongest noise channels
   trace moving light lines, fading in shadow, at depth and in distant
   views. `ShoreFoam` follows the unrefracted water depth so the surf
   reaches the bank even where it cuts the shore mesh short. Lakes keep
   their softer fringe and diffuse light; swamps get neither effect.
4. Overlays, without depth test: path highlights and the hover outline.
5. Atmospheric haze (far ground fades to the background colour, nothing
   within 200 units of the eye) and filmic tonemap, into an RGBA8 target.
6. FXAA (`fxaa.fs`) to the window. The 2D UI is then drawn by raylib, so
   it is never blurred. `--off fxaa` tonemaps straight to the window.

Lighting is one sun plus flat ambient, with sun shadows and ambient
occlusion from `Render/ShadowBake`: two height maps of the whole map drawn
from the terrain and feature meshes whenever `HexGrid.MeshVersion` changes
(~16 ms; the first bake, ~680 ms, also uploads every chunk). The sun map
projects each point along the (static) sun onto the ground and keeps the
highest; the top map keeps the highest surface straight up, and its mips'
averages give the occlusion. `common.glsl`'s `SunShadow` and
`BakedOcclusion` read them by world position inside `Shade()`, and the
water's `WaterIncident()` takes the shadow too, so every water mesh agrees.
Units cast no shadow.

## Terrain mesh must stay watertight: verify, don't eyeball

Every mesh-affecting function (`Perturb`, `MountainRise`, terrace
interpolation) must be a pure function of world position. It must also be
applied identically by every triangulation path that can emit a vertex at that
position. That is the whole argument for why a shared edge stays shared.

Run `dotnet run -- --check` (try several `--seed` values and `--wrap`) after
any triangulation change. It checks full detail, a checkerboard of both LODs
and far detail against the same limits. For each surface it:

- welds the terrain vertices;
- counts open interior edges and edges shared by more than two triangles;
- counts face-down land triangles.

Use zero tolerance (plain `--check`) on the default map and `--seed 1234`,
both with and without `--wrap`. All four have zero open interior edges,
over-shared edges and face-down triangles at all three LOD configurations.
Keep the full noise cross-fade from 0.5 to 1.5 cell widths at the wrap seam:
cutting it short folds narrow triangles.

`--size` only takes effect together with `--seed`.

## No automated test suite

Verification is `--check` for mesh integrity and `--shot` plus looking at
the image for everything visual.
