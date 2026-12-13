"""Build the farm asset with: blender -b --python assets/models/create_farm.py

A hex is several kilometres across, so the farm reads like a strategy-game
tile: a patchwork of fields over the whole hex, crops in rows, a miniature
farmstead in the middle and a track out to the edge. The game is set after
an apocalypse, so the farm is modern kit cobbled together from salvage:
container house, quonset hangar, solar panels, a wind turbine on a
home-made mast, polytunnels, a dead tractor, a scrap fence, fields gone
patchy or wild. Every object carries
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


timber = material("Salvaged timber", (0.24, 0.15, 0.08))
concrete = material("Cracked concrete", (0.42, 0.41, 0.38))
galvanised = material("Galvanised steel", (0.50, 0.52, 0.52), 0.4)
dark_steel = material("Dark steel", (0.09, 0.09, 0.09), 0.5)
rust = material("Rust", (0.30, 0.12, 0.05), 0.8)
rust_orange = material("Container orange", (0.50, 0.20, 0.07), 0.7)
faded_blue = material("Faded container blue", (0.12, 0.22, 0.32), 0.7)
army_green = material("Container green", (0.17, 0.24, 0.12), 0.7)
trim = material("Off-white plastic", (0.78, 0.77, 0.72), 0.5)
tank_green = material("Tank plastic", (0.10, 0.20, 0.11), 0.5)
solar = material("Solar cells", (0.03, 0.05, 0.10), 0.25)
solar_old = material("Faded solar cells", (0.08, 0.12, 0.18), 0.35)
tunnel_film = material("Polytunnel film", (0.70, 0.74, 0.72), 0.3)
tunnel_patch = material("Polytunnel patch", (0.52, 0.56, 0.50), 0.4)
weeds = material("Weeds", (0.24, 0.36, 0.12))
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
    "fallow": (material("Overgrown field", (0.33, 0.34, 0.15)), None, 0, 0, 0),
    "tunnels": (material("Tunnel soil", (0.28, 0.18, 0.10)), None, 0, 0, 0),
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


def beam(name, a, b, width, mat, group, stage):
    delta = Vector(b) - Vector(a)
    obj = box(name, (Vector(a) + Vector(b)) / 2, (width, width, delta.length), mat, group, stage)
    obj.rotation_euler = delta.to_track_quat("Z", "Y").to_euler()
    return obj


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
# After the collapse: modern kit, salvaged and bolted together by hand. Nothing
# is quite square, panels do not match, some are missing.
patch("Farmyard", [(YARD[0], YARD[2]), (YARD[1], YARD[2]), (YARD[1], YARD[3]), (YARD[0], YARD[3])], 0.03, yard)


def askew(obj, amount=0.06):
    """Knock a part slightly off true."""
    obj.rotation_euler.x += rng.uniform(-amount, amount)
    obj.rotation_euler.y += rng.uniform(-amount, amount)
    obj.rotation_euler.z += rng.uniform(-amount, amount) * 2
    return obj


def cylinder(name, location, radius, depth, mat, group, stage, vertices=12, axis=None):
    bpy.ops.mesh.primitive_cylinder_add(vertices=vertices, radius=radius, depth=depth, location=location)
    obj = bpy.context.object
    obj.name = name
    if axis == "x":
        obj.rotation_euler.y = math.pi / 2
    elif axis == "y":
        obj.rotation_euler.x = math.pi / 2
    obj.data.materials.append(mat)
    return tag(obj, group, stage)


def arc(cx, h0, radius, a0, a1, count):
    return [(cx + math.cos(a) * radius, h0 + math.sin(a) * radius)
            for a in (a0 + (a1 - a0) * k / count for k in range(count + 1))]


# Shipping containers turned into a house: two side by side, a third dropped
# on top at an angle, a lean-to of mismatched sheeting along the front.
cx, cy = -3.1, -0.55
box("Foundation containers", (cx, cy, 0.08), (2.7, 2.2, 0.16), concrete, "containers", 0, foundation=True)
for k, (dy, mat) in enumerate(((-0.5, rust_orange), (0.5, faded_blue))):
    box("Container", (cx, cy + dy, 0.66), (2.45, 0.96, 1.0), mat, "containers", 1)
    for x in (-0.9, -0.45, 0.0, 0.45, 0.9):
        box("Container rib", (cx + x, cy + dy - 0.49 * (1 if k == 0 else -1), 0.66), (0.05, 0.03, 0.96),
            mat, "containers", 1)
    box("Container doors", (cx + 1.235, cy + dy, 0.66), (0.03, 0.86, 0.92), dark_steel, "containers", 1)
top = box("Container", (cx + 0.2, cy + 0.05, 1.67), (2.45, 0.96, 1.0), army_green, "containers", 2, rotation=0.13)
askew(top, 0.02)
box("Window hole", (cx - 0.4, cy - 0.99, 0.75), (0.5, 0.04, 0.38), dark_steel, "containers", 1)
for z in (0.66, 0.84):
    askew(box("Window board", (cx - 0.4, cy - 1.02, z), (0.62, 0.04, 0.09), timber, "containers", 1), 0.12)
box("Cut door", (cx + 0.55, cy - 0.99, 0.6), (0.42, 0.04, 0.8), timber, "containers", 1)
for x in (-1.1, 1.0):
    askew(box("Lean-to post", (cx + x, cy - 1.55, 0.55), (0.07, 0.07, 1.1), timber, "containers", 1))
for k, (x, mat) in enumerate(((-0.75, rust), (0.0, galvanised), (0.7, rust_orange))):
    sheet = box("Lean-to sheet", (cx + x, cy - 1.3, 1.12), (0.78, 0.75, 0.04), mat, "containers", 2)
    sheet.rotation_euler.x = -0.32 + rng.uniform(-0.05, 0.05)
    askew(sheet, 0.03)
box("Ladder", (cx - 1.25, cy + 0.15, 1.05), (0.04, 0.32, 1.8), dark_steel, "containers", 1)

# Quonset hangar of corrugated steel, one patch of rusty sheet and a door
# that came off something else.
qx, qy, qr = -1.0, 1.25, 1.05
box("Foundation hangar", (qx, qy, 0.08), (2.3, 2.9, 0.16), concrete, "hangar", 0, foundation=True)
shell = arc(qx, 0.16, qr, 0, math.pi, 12)
prism("Hangar shell", shell, qy - 1.35, qy + 1.35, galvanised, "hangar", 1, along_y=True)
patch_arc = arc(qx, 0.16, qr + 0.025, 0.75, 1.45, 3) + arc(qx, 0.16, qr - 0.01, 1.45, 0.75, 3)
prism("Hangar patch", patch_arc, qy - 0.3, qy + 0.55, rust, "hangar", 2, along_y=True)
patch_arc = arc(qx, 0.16, qr + 0.025, 2.0, 2.6, 3) + arc(qx, 0.16, qr - 0.01, 2.6, 2.0, 3)
prism("Hangar patch", patch_arc, qy + 0.6, qy + 1.3, faded_blue, "hangar", 2, along_y=True)
askew(box("Hangar door", (qx, qy - 1.37, 0.62), (1.05, 0.05, 0.95), rust_orange, "hangar", 1), 0.03)
for x in (-0.5, 0.5):
    box("Hangar vent", (qx + x * 0.9, qy - 1.37, 0.95), (0.18, 0.05, 0.18), dark_steel, "hangar", 1)

# Solar array on scaffold legs: one panel gone, one replacement at the wrong tilt.
for k in range(4):
    px, py = -3.9 + k * 0.62, 1.6
    group = f"solar{k}"
    box(f"Foundation {group}", (px, py, 0.05), (0.5, 0.5, 0.1), concrete, group, 0, foundation=True)
    for dy, h in ((0.18, 0.55), (-0.18, 0.3)):
        askew(box("Solar leg", (px, py + dy, h / 2 + 0.1), (0.04, 0.04, h), galvanised, group, 1), 0.04)
    if k == 2:
        frame = box("Empty solar frame", (px, py, 0.55), (0.56, 0.62, 0.03), galvanised, group, 2)
        frame.rotation_euler.x = 0.55
        continue
    panel = box("Solar panel", (px, py, 0.55), (0.56, 0.62, 0.04), solar if k != 3 else solar_old, group, 2)
    panel.rotation_euler.x = 0.55 if k != 3 else 0.85
    askew(panel, 0.03)

# A small wind turbine on a home-made lattice mast, one blade not like the others.
tx, ty, mast = 0.15, 2.05, 2.9
box("Foundation turbine", (tx, ty, 0.06), (0.7, 0.7, 0.12), concrete, "turbine", 0, foundation=True)
feet = [(tx + 0.3 * math.cos(a), ty + 0.3 * math.sin(a)) for a in (0.3, 2.4, 4.5)]
for fx, fy in feet:
    beam("Mast leg", (fx, fy, 0.1), (tx, ty, mast), 0.05, galvanised, "turbine", 1)
for h in (0.8, 1.6, 2.3):
    t = (h - 0.1) / (mast - 0.1)
    ring = [(fx + (tx - fx) * t, fy + (ty - fy) * t) for fx, fy in feet]
    for a, b in zip(ring, ring[1:] + ring[:1]):
        beam("Mast brace", (*a, h), (*b, h), 0.03, rust, "turbine", 1)
box("Nacelle", (tx, ty + 0.05, mast + 0.05), (0.18, 0.5, 0.18), trim, "turbine", 2)
box("Tail fin", (tx, ty + 0.42, mast + 0.12), (0.02, 0.3, 0.22), rust_orange, "turbine", 2)
for k in range(3):
    angle = k * math.tau / 3 + 0.4
    blade = box("Blade", (tx + math.cos(angle) * 0.42, ty - 0.22, mast + 0.05 + math.sin(angle) * 0.42),
                (0.84, 0.03, 0.12), trim if k != 1 else rust_orange, "turbine", 2)
    blade.rotation_euler.y = -angle

# Water: a raised tank and salvaged IBC totes.
wx, wy = 0.05, -1.05
box("Foundation tank", (wx, wy, 0.06), (0.95, 0.95, 0.12), concrete, "tank", 0, foundation=True)
for dx, dy in ((-0.33, -0.33), (0.33, -0.33), (-0.33, 0.33), (0.33, 0.33)):
    askew(box("Tank leg", (wx + dx, wy + dy, 0.4), (0.06, 0.06, 0.6), timber, "tank", 1), 0.05)
box("Tank stand", (wx, wy, 0.72), (0.85, 0.85, 0.06), timber, "tank", 1)
cylinder("Water tank", (wx, wy, 1.2), 0.42, 0.9, tank_green, "tank", 2)
for x, y, z in ((-0.85, -1.45, 0.24), (-0.4, -1.5, 0.24), (-0.62, -1.47, 0.72)):
    askew(box("IBC tote", (x, y, z), (0.42, 0.42, 0.46), trim, "prop", 3), 0.04)
    box("IBC cage", (x, y, z + 0.235), (0.44, 0.44, 0.02), galvanised, "prop", 3)

# A dead tractor by the gate and a stack of tyres.
rx, ry = -1.6, -1.45
askew(box("Tractor body", (rx, ry, 0.42), (0.95, 0.42, 0.32), rust, "prop", 3), 0.04)
box("Tractor cab", (rx - 0.18, ry, 0.78), (0.42, 0.4, 0.42), rust_orange, "prop", 3)
for dx, r in ((-0.3, 0.27), (0.38, 0.17)):
    for dy in (-0.27, 0.27):
        cylinder("Tractor wheel", (rx + dx, ry + dy, r), r, 0.12, dark_steel, "prop", 3, axis="y")
for k in range(3):
    bpy.ops.mesh.primitive_torus_add(major_segments=10, minor_segments=4, location=(-0.95, 0.35, 0.07 + k * 0.13),
                                     major_radius=0.2, minor_radius=0.07)
    bpy.context.object.name = "Tyre"
    bpy.context.object.data.materials.append(dark_steel)
    tag(bpy.context.object, "prop", 3)

# Fence of whatever was to hand: posts at uneven spacing, sheets of three
# kinds at uneven heights, gaps patched with wire.
fence = [(YARD[0], YARD[2]), (YARD[1], YARD[2]), (YARD[1], -0.45), None, (YARD[1], 0.95), (YARD[1], YARD[3]),
         (YARD[0], YARD[3]), (YARD[0], YARD[2])]
for a, b in zip(fence, fence[1:]):
    if a is None or b is None:
        continue  # the gate onto the track
    length = math.dist(a, b)
    t = 0.0
    while t < length - 0.1:
        step = min(rng.uniform(0.55, 0.9), length - t)
        p = (a[0] + (b[0] - a[0]) * t / length, a[1] + (b[1] - a[1]) * t / length)
        q = (a[0] + (b[0] - a[0]) * (t + step) / length, a[1] + (b[1] - a[1]) * (t + step) / length)
        askew(box("Fence post", (p[0], p[1], 0.3), (0.06, 0.06, 0.6), timber, "prop", 3), 0.08)
        m = ((p[0] + q[0]) / 2, (p[1] + q[1]) / 2)
        if rng.random() < 0.75:
            h = rng.uniform(0.32, 0.5)
            sheet = box("Fence sheet", (m[0], m[1], h / 2 + 0.04), (step * 0.95, 0.03, h),
                        rng.choice((rust, galvanised, rust_orange, faded_blue)), "prop", 3,
                        rotation=math.atan2(q[1] - p[1], q[0] - p[0]))
            askew(sheet, 0.05)
        else:
            strip("Fence wire", p, q, 0.015, 0.35, 0.015, galvanised, stage=3)
        t += step

# The cart track, from the gate to the edge of the hex.
track = line_through(ccw(HEX), (YARD[1], 0.25), (1, 0))
strip("Cart track", (YARD[1] - 0.2, 0.25), track[1], 0.75, 0.02, 0.03, road, stage=0)

def area_of(polygon):
    return abs(sum(polygon[k - 1][0] * polygon[k][1] - polygon[k][0] * polygon[k - 1][1]
                   for k in range(len(polygon)))) / 2 if len(polygon) >= 3 else 0


# --- Fields -----------------------------------------------------------------
PLOT_U, PLOT_V, GAP = 3.3, 2.6, 0.32
kinds = (["orchard", "pasture", "tunnels", "tunnels", "fallow", "fallow"] + ["wheat"] * 3 + ["barley"] * 2
         + ["greens"] * 2 + ["young"] + ["ploughed"] * 2)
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
    if kind == "fallow":
        # Left to go wild: scrub and the odd sapling.
        for k in range(9):
            x, y = rng.uniform(min(xs), max(xs)), rng.uniform(min(ys), max(ys))
            if inside(inner, (x, y), 0.1):
                bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=1, radius=rng.uniform(0.12, 0.24), location=(x, y, 0.1))
                bpy.context.object.name = "Scrub"
                bpy.context.object.data.materials.append(weeds)
                tag(bpy.context.object, "prop", 3)
        continue
    if kind == "tunnels":
        # Polytunnels along the field, their film patched where it tore.
        lo = min(ys) if along_u else min(xs)
        hi = max(ys) if along_u else max(xs)
        t = lo + 0.5
        while t < hi - 0.4:
            span = line_through(ccw(inner), (0, t) if along_u else (t, 0), direction)
            if span and math.dist(*span) > 1.2:
                # Ground group: a long tunnel bends with the field instead of floating over a dip.
                axis = 0 if along_u else 1
                lo_t, hi_t = sorted((span[0][axis] + 0.1, span[1][axis] - 0.1))
                prism("Tunnel film", arc(t, 0.04, 0.38, 0, math.pi, 8), lo_t, hi_t, tunnel_film, "ground", 1,
                      along_y=not along_u)
                for k in range(2):
                    at = rng.uniform(lo_t + 0.2, hi_t - 0.5)
                    piece = arc(t, 0.04, 0.395, 1.1, 2.0, 2) + arc(t, 0.04, 0.37, 2.0, 1.1, 2)
                    prism("Tunnel patch", piece, at, at + 0.3, tunnel_patch, "ground", 1, along_y=not along_u)
            t += 0.95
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
            # Rows come up patchy: hand sowing and failed seed leave gaps.
            (ax, ay), (bx2, by2) = span
            length = math.dist(span[0], span[1])
            s0 = 0.0
            while s0 < length:
                s1 = min(length, s0 + rng.uniform(0.8, 2.6))
                if rng.random() < 0.85:
                    strip(f"Row {kind}", (ax + (bx2 - ax) * s0 / length, ay + (by2 - ay) * s0 / length),
                          (ax + (bx2 - ax) * s1 / length, ay + (by2 - ay) * s1 / length), width, 0.05, height, row)
                s0 = s1 + rng.uniform(0.0, 0.25)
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
bpy.context.view_layer.objects.active = bpy.data.objects["Hangar shell"]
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
