"""Build the farm asset with: blender -b --python assets/models/create_farm.py

A hex is several kilometres across, so the farm reads like a strategy-game
tile: a patchwork of fields over the whole hex, crops in rows, a miniature
farmstead in the middle and a track out to the edge. Every object carries
custom properties the renderer reads from farm.json:
- group: "ground" (each vertex follows the terrain), "prop" (rigid, set on
  the ground under its origin) or a building name (rigid, all its parts on
  one level platform at the highest ground under the building);
- stage: 0 ground and foundations, 1 walls, 2 roofs, 3 crops and props,
  revealed in that order while the farm is built;
- foundation: its bottom vertices reach down to the ground.
"""
import bpy
import bmesh
import math
import json
import random
from mathutils import Matrix, Vector
from pathlib import Path

out = Path(__file__).resolve().parent
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete(use_global=False)
rng = random.Random(1820)


def material(name, color, roughness=0.85):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*color, 1)
    mat.use_nodes = True
    shader = mat.node_tree.nodes.get("Principled BSDF")
    shader.inputs["Base Color"].default_value = (*color, 1)
    shader.inputs["Roughness"].default_value = roughness
    mat.roughness = roughness  # the viewport value is what farm.json exports
    return mat


plaster = material("Lime plaster", (0.74, 0.66, 0.50))
timber = material("Dark timber", (0.20, 0.11, 0.06))
roof_red = material("Terracotta roof", (0.42, 0.11, 0.06))
barn_red = material("Barn red", (0.46, 0.09, 0.05))
barn_roof = material("Slate roof", (0.20, 0.19, 0.19), 0.6)
trim = material("White trim", (0.80, 0.78, 0.72))
stone = material("Field stone", (0.36, 0.33, 0.27))
silo_metal = material("Silo", (0.52, 0.53, 0.50), 0.45)
yard = material("Packed earth", (0.44, 0.33, 0.20))
road = material("Cart track", (0.50, 0.40, 0.26))
hay = material("Hay", (0.70, 0.52, 0.20))
bark = material("Bark", (0.22, 0.13, 0.07))
leaves = material("Orchard leaves", (0.16, 0.34, 0.09))
fruit_leaves = material("Orchard leaves light", (0.24, 0.40, 0.11))
wool = material("Wool", (0.80, 0.78, 0.70))
crops = {
    # base colour, row colour, row spacing, row width, row height
    "wheat": (material("Stubble", (0.52, 0.40, 0.14)), material("Wheat", (0.80, 0.62, 0.18)), 0.42, 0.30, 0.20),
    "barley": (material("Barley ground", (0.50, 0.44, 0.18)), material("Barley", (0.72, 0.66, 0.30)), 0.40, 0.28, 0.16),
    "greens": (material("Bed soil", (0.30, 0.19, 0.10)), material("Green crop", (0.22, 0.46, 0.10)), 0.55, 0.34, 0.18),
    "young": (material("Young field", (0.36, 0.26, 0.13)), material("Sprouts", (0.42, 0.58, 0.16)), 0.38, 0.16, 0.08),
    "ploughed": (material("Ploughed earth", (0.30, 0.18, 0.09)), material("Furrow ridge", (0.40, 0.25, 0.13)), 0.34, 0.18, 0.07),
    "orchard": (material("Orchard grass", (0.27, 0.44, 0.13)), None, 0, 0, 0),
    "pasture": (material("Pasture", (0.34, 0.52, 0.17)), None, 0, 0, 0),
}


def tag(obj, group, stage, foundation=False):
    obj["group"] = group
    obj["stage"] = stage
    obj["foundation"] = foundation
    return obj


def box(name, location, size, mat, group, stage, rotation=0.0, foundation=False):
    bpy.ops.mesh.primitive_cube_add(size=1, location=location)
    obj = bpy.context.object
    obj.name = name
    obj.dimensions = size
    obj.rotation_euler.z = rotation
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    obj.data.materials.append(mat)
    return tag(obj, group, stage, foundation)


def mesh(name, vertices, faces, mat, group, stage, closed=True):
    """A mesh object with its origin at the middle of its footprint, on z = 0."""
    cx = sum(v[0] for v in vertices) / len(vertices)
    cy = sum(v[1] for v in vertices) / len(vertices)
    data = bpy.data.meshes.new(name)
    data.from_pydata([(v[0] - cx, v[1] - cy, v[2]) for v in vertices], [], faces)
    if closed:
        bm = bmesh.new()
        bm.from_mesh(data)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
        bm.to_mesh(data)
        bm.free()
    data.update()
    obj = bpy.data.objects.new(name, data)
    obj.location = (cx, cy, 0)
    bpy.context.collection.objects.link(obj)
    obj.data.materials.append(mat)
    return tag(obj, group, stage)


def prism(name, profile, x0, x1, mat, group, stage, along_y=False):
    """Extrude a convex (horizontal, height) profile from x0 to x1 (or along y)."""
    n = len(profile)
    if not along_y:
        def point(a, h, x):
            return (x, a, h)
    else:
        def point(a, h, x):
            return (a, x, h)
    vertices = [point(a, h, x0) for a, h in profile] + [point(a, h, x1) for a, h in profile]
    faces = [tuple(range(n)), tuple(range(2 * n - 1, n - 1, -1))]
    faces += [(i, (i + 1) % n, n + (i + 1) % n, n + i) for i in range(n)]
    return mesh(name, vertices, faces, mat, group, stage)


def strip(name, a, b, width, z0, height, mat, group="ground", stage=3, step=0.6):
    """A low bar from a to b, cut into short sections so it can bend over terrain."""
    a, b = Vector((*a, 0)), Vector((*b, 0))
    d = b - a
    length = d.length
    if length < 0.05:
        return None
    side = Vector((-d.y, d.x, 0)).normalized() * (width / 2)
    count = max(1, math.ceil(length / step))
    vertices, faces = [], []
    for k in range(count + 1):
        c = a + d * (k / count)
        for s, h in ((-1, z0), (1, z0), (1, z0 + height), (-1, z0 + height)):
            p = c + side * s
            vertices.append((p.x, p.y, h))
    for k in range(count):
        o = 4 * k
        for i in range(4):
            faces.append((o + i, o + (i + 1) % 4, o + 4 + (i + 1) % 4, o + 4 + i))
    faces += [(0, 3, 2, 1), (4 * count, 4 * count + 1, 4 * count + 2, 4 * count + 3)]
    return mesh(name, vertices, faces, mat, group, stage)


def patch(name, polygon, z, mat, stage=0, levels=2):
    """A flat polygon, fan-triangulated and subdivided so it can follow terrain."""
    area = sum(polygon[i][0] * polygon[i - 1][1] - polygon[i - 1][0] * polygon[i][1] for i in range(len(polygon)))
    if area > 0:
        polygon = polygon[::-1]  # make it counter-clockwise from above
    c = (sum(p[0] for p in polygon) / len(polygon), sum(p[1] for p in polygon) / len(polygon))
    tris = [(c, polygon[i], polygon[(i + 1) % len(polygon)]) for i in range(len(polygon))]
    for _ in range(levels):
        split = []
        for p, q, r in tris:
            pq = ((p[0] + q[0]) / 2, (p[1] + q[1]) / 2)
            qr = ((q[0] + r[0]) / 2, (q[1] + r[1]) / 2)
            rp = ((r[0] + p[0]) / 2, (r[1] + p[1]) / 2)
            split += [(p, pq, rp), (pq, q, qr), (rp, qr, r), (pq, qr, rp)]
        tris = split
    vertices, faces = [], []
    for t in tris:
        faces.append(tuple(range(len(vertices), len(vertices) + 3)))
        vertices += [(x, y, z) for x, y in t]
    return mesh(name, vertices, faces, mat, "ground", stage, closed=False)


def clip(polygon, a, b):
    """Keep the part of a convex polygon left of the line a -> b."""
    result = []
    def side(p):
        return (b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0])
    for i, p in enumerate(polygon):
        q = polygon[(i + 1) % len(polygon)]
        sp, sq = side(p), side(q)
        if sp >= 0:
            result.append(p)
        if sp * sq < 0:
            t = sp / (sp - sq)
            result.append((p[0] + (q[0] - p[0]) * t, p[1] + (q[1] - p[1]) * t))
    return result


def clip_to(polygon, convex):
    for i in range(len(convex)):
        polygon = clip(polygon, convex[i], convex[(i + 1) % len(convex)])
        if len(polygon) < 3:
            return []
    return polygon


def line_through(convex, origin, direction):
    """The stretch of the line origin + t * direction inside a convex polygon, or None."""
    lo, hi = -1e9, 1e9
    for i in range(len(convex)):
        a, b = convex[i], convex[(i + 1) % len(convex)]
        nx, ny = -(b[1] - a[1]), b[0] - a[0]  # inward normal of a counter-clockwise edge
        num = nx * (origin[0] - a[0]) + ny * (origin[1] - a[1])
        den = nx * direction[0] + ny * direction[1]
        if abs(den) < 1e-9:
            if num < 0:
                return None
            continue
        t = -num / den
        if den > 0:
            lo = max(lo, t)
        else:
            hi = min(hi, t)
    if hi - lo < 0.3:
        return None
    return ((origin[0] + direction[0] * lo, origin[1] + direction[1] * lo),
            (origin[0] + direction[0] * hi, origin[1] + direction[1] * hi))


def ccw(polygon):
    area = sum(polygon[i - 1][0] * polygon[i][1] - polygon[i][0] * polygon[i - 1][1] for i in range(len(polygon)))
    return polygon if area > 0 else polygon[::-1]


def shrink(polygon, inset):
    """Move every edge of a convex counter-clockwise polygon inwards."""
    polygon = ccw(polygon)
    edges = list(zip(polygon, polygon[1:] + polygon[:1]))
    for a, b in edges:
        nx, ny = -(b[1] - a[1]), b[0] - a[0]
        length = math.hypot(nx, ny)
        nx, ny = nx / length * inset, ny / length * inset
        polygon = clip(polygon, (a[0] + nx, a[1] + ny), (b[0] + nx, b[1] + ny))
        if len(polygon) < 3:
            return []
    return polygon


def inside(convex, p, margin):
    """Whether p lies in a convex counter-clockwise polygon, at least margin from its edges."""
    for i in range(len(convex)):
        a, b = convex[i], convex[(i + 1) % len(convex)]
        length = math.dist(a, b)
        if ((b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0])) / length < margin:
            return False
    return True


def tree(name, x, y, scale, mat):
    bpy.ops.mesh.primitive_cylinder_add(vertices=6, radius=0.09 * scale, depth=0.55 * scale,
                                        location=(x, y, 0.27 * scale))
    trunk = bpy.context.object
    trunk.name = name + " trunk"
    trunk.data.materials.append(bark)
    tag(trunk, "prop", 3)
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=1, radius=0.42 * scale, location=(x, y, 0.82 * scale))
    crown = bpy.context.object
    crown.name = name + " crown"
    crown.scale.z = 0.85
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    crown.data.materials.append(mat)
    # The crown sits over the trunk, so it shares the trunk's ground height.
    crown.location = (x, y, 0)
    crown.data.transform(Matrix.Translation((0, 0, 0.82 * scale)))
    tag(crown, "prop", 3)


# Layout is in a frame turned by TURN, so the fields run at an angle to the
# hex instead of parallel to its edges; everything is turned back at the end.
TURN = math.radians(18)
HEX = [(9.4 * math.cos(math.radians(90 + 60 * k) - TURN), 9.4 * math.sin(math.radians(90 + 60 * k) - TURN))
       for k in range(6)]
YARD = (-4.3, 0.7, -1.9, 2.5)  # u0, u1, v0, v1: the farmstead, with the track leaving east along v = 0

# --- Farmstead --------------------------------------------------------------
patch("Farmyard", [(YARD[0], YARD[2]), (YARD[1], YARD[2]), (YARD[1], YARD[3]), (YARD[0], YARD[3])], 0.03, yard)

# Farmhouse, front to -v (the usual camera side).
hx, hy = -2.9, -0.7
box("Foundation house", (hx, hy, 0.12), (2.5, 1.7, 0.24), stone, "house", 0, foundation=True)
box("House walls", (hx, hy, 0.85), (2.3, 1.5, 1.25), plaster, "house", 1)
prism("House gables", [(hy - 0.75, 1.47), (hy + 0.75, 1.47), (hy, 2.27)], hx - 1.15, hx + 1.15, plaster, "house", 1)
for s in (-1, 1):
    # Each roof pitch is a slab from the eave to the ridge.
    prism("House roof", [(hy + s * 0.98, 1.30), (hy + s * 0.98, 1.42), (hy, 2.40), (hy, 2.28)],
          hx - 1.32, hx + 1.32, roof_red, "house", 2)
box("Chimney", (hx - 0.6, hy + 0.35, 2.25), (0.32, 0.32, 0.9), stone, "house", 2)
box("Front door", (hx + 0.45, hy - 0.76, 0.65), (0.42, 0.06, 0.75), timber, "house", 1)
for x in (hx - 0.65, hx - 0.05):
    box("Window", (x, hy - 0.76, 0.98), (0.36, 0.05, 0.36), timber, "house", 1)
    box("Window sill", (x, hy - 0.79, 0.78), (0.44, 0.06, 0.06), trim, "house", 1)

# Barn with a gambrel roof, gable to the front.
bx, by = -0.75, 1.15
box("Foundation barn", (bx, by, 0.12), (2.2, 3.0, 0.24), stone, "barn", 0, foundation=True)
box("Barn walls", (bx, by, 0.92), (2.0, 2.8, 1.40), barn_red, "barn", 1)
prism("Barn gables", [(bx - 1.0, 1.60), (bx - 0.72, 2.18), (bx, 2.55), (bx + 0.72, 2.18), (bx + 1.0, 1.60)],
      by - 1.4, by + 1.4, barn_red, "barn", 1, along_y=True)
for s in (-1, 1):
    prism("Barn roof lower", [(bx + s * 1.18, 1.50), (bx + s * 1.18, 1.62), (bx + s * 0.80, 2.30), (bx + s * 0.80, 2.18)],
          by - 1.55, by + 1.55, barn_roof, "barn", 2, along_y=True)
    prism("Barn roof upper", [(bx + s * 0.86, 2.18), (bx + s * 0.86, 2.30), (bx, 2.68), (bx, 2.56)],
          by - 1.55, by + 1.55, barn_roof, "barn", 2, along_y=True)
box("Barn door", (bx, by - 1.42, 0.78), (1.0, 0.06, 1.12), timber, "barn", 1)
for angle in (0.84, -0.84):
    box("Barn door brace", (bx, by - 1.46, 0.78), (0.07, 0.04, 1.45), trim, "barn", 1, rotation=0)
    bpy.context.object.rotation_euler.y = angle
box("Barn door lintel", (bx, by - 1.46, 1.37), (1.1, 0.05, 0.08), trim, "barn", 1)
box("Hayloft door", (bx, by - 1.42, 1.92), (0.5, 0.06, 0.42), timber, "barn", 1)

# Silo beside the barn.
sx, sy = 0.25, 1.85
box("Foundation silo", (sx, sy, 0.10), (1.05, 1.05, 0.20), stone, "silo", 0, foundation=True)
bpy.ops.mesh.primitive_cylinder_add(vertices=14, radius=0.45, depth=2.6, location=(sx, sy, 1.5))
bpy.context.object.name = "Silo body"
bpy.context.object.data.materials.append(silo_metal)
tag(bpy.context.object, "silo", 1)
for z in (0.7, 1.4, 2.1):
    bpy.ops.mesh.primitive_torus_add(major_segments=14, minor_segments=4, location=(sx, sy, z),
                                     major_radius=0.46, minor_radius=0.035)
    bpy.context.object.name = "Silo hoop"
    bpy.context.object.data.materials.append(timber)
    tag(bpy.context.object, "silo", 1)
bpy.ops.mesh.primitive_uv_sphere_add(segments=14, ring_count=6, radius=0.47, location=(sx, sy, 2.8))
dome = bpy.context.object
dome.name = "Silo dome"
dome.scale.z = 0.6
bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
dome.data.materials.append(barn_roof)
tag(dome, "silo", 2)

# Woodshed with a lean-to roof.
wx, wy = -3.75, 1.65
box("Foundation shed", (wx, wy, 0.10), (1.1, 0.95, 0.20), stone, "shed", 0, foundation=True)
box("Shed walls", (wx, wy, 0.58), (1.0, 0.85, 0.80), timber, "shed", 1)
prism("Shed roof", [(wy - 0.58, 0.95), (wy - 0.58, 1.05), (wy + 0.58, 1.30), (wy + 0.58, 1.20)],
      wx - 0.62, wx + 0.62, roof_red, "shed", 2)

# Haystacks and a fence round the yard.
for x, y, r in ((-1.0, -1.25, 0.42), (-0.25, -1.4, 0.36), (0.25, -0.75, 0.40), (-4.0, 0.35, 0.34)):
    bpy.ops.mesh.primitive_cone_add(vertices=10, radius1=r, radius2=r * 0.25, depth=r * 2.1,
                                    location=(x, y, r * 1.05))
    bpy.context.object.name = "Haystack"
    bpy.context.object.data.materials.append(hay)
    tag(bpy.context.object, "prop", 3)
fence = [(YARD[0], YARD[2]), (YARD[1], YARD[2]), (YARD[1], -0.45), None, (YARD[1], 0.95), (YARD[1], YARD[3]),
         (YARD[0], YARD[3]), (YARD[0], YARD[2])]
for a, b in zip(fence, fence[1:]):
    if a is None or b is None:
        continue  # the gate onto the track
    for z in (0.22, 0.42):
        strip("Fence rail", a, b, 0.06, z, 0.05, timber, stage=3)
    length = math.dist(a, b)
    for k in range(int(length / 0.9) + 1):
        t = k * 0.9 / length if length else 0
        box("Fence post", (a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, 0.26), (0.08, 0.08, 0.52),
            timber, "prop", 3)

# The cart track, from the gate to the edge of the hex.
track = line_through(ccw(HEX), (YARD[1], 0.25), (1, 0))
strip("Cart track", (YARD[1] - 0.2, 0.25), track[1], 0.75, 0.02, 0.03, road, stage=0)

def area_of(polygon):
    return abs(sum(polygon[k - 1][0] * polygon[k][1] - polygon[k][0] * polygon[k - 1][1]
                   for k in range(len(polygon)))) / 2 if len(polygon) >= 3 else 0


# --- Fields -----------------------------------------------------------------
PLOT_U, PLOT_V, GAP = 3.3, 2.6, 0.32
kinds = ["orchard", "pasture"] + ["wheat"] * 4 + ["barley"] * 2 + ["greens"] * 2 + ["young"] * 2 + ["ploughed"] * 3
rng.shuffle(kinds)
plots = []
for i in range(-4, 4):
    for j in range(-4, 4):
        u0, u1 = i * PLOT_U + 0.6, (i + 1) * PLOT_U + 0.6
        v0, v1 = j * PLOT_V, (j + 1) * PLOT_V
        # Leave the track its own lane along v = 0.
        v0 += GAP / 2 + (0.32 if j == 0 else 0)
        v1 -= GAP / 2 + (0.32 if j == -1 else 0)
        rect = [(u0 + GAP / 2, v0), (u1 - GAP / 2, v0), (u1 - GAP / 2, v1), (u0 + GAP / 2, v1)]
        polygon = clip_to(rect, ccw(HEX))
        if len(polygon) < 3:
            continue
        m = 0.35
        if u0 < YARD[1] + m and u1 > YARD[0] - m and v0 < YARD[3] + m and v1 > YARD[2] - m:
            # Cut a field the yard overlaps back to its biggest piece clear of it.
            pieces = [clip(polygon, (0, YARD[3] + m), (-1, YARD[3] + m)), clip(polygon, (0, YARD[2] - m), (1, YARD[2] - m)),
                      clip(polygon, (YARD[1] + m, 0), (YARD[1] + m, 1)), clip(polygon, (YARD[0] - m, 0), (YARD[0] - m, -1))]
            polygon = max(pieces, key=area_of)
        if len(polygon) >= 3 and area_of(polygon) > 1.6:
            plots.append((polygon, (i + j) % 2 == 0))
for n, (polygon, along_u) in enumerate(plots):
    kind = kinds[n % len(kinds)]
    base, row, spacing, width, height = crops[kind]
    patch(f"Field {kind}", polygon, 0.05, base)
    inner = shrink(polygon, 0.18)
    if not inner:
        continue
    xs = [p[0] for p in inner]
    ys = [p[1] for p in inner]
    direction = (1, 0) if along_u else (0, 1)
    if kind == "orchard":
        y = min(ys) + 0.3
        while y < max(ys):
            x = min(xs) + 0.3
            while x < max(xs):
                if inside(inner, (x, y), 0.15):
                    tree("Orchard tree", x + rng.uniform(-0.08, 0.08), y + rng.uniform(-0.08, 0.08),
                         rng.uniform(0.75, 0.95), leaves if rng.random() < 0.6 else fruit_leaves)
                x += 0.8
            y += 0.8
        continue
    if kind == "pasture":
        cx, cy = sum(xs) / len(xs), sum(ys) / len(ys)
        for k in range(5):
            x, y = cx + rng.uniform(-0.9, 0.9), cy + rng.uniform(-0.6, 0.6)
            angle = rng.uniform(0, math.tau)
            box("Sheep", (x, y, 0.2), (0.38, 0.22, 0.22), wool, "prop", 3, rotation=angle)
            box("Sheep head", (x + math.cos(angle) * 0.22, y + math.sin(angle) * 0.22, 0.27), (0.12, 0.11, 0.12),
                timber, "prop", 3, rotation=angle)
        continue
    lo = min(ys) if along_u else min(xs)
    hi = max(ys) if along_u else max(xs)
    t = lo + spacing / 2
    while t < hi:
        origin = (0, t) if along_u else (t, 0)
        span = line_through(ccw(inner), origin, direction)
        if span:
            strip(f"Row {kind}", span[0], span[1], width, 0.05, height, row)
        t += spacing

# Turn the layout frame back, so the fields sit at an angle to the hex.
turn = Matrix.Rotation(TURN, 4, "Z")
bpy.context.view_layer.update()  # matrix_world is stale for objects placed since the last update
for obj in bpy.context.scene.objects:
    obj.matrix_world = turn @ obj.matrix_world
bpy.context.view_layer.update()

# --- Export -----------------------------------------------------------------
parts = []
for obj in bpy.context.scene.objects:
    if obj.type != "MESH":
        continue
    obj.data.calc_loop_triangles()
    mat = obj.data.materials[0]
    points = [obj.matrix_world @ v.co for v in obj.data.vertices]
    location = obj.matrix_world.translation
    parts.append({
        "group": obj["group"],
        "stage": obj["stage"],
        "foundation": bool(obj["foundation"]),
        "anchor": [location.x, -location.y],
        "color": list(mat.diffuse_color[:3]),
        "roughness": mat.roughness,
        "vertices": [[round(v.x, 4), round(v.z, 4), round(-v.y, 4)] for v in points],
        "triangles": [list(t.vertices) for t in obj.data.loop_triangles],
    })
(out / "farm.json").write_text(json.dumps(parts, separators=(",", ":")))

# Group everything into one object with material slots for convenient import.
bpy.ops.object.select_all(action="SELECT")
bpy.context.view_layer.objects.active = bpy.data.objects["House walls"]
bpy.ops.object.convert(target="MESH")
bpy.ops.object.join()
farm = bpy.context.object
farm.name = "Farm"
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
assert len(farm.data.polygons) < 40000, len(farm.data.polygons)
bpy.context.preferences.filepaths.save_version = 0
bpy.ops.wm.save_as_mainfile(filepath=str(out / "farm.blend"))
bpy.ops.export_scene.gltf(filepath=str(out / "farm.glb"), export_format="GLB",
                          use_selection=True, export_apply=True)

# Preview is not part of the exported asset: the farm on a hex of grass.
grass = material("Preview grass", (0.30, 0.48, 0.16))
corners = [(10 * math.cos(math.radians(90 + 60 * k)), 10 * math.sin(math.radians(90 + 60 * k)), -0.01) for k in range(6)]
data = bpy.data.meshes.new("Preview hex")
data.from_pydata(corners, [], [tuple(range(6))])
hexagon = bpy.data.objects.new("Preview hex", data)
bpy.context.collection.objects.link(hexagon)
hexagon.data.materials.append(grass)
world = bpy.context.scene.world
world.color = (0.32, 0.32, 0.32)
bpy.ops.object.light_add(type="SUN", location=(0, 0, 10))
bpy.context.object.data.energy = 3.5
bpy.context.object.rotation_euler = (math.radians(40), 0, math.radians(30))
bpy.ops.object.camera_add(location=(12, -17, 16))
camera = bpy.context.object
camera.rotation_euler = (Vector((0, 0, 0)) - camera.location).to_track_quat("-Z", "Y").to_euler()
camera.data.type = "ORTHO"
camera.data.ortho_scale = 23
scene = bpy.context.scene
scene.camera = camera
try:
    scene.render.engine = "BLENDER_EEVEE"
except TypeError:
    scene.render.engine = "BLENDER_EEVEE_NEXT"
scene.render.resolution_x = 1000
scene.render.resolution_y = 800
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = "PNG"
scene.render.filepath = str(out / "farm-preview.png")
bpy.ops.render.render(write_still=True)
print(f"FARM_OK parts={len(parts)} vertices={len(farm.data.vertices)} polygons={len(farm.data.polygons)}")
