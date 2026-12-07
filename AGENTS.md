# AGENTS.md

Hex-map strategy prototype in C# 14 / .NET 10 on **Raylib-cs 8.1.0**
(raylib 6). No game engine: the app owns its loop, its renderer (custom VAOs and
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
dotnet run                                 # window, startup map
dotnet run -- --seed 1234 --size 80x60     # specific generated map (size: multiples of 5)
dotnet run -- --wrap                       # wrapping map
dotnet run -- --check [--seed N] [--wrap]  # headless mesh-integrity check, exit 1 if broken
dotnet run -- --shot shots/a.png --frames 60 --zoom 0.5   # render N frames, save PNG, quit
```

To verify a visual change, use `--shot` and look at the PNG. `shots/` is
git-ignored. `--shot` opens a real window: it needs a display, and vsync
paces it.

### Controls

- WASD or arrows: pan.
- Q / E: rotate.
- Mouse wheel: zoom, toward the cursor.
- Middle-drag: pan.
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
  layers per chunk.
- `HexMesh.cs`: CPU mesh builder plus upload. The vertex layout is 16
  interleaved floats: position, normal, cell indices, cell weights, uv, uv2.
  Winding is flipped at `Apply` so that GL front faces are CCW.
- `HexMapGenerator.cs`: procedural worldgen. Covers elevation, biomes,
  rivers, and mountain ranges (`CreateMountainRanges`, `PaintRidge`,
  `BuildMountainSectors`).
- `HexFeatureManager.cs`, `LitGeometry.cs`, `HexMapBorder.cs`: props, walls
  and the map frame. They are built from lit boxes; albedo goes in the weights
  slot and roughness in uv.x.
- `HexMapEditor.cs`, `HexGameUI.cs`, `HexMapCamera.cs`, `HexUnit.cs`: input
  handling and game state.
- `HexCellTooltip.cs`, `HexCellOutline.cs`, `FpsCounter.cs`: hover info and
  overlays.
- `Render/`:
  - `Renderer` runs the frame pipeline.
  - `ShaderProgram` loads GLSL and handles uniforms.
  - `OverlayBatch` holds the per-frame overlay triangles.
- `Ui/`:
  - `Ui` is the immediate-mode widget kit.
  - `EditorPanel`, `NewMapMenu` and `SaveLoadMenu` are built on it.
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
2. Scene copy: colour goes to a mipmapped texture (used for water refraction
   blur), and depth goes to an R32F texture.
3. Transparent pass:
   - water, shore and estuary;
   - then rivers.

   It depth-tests against the live buffer and reads the copies.
4. Overlays, without depth test: path highlights and the hover outline.
5. Filmic tonemap to the window. The 2D UI is then drawn by raylib.

Lighting is one sun plus flat ambient. There are no shadows.

## Terrain mesh must stay watertight: verify, don't eyeball

Every mesh-affecting function (`Perturb`, `MountainRise`, terrace
interpolation) must be a pure function of world position. It must also be
applied identically by every triangulation path that can emit a vertex at that
position. That is the whole argument for why a shared edge stays shared.

Run `dotnet run -- --check` (try several `--seed` values and `--wrap`) after
any triangulation change. It does three things:

- welds the terrain vertices;
- counts open interior edges and edges shared by more than two triangles;
- counts face-down land triangles.

Compare against the baseline before your change. The current map already
has known defects:

- a few dozen open edges at lake cells (water above elevation) that have
  rivers in and out;
- a few hundred near-degenerate face-down slivers from perturbation, which
  is why terrain draws with culling off.

Don't make those numbers worse.

## No automated test suite

Verification is `--check` for mesh integrity and `--shot` plus looking at
the image for everything visual.
