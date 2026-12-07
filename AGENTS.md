# AGENTS.md

Godot 4.8 (C# + GDScript) hex-map project. Originally a port of Catlike
Coding's Unity "Hex Map" tutorial (27 stages); **all 27 are done and merged
to `main`** (see `git branch -a` for `stage-01-...` through `stage-27-...`).
Current work is post-tutorial: custom worldgen (mountain ranges, biomes),
water-shader overhauls, mesh-integrity fixes — none of this exists in the
original tutorial, so don't expect the tutorial material to explain it.

Tutorial reference material (PDF+HTML per stage) lives in `hexmap/`
(git-ignored, present locally). Only worth reading if you're touching core
hex-grid math (triangulation, terracing) and want the original algorithm's
reasoning — not required for the custom worldgen/water/mesh work.
`HANDOFF.md` in the repo root is an early-session handoff doc; its stage
progress ("done: 1-14, next: 15") is stale — trust this file and `git log`
over it.

## Build/run — MCP only, never `dotnet` directly

The user's explicit rule: build and run **only** through the Godot MCP
(`godot-ai`) tools. Do not invoke `dotnet build`/`dotnet run` yourself.

1. `session_activate` / `session_manage(op=list)` first.
2. Edit files with the dedicated file tools (`script_patch`, `Edit`, etc.),
   not bash `echo`/`sed` — several tools (`script_create`, `filesystem_manage
   write_text`) auto-trigger a filesystem scan; a bare bash write doesn't.
3. `project_run(mode=main)`. **The first compile after a real change
   routinely exceeds the tool's 5s timeout and the call errors out — this is
   normal, not a failure.** Poll `editor_state` after a `sleep ~12s`; retry
   `project_run` once if it says "already playing" but isn't live.
4. Check `logs_read(source="editor", include_details=true)` for C# compile
   errors before doing anything else — a broken build still reports
   `status: live` if the *previous* build was fine.
5. Drive/inspect the running game with `editor_manage(op=game_eval)`
   (GDScript) and `editor_screenshot(source="game")`.
6. `project_manage(op=stop)` when done with a verification pass.

### `game_eval` gotchas (all verified this session)

- It's GDScript, but you call C# members by their PascalCase names directly:
  `cell.set("Elevation", 3)`, `cell.TerrainTypeIndex`, `grid.GetCellByIndex(i)`.
- **Nested `func` definitions inside an eval string do not compile.** Inline
  the logic or use arrays/lambdas assigned to a var instead.
- A backgrounded/minimized game window freezes Godot's idle loop:
  `editor_screenshot` returns `stale_frame: true` stuck at a fixed
  `frames_drawn`, and dirty chunks never re-triangulate. Most reliable fix:
  stop, re-run, and capture immediately while the window is foreground.
- `[Export]` fields on C# nodes (e.g. `HexMapGenerator.MountainPercentage`)
  are **not settable via `node_set_property` until the assembly is built** —
  they don't exist as properties yet on a stale build. Edit the C# default
  or wait for a successful compile.
- Chunks re-triangulate lazily on `_Process`; a dirty chunk won't show a
  change until the next frame ticks. This resolves itself under normal play;
  only relevant if you're diffing mesh state within the same eval call that
  made the edit.

## The working tree usually has someone else's uncommitted changes

`git status` on this repo very often shows real, unrelated in-progress edits
from another session — as of this writing: `scenes/HexMap.tscn`,
`scripts/HexCell.cs`, `scripts/HexGridChunk.cs`, `scripts/HexMapBorder.cs`,
`scripts/HexMapGenerator.cs`, `shaders/Water*.gdshader`, deleted `tut-*.txt`.
Expect the exact file list to differ by the time you read this; the pattern
is what matters. **Do not `git add -A` or `git commit -am`.** Before
committing your own change: `git diff` the file, and if it mixes with
pre-existing hunks, isolate your hunk with a hand-built patch (`git apply
--cached`) or `git add -p` rather than staging the whole file. Verify with
`git diff --cached` that only your intended lines are staged.

## Commit style

Conventional Commits (`feat(scope): ...`, `fix(scope): ...`,
`refactor(scope): ...`, `tune(scope): ...`). Bodies here are unusually
detailed by convention — explain the root cause, not just the change, and
include before/after numbers when the commit is a behavioral tune (see
`git log` on `scripts/HexMapGenerator.cs` for the pattern). Tutorial-stage
commits historically used `feat: stage N - <title>` + a `merge: stage N -
<title>` merge commit into `main`; that pattern is finished, not needed for
new work.

## Code map (`scripts/`, all C# except `scripts/ui/`)

- `HexMetrics.cs` — every geometry/noise/hash constant and static helper.
  Start here to find a magic number.
- `HexGrid.cs` — map lifecycle (`CreateMap`, cell/chunk creation, save/load).
  Also owns the mountain height-field rebuild (`BuildMountainField`,
  `HexMetrics.MountainRise`).
- `HexGridChunk.cs` (~1250 lines) — **all mesh triangulation lives here**:
  terrain, terraces, corners, rivers, roads, water/shore/estuary, walls.
  Owns 6 `HexMesh` layers per chunk.
- `HexMesh.cs` — generic `ArrayMesh` builder shared by every layer
  (`SmoothNormals`, `ApplyMountainRise` are per-instance opt-in flags).
- `HexMapGenerator.cs` (~1600 lines) — procedural worldgen: elevation,
  biomes, rivers, **mountain ranges** (not from the tutorial — custom;
  see `CreateMountainRanges`/`PaintRidge`/`BuildMountainSectors`).
  Instantiated in code by `HexMapEditor._Ready` as a child of
  `HexMapEditor`, **not present in `HexMap.tscn`** — grepping the scene
  file for it finds nothing.
- `HexFeatureManager.cs` — per-chunk prop placement (urban/farm/plant/walls),
  procedural box prefabs, hash-based selection.
- `HexMapEditor.cs` — in-game editor: painting, save/load, and the
  `UseFixedSeed`/`Seed` toggle used for the deterministic startup map (the
  default map is reproducible run-to-run — useful for revisiting a specific
  cell/coordinate across `project_run` cycles while debugging).
- `scripts/ui/*.gd` — thin GDScript panels that call into the C# nodes by
  method name. Heavy logic goes in C#; GDScript stays UI glue (explicit
  project convention, not a default).

`shaders/` — `Terrain.gdshader` (triplanar splat blend + mountain rock/snow
override by world Y and slope), `Water.gdshaderinc`/`WaterSurface.gdshaderinc`
(shared helpers consumed by `Water`, `WaterShore`, `Estuary`, `River`
`.gdshader`), `HexMetrics.gdshaderinc`/`HexCellData.gdshaderinc` (constants
and the fog-of-war cell-data texture layout, mirrored from the C# side).

## Terrain mesh must stay watertight — verify, don't eyeball

Every mesh-affecting function (`Perturb`, `MountainRise`, terrace
interpolation) **must be a pure function of world position**, applied
identically by every triangulation path that can emit a vertex at that
position — that's the entire correctness argument for a shared edge staying
shared. Two real bugs this session came from violating it subtly (a
differently-subdivided shared edge; scaling one mesh's rise but not
another's). A screenshot from one angle will not catch a thin crack or an
inverted (face-down) triangle.

Verify with an edge-manifold sweep via `game_eval`, not visual inspection
alone: collect every mesh's `surface_get_arrays()`, weld vertices by
quantized position, and count triangle-adjacency per undirected edge — it
must be exactly 2 everywhere except the map's outer perimeter, and no
triangle should have a downward-facing geometric normal on land. (The
in-session script for this is straightforward to reconstruct: bucket
vertices into a spatial hash for the weld, then tally `"%d|%d" %
[min(a,b),max(a,b)]` edge keys across all triangles.)

## No automated test suite

There's no `res://tests/` — the MCP `test_run` tool has nothing to discover.
Verification is manual: `project_run` → `game_eval`/`editor_screenshot`.
</content>
