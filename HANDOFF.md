# Novus Ordo — Hex Map Project Handoff

Short handoff for the next AI/developer continuing this project.

## 1. What this project is

A Godot 4.8 (C# + GDScript) reimplementation of the **Catlike Coding "Hex Map"**
tutorial series (27 parts), building a procedural hexagonal-grid terrain system
with an in-game map editor. The originals are Unity/C#; we port them to Godot,
which requires real reengineering (ArrayMesh/SurfaceTool, Node3D, physics
raycast, FileAccess, spatial shaders, etc.). We write **original Godot code** and
summarize the tutorial algorithm — we do not copy tutorial text.

Project root: `/home/artem/Documents/novus-ordo`
Main scene: `res://scenes/HexMap.tscn` (set as main scene).

## 2. Where the tutorials live & reading order

- Folder: `hexmap/` (git-ignored; ~152 MB of source material).
- Each tutorial exists as `Hex-Map-N.pdf` **and** `Hex-Map-N.html` (+ extracted
  images `Hex-Map-N-*.png/.jpg`). The HTML was converted from the PDFs for easier
  parsing.
- **Read them strictly in numeric order 1 → 27.** Each file = one "stage".
- To read a tutorial as plain text (recommended before implementing a stage):

  ```bash
  cd hexmap && sed -e 's/<style[^>]*>/\n/g' -e 's/&#160;/ /g' -e 's/&#34;/"/g' \
    -e 's/&#39;/'"'"'/g' -e 's/&lt;/</g' -e 's/&gt;/>/g' -e 's/&amp;/\&/g' \
    "Hex-Map-N.html" | sed 's/<[^>]*>//g' | grep -vE '^\s*$' > /tmp/opencode/hextut/tut-N.txt
  ```
  Then read `/tmp/opencode/hextut/tut-N.txt`. Reading the tutorial file is
  **mandatory** at the start of every stage.

### Stage list (27)
1 Creating a Hexagonal Grid · 2 Blending Cell Colors · 3 Elevation ·
4 Irregularity · 5 Larger Maps · 6 Rivers · 7 Roads · 8 Water ·
9 Terrain Features · 10 Walls · 11 More Features · 12 Saving and Loading ·
13 Managing Maps · 14 Terrain Textures · 15 Distances · 16 Pathfinding ·
17 Limited Movement · 18 Units · 19 Animating Movement · 20 Fog of War ·
21 Exploration · 22 Advanced Vision · 23 Generating Land ·
24 Regions and Erosion · 25 Water Cycle · 26 Biomes and Rivers · 27 Wrapping

## 3. Progress

**Done: stages 1–14** (each committed on its own branch and merged to `main`).
**Next: stage 15 — Distances.**

Branch naming: `stage-NN-short-name` (e.g. `stage-15-distances`).
Commit style: Conventional Commits — `feat: stage N - <title>` then a
`merge: stage N - <title>` merge commit into `main`.

## 4. Toolchain (IMPORTANT)

- Godot: `4.8-dev2 mono` at `/home/artem/.local/bin/godot` (C# enabled).
- .NET: only **.NET 10 runtime** installed. `Novus Ordo.csproj` targets
  `net10.0` (android net9.0). SDK: `Godot.NET.Sdk/4.8.0-dev.2`.
- `NuGet.config` points at Godot's bundled nupkgs:
  `.../Godot_v4.8-dev2_mono_linux_x86_64/GodotSharp/Tools/nupkgs`.
- **Do NOT build with `dotnet` directly.** The user requested building/running
  ONLY through the Godot MCP (`project_run` compiles C# automatically).
- C# namespace: `NovusOrdo`. Solution file is `Novus Ordo.slnx` (empty; Godot
  manages the build).

## 5. Working with the Godot MCP (`godot-ai`)

Always connect to a session first (`session_manage(op=list)` / `session_activate`).

Per-stage loop we use:
1. Read the tutorial text (mandatory).
2. `git checkout -b stage-NN-...` off `main`.
3. Write C#/GDScript files (dedicated file tools, not bash echo/sed).
4. `filesystem_manage(op=scan)` so Godot picks up new files.
5. `project_run(mode=main)` — first build after big changes can exceed the 5s
   tool timeout; that's fine. Then `sleep ~10s` and poll `editor_state` until
   `status=live`.
6. Verify: `logs_read(source=game/editor, include_details=true)` for errors, then
   drive the running game via `editor_manage(op=game_eval)` (GDScript) and
   `editor_screenshot(source=game)`.
7. Stop (`project_manage(op=stop)`), commit, merge to `main`, pause for the user.

### MCP gotchas learned the hard way
- **C# node exports (`[Export] public HexGrid HexGrid;`) are NOT settable via
  MCP `node_set_property` before the assembly is built** (they don't exist yet).
  Resolve such references in code (`GetNodeOrNull<...>(path)` in `_Ready`) or set
  a `NodePath` export instead. All our node wiring is done in code/scene, not by
  poking C# exports.
- **`node_set_property` has no `typeHint` param** — pass Vector3/Color as a plain
  `{x,y,z}` / `{r,g,b,a}` object; it's coerced.
- **Backgrounded game window freezes Godot's idle loop & rendering.** Symptoms:
  screenshots return `stale_frame:true` stuck at a fixed `frames_drawn`; dirty
  chunks never re-triangulate. Workarounds:
  - Force a rebuild in eval: `for chunk in grid.get_children(): if chunk.is_processing(): chunk._process(0.0)`.
  - Force a render: `RenderingServer.force_draw(false)` (sometimes still stale).
  - Most reliable for a clean screenshot: **stop, re-run, and capture
    immediately** while the freshly-launched window is foreground; runtime edits
    are done via `game_eval` right after it goes live.
- Chunks re-triangulate lazily: setting cell props marks the chunk dirty and it
  rebuilds on the next `_Process`. In eval, call `chunk._process(0.0)` on dirty
  chunks to force it now.
- `game_eval` runs GDScript; you can call C# methods/props on nodes with their
  PascalCase names (e.g. `cell.set("Elevation", 3)`, `cell.TerrainTypeIndex`,
  `grid.GetCell(Vector3(...))`). Nested `func` definitions inside eval do NOT
  compile — inline logic or use arrays/lambdas assigned to vars.

## 6. Language split (user's rule)

Heavy math/mesh/algorithms → **C#**. Simple UI glue → **GDScript**. GDScript UI
calls into C# nodes by method name.

## 7. Code map

### C# core (`scripts/`)
- `HexMetrics.cs` — all constants + static helpers: hex geometry, solid/blend
  factors, elevation/terrace math, noise (FastNoiseLite, cached + `SampleNoise`,
  `Perturb`, `GetNoiseTexture`), hash grid (`InitializeHashGrid`,
  `SampleHashGrid`, feature thresholds), water metrics, wall/bridge metrics,
  terrain color palette, and the procedural terrain `Texture2DArray`
  (`GetTerrainTextures`).
- `HexCoordinates.cs` — cube/axial coords, `FromOffsetCoordinates`,
  `FromPosition`.
- `HexDirection.cs` — direction enum + `Opposite/Previous/Next/Previous2/Next2`.
- `HexEdgeType.cs` — Flat/Slope/Cliff.
- `EdgeVertices.cs` — 5-vertex edge struct (for river channels) + `TerraceLerp`.
- `HexHash.cs` — 5 random floats for feature placement.
- `ListPool.cs` — pooled mesh buffers.
- `HexCell.cs` — per-cell data & behavior: coordinates, terrain type index,
  elevation (+noise), water level, rivers (in/out dir), roads (6 bools),
  urban/farm/plant levels, special index, walled; neighbor links; edge-type
  helpers; refresh routing to chunk (+neighbor chunks); river/road validation;
  compact binary `Save`/`Load`.
- `HexMesh.cs` — generic mesh builder (`MeshInstance3D`): Clear/Apply, optional
  collider/colors/UV/UV2, Add(Triangle|Quad)(Unperturbed|Color|UV|UV2|TerrainTypes);
  computes normals. One instance per layer.
- `HexGridChunk.cs` — owns 6 `HexMesh` layers (terrain, rivers, roads, water,
  waterShore, estuaries) + a `HexFeatureManager`; **all triangulation lives
  here** (edge fans/strips, terraces, corner cases, rivers, roads, water/shore/
  estuary/waterfalls, walls hook-ins, splat-map + terrain-type indices). Deferred
  dirty-rebuild via `_Process`. Static shared materials (incl. shader materials).
- `HexFeatureManager.cs` — per-chunk feature placement: procedural prefab meshes
  (urban/farm/plant boxes, wall towers, bridges, special castle/ziggurat/
  megaflora), hash-based selection/rotation, and the **walls mesh** (segments,
  corners, caps, wedges).
- `HexGrid.cs` — map lifecycle: `CreateMap(x,z)` (cell-count sized, validated,
  destroys old chunks), cell/chunk creation & neighbor linking, `GetCell` (by
  position or coords), `ShowUI`, `Save`/`Load` (with map size, format v1).
- `HexMapCamera.cs` — swivel/stick rig: zoom (wheel), move (WASD/arrows,
  rotation-relative, zoom-scaled), rotate (Q/E), clamp to map bounds; static
  `Locked` + `ValidatePosition`.
- `HexMapEditor.cs` — editing: raycast picking + drag detection, brush size,
  optional terrain/elevation/water/urban/farm/plant/special, river/road/wall
  modes, label toggle; map IO (`CreateNewMap`, `SaveMap/LoadMap/DeleteMap` under
  `user://maps/`, `ListMaps`), camera-lock helper.

### GDScript UI (`scripts/ui/`)
- `ColorPalette.gd` — the main left editor panel (terrain palette, sliders/
  toggles for elevation/water/urban/farm/plant/special/brush, river/road/wall
  radios, labels toggle, New/Save/Load buttons). Node: `/HexMap/UI/ColorPalette`.
- `NewMapMenu.gd` — modal Small/Medium/Large/Cancel. Node: `/HexMap/NewMapMenu`.
- `SaveLoadMenu.gd` — modal file list + name input + Save/Load/Delete.
  Node: `/HexMap/SaveLoadMenu`.

### Shaders (`shaders/`)
- `Terrain.gdshader` — splat-map blend of a `sampler2DArray` (3 samples/fragment;
  indices in UV.xy+UV2.x, weights in vertex COLOR).
- `Water.gdshaderinc` — shared `Waves`/`Foam`/`River` helpers.
- `Water.gdshader`, `WaterShore.gdshader`, `Estuary.gdshader` — water surfaces.
- `River.gdshader` — flowing river; `Road.gdshader` — blend-decal roads.

### Scene tree (`scenes/HexMap.tscn`)
```
HexMap (Node3D)
├─ HexGrid (HexGrid.cs)            # creates chunks/cells at runtime
├─ HexMapCamera (HexMapCamera.cs)
│  └─ Swivel/Stick/Camera3D
├─ DirectionalLight3D
├─ HexMapEditor (HexMapEditor.cs)
├─ UI (CanvasLayer) → ColorPalette (ColorPalette.gd)
├─ NewMapMenu (CanvasLayer, NewMapMenu.gd)
└─ SaveLoadMenu (CanvasLayer, SaveLoadMenu.gd)
```
Chunks/cells/features are created in code, not in the scene.

## 8. Key implementation notes / conventions

- **Winding:** Godot's front-face winding differs from Unity's. `HexMesh.AddTriangle`
  emits indices `(i, i+2, i+1)` and `AddQuad` mirrors similarly so faces point up.
  Normals are computed from geometry (reversed cross product) to match.
- **Camera:** Godot's +X rotation tilts opposite to Unity's — the swivel pitch is
  negated so the camera looks down.
- **Save format:** compact binary, header int (0 = no size, 1 = with map size),
  then per-cell bytes (levels), high-bit river-direction bytes, packed road byte.
  Files at `user://maps/<name>.map`.
- **Terrain vs. elevation are independent.** Terrain type index (0 sand,1 grass,
  2 water/blue,3 mud,4 snow) is separate from elevation; per-cell elevation gets
  ±1.5 noise perturbation, so paint terrain by elevation for natural-looking maps.
- **Seed:** currently only the noise/hash grid uses a seed (hardcoded via
  `HexGrid.Seed`, default 1234). Full seeded *terrain generation* arrives at
  **stage 23** (Generating Land); procedural rivers at stage 26.

## 9. Assets policy

Per the user: download textures/models when a stage needs them. So far we've
generated procedural assets (noise textures, terrain `Texture2DArray`, primitive
feature meshes) rather than downloading, which fits the abstract low-poly look.
For later stages that need real models (e.g. unit models in stage 18), download
suitable free assets and place them under a sensible folder (e.g. `models/`,
`textures/`).

## 10. Interaction cadence

The user reviews after **every** stage (they run the game themselves too). At the
start of each stage: announce the stage number + its exact title from the
tutorial. After finishing: screenshot-verify, commit+merge, then **pause** and
wait for the user to say продовжуй/приступай before starting the next stage.
Ask when genuinely unsure.
