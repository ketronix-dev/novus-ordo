"""Build the farm asset with: blender -b --python assets/models/create_farm.py"""
import bpy
import bmesh
import math
import json
from mathutils import Vector
from pathlib import Path

out = Path(__file__).resolve().parent
bpy.ops.object.select_all(action="SELECT")
bpy.ops.object.delete(use_global=False)


def material(name, color, roughness=0.85):
    mat = bpy.data.materials.new(name)
    mat.diffuse_color = (*color, 1)
    mat.use_nodes = True
    shader = mat.node_tree.nodes.get("Principled BSDF")
    shader.inputs["Base Color"].default_value = (*color, 1)
    shader.inputs["Roughness"].default_value = roughness
    return mat


plaster = material("Warm lime plaster", (0.72, 0.64, 0.48))
timber = material("Weathered timber", (0.22, 0.12, 0.065))
roof = material("Terracotta roof", (0.40, 0.12, 0.065))
roof_trim = material("Roof ridge", (0.27, 0.075, 0.035))
stone = material("Foundation stone", (0.34, 0.31, 0.25))
soil = material("Ploughed earth", (0.27, 0.16, 0.085))
furrow = material("Raised furrows", (0.36, 0.22, 0.11))
wheat = material("Wheat", (0.64, 0.52, 0.21))
window = material("Window glass", (0.13, 0.19, 0.19), 0.5)


def box(name, location, size, mat):
    bpy.ops.mesh.primitive_cube_add(size=1, location=location)
    obj = bpy.context.object
    obj.name = name
    obj.dimensions = size
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    obj.data.materials.append(mat)
    return obj


def beam(name, a, b, width, mat):
    delta = Vector(b) - Vector(a)
    obj = box(name, (Vector(a) + Vector(b)) / 2, (width, width, delta.length), mat)
    obj.rotation_euler = delta.to_track_quat("Z", "Y").to_euler()
    return obj


def mesh(name, vertices, faces, mat):
    data = bpy.data.meshes.new(name)
    data.from_pydata(vertices, [], faces)
    data.update()
    obj = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(obj)
    obj.data.materials.append(mat)
    return obj


# Dimensions are world units; the farm occupies most of a 17.3-unit hex.
box("Stone foundation", (-2.0, 0, 0.16), (4.4, 3.2, 0.32), stone)
box("Farmhouse walls", (-2.0, 0, 1.38), (4.1, 2.9, 2.15), plaster)
mesh("Gable ends", [
    (-4.05, -1.45, 2.455), (-4.05, 1.45, 2.455), (-4.05, 0, 3.65),
    (0.05, -1.45, 2.455), (0.05, 1.45, 2.455), (0.05, 0, 3.65),
], [(0, 1, 2), (5, 4, 3)], plaster)
mesh("Roof", [
    (-4.32, -1.72, 2.36), (0.32, -1.72, 2.36),
    (-4.32, 0, 3.78), (0.32, 0, 3.78),
    (-4.32, 1.72, 2.36), (0.32, 1.72, 2.36),
    (-4.32, -1.72, 2.28), (0.32, -1.72, 2.28),
    (-4.32, 0, 3.70), (0.32, 0, 3.70),
    (-4.32, 1.72, 2.28), (0.32, 1.72, 2.28),
], [(0, 1, 3, 2), (2, 3, 5, 4), (6, 8, 9, 7), (8, 10, 11, 9),
    (0, 6, 7, 1), (4, 5, 11, 10), (0, 2, 8, 6), (2, 4, 10, 8),
    (1, 7, 9, 3), (3, 9, 11, 5)], roof)
beam("Ridge cap", (-4.35, 0, 3.78), (0.35, 0, 3.78), 0.11, roof_trim)
box("Chimney", (-3.1, 0.6, 3.25), (0.42, 0.42, 1.25), stone)
box("Chimney cap", (-3.1, 0.6, 3.90), (0.54, 0.54, 0.12), stone)

# Front faces negative Y, visible from the usual oblique camera.
box("Barn door", (-1.25, -1.47, 1.08), (1.12, 0.10, 1.52), timber)
beam("Door cross brace", (-1.78, -1.54, 0.37), (-0.72, -1.54, 1.76), 0.075, furrow)
for x in (-3.25,):
    box("Window recess", (x, -1.48, 1.48), (0.72, 0.11, 0.72), timber)
    box("Window glass", (x, -1.55, 1.48), (0.53, 0.04, 0.53), window)
    box("Window mullion vertical", (x, -1.58, 1.48), (0.055, 0.04, 0.58), timber)
    box("Window mullion horizontal", (x, -1.58, 1.48), (0.58, 0.04, 0.055), timber)
for x in (-3.97, -2.05, -0.03):
    box("Wall post", (x, -1.47, 1.38), (0.13, 0.12, 2.15), timber)
box("Wall sill", (-2.0, -1.47, 0.40), (4.1, 0.12, 0.14), timber)
box("Wall beam", (-2.0, -1.47, 2.35), (4.1, 0.12, 0.14), timber)
house_parts = set(bpy.context.scene.objects)

# Separate field and fence pieces keep the asset useful without a terrain slab.
box("Field earth", (3.1, 0.8, 0.05), (5.2, 8.0, 0.10), soil)
for i in range(7):
    x = 1.05 + i * 0.68
    box("Furrow", (x, 0.8, 0.13), (0.40, 7.7, 0.15), furrow)
    for j in range(10):
        y = -2.55 + j * 0.72
        # Crossed flat sheaves read as crops without textures.
        for angle in (0, math.pi / 2):
            crop = box("Wheat sheaf", (x, y, 0.34), (0.28, 0.045, 0.38), wheat)
            crop.rotation_euler.z = angle
for x in (0.35, 1.65, 2.95, 4.25, 5.75):
    box("Fence post", (x, -3.34, 0.48), (0.12, 0.12, 0.96), timber)
for z in (0.37, 0.72):
    box("Fence rail", (3.05, -3.34, z), (5.5, 0.09, 0.10), timber)

# Outbuilding behind the house, with a lower pitched roof and broad doors.
box("Barn foundation", (-2.7, 4.05, 0.13), (4.0, 2.65, 0.26), stone)
box("Barn walls", (-2.7, 4.05, 1.10), (3.8, 2.45, 1.95), timber)
for x in (-4.45, -3.95, -3.45, -2.95, -2.45, -1.95, -1.45, -0.95):
    box("Barn plank", (x, 2.81, 1.10), (0.035, 0.04, 1.85), furrow)
mesh("Barn roof", [
    (-4.8, 2.62, 2.05), (-0.6, 2.62, 2.05),
    (-4.8, 4.05, 3.04), (-0.6, 4.05, 3.04),
    (-4.8, 5.48, 2.05), (-0.6, 5.48, 2.05),
    (-4.8, 2.62, 1.98), (-0.6, 2.62, 1.98),
    (-4.8, 4.05, 2.97), (-0.6, 4.05, 2.97),
    (-4.8, 5.48, 1.98), (-0.6, 5.48, 1.98),
], [(0, 1, 3, 2), (2, 3, 5, 4), (6, 8, 9, 7), (8, 10, 11, 9),
    (0, 6, 7, 1), (4, 5, 11, 10), (0, 2, 8, 6), (2, 4, 10, 8),
    (1, 7, 9, 3), (3, 9, 11, 5)], roof)
mesh("Barn gables", [
    (-4.60, 2.825, 2.075), (-4.60, 5.275, 2.075), (-4.60, 4.05, 2.92),
    (-0.80, 2.825, 2.075), (-0.80, 5.275, 2.075), (-0.80, 4.05, 2.92),
], [(0, 1, 2), (5, 4, 3)], timber)
box("Barn double doors", (-2.7, 2.79, 0.90), (1.65, 0.12, 1.55), roof_trim)
box("Door seam", (-2.7, 2.72, 0.90), (0.06, 0.04, 1.5), timber)
beam("Left door brace", (-3.48, 2.70, 0.20), (-2.73, 2.70, 1.57), 0.07, furrow)
beam("Right door brace", (-1.92, 2.70, 0.20), (-2.67, 2.70, 1.57), 0.07, furrow)
barn_parts = set(bpy.context.scene.objects) - house_parts
barn_parts = {obj for obj in barn_parts if obj.name.startswith(("Barn", "Door seam", "Left door", "Right door"))}

# Yard and kitchen garden on the other side of the house.
path = material("Packed earth", (0.43, 0.34, 0.23))
garden = material("Garden foliage", (0.25, 0.38, 0.12))
hay = material("Hay bales", (0.65, 0.48, 0.20))
box("Farmyard", (-2.4, 2.0, 0.035), (5.7, 1.55, 0.07), path)
box("Doorstep", (-1.25, -1.82, 0.12), (1.35, 0.55, 0.24), stone)
box("Kitchen garden", (-3.1, -4.3, 0.05), (4.1, 2.4, 0.10), soil)
for row in range(4):
    y = -5.14 + row * 0.56
    box("Garden bed", (-3.1, y, 0.12), (3.95, 0.38, 0.13), furrow)
    for col in range(6):
        x = -4.7 + col * 0.62
        box("Garden plants", (x, y, 0.24), (0.30, 0.28, 0.19), garden)
for x in (-5.25, -3.9, -2.55, -1.2, -0.95):
    box("Garden fence post", (x, -5.6, 0.42), (0.11, 0.11, 0.84), timber)
for z in (0.30, 0.62):
    box("Garden fence rail", (-3.1, -5.6, z), (4.4, 0.08, 0.09), timber)

for x, y in ((-5.55, 0.4), (-5.55, 1.35), (-5.55, 2.3)):
    box("Hay bale", (x, y, 0.36), (0.78, 0.72, 0.72), hay)
    for offset in (-0.22, 0.22):
        box("Bale binding", (x, y + offset, 0.725), (0.80, 0.04, 0.02), timber)
for x, y in ((-0.7, -1.9), (-0.15, -2.15)):
    bpy.ops.mesh.primitive_cylinder_add(vertices=8, radius=0.25, depth=0.64, location=(x, y, 0.32))
    bpy.context.object.name = "Wooden barrel"
    bpy.context.object.data.materials.append(timber)
    for z in (0.13, 0.51):
        bpy.ops.mesh.primitive_torus_add(major_segments=8, minor_segments=4,
                                       location=(x, y, z), major_radius=0.245, minor_radius=0.025)
        bpy.context.object.name = "Barrel hoop"
        bpy.context.object.data.materials.append(stone)

# Subdivide broad ground pieces so their vertices can follow curved terrain.
for obj in bpy.context.scene.objects:
    if obj.name.startswith(("Field earth", "Furrow", "Farmyard", "Kitchen garden", "Garden bed",
                            "Fence rail", "Garden fence rail")):
        bm = bmesh.new()
        bm.from_mesh(obj.data)
        bmesh.ops.subdivide_edges(bm, edges=list(bm.edges), cuts=6, use_grid_fill=True)
        bm.to_mesh(obj.data)
        bm.free()

# Keep rigid buildings and individual props separate for terrain placement.
parts = []
bpy.context.view_layer.update()
for obj in bpy.context.scene.objects:
    if obj.type != "MESH":
        continue
    obj.data.calc_loop_triangles()
    mat = obj.data.materials[0]
    group = "house" if obj in house_parts else "barn" if obj in barn_parts else "ground" if obj.name.startswith(
        ("Field earth", "Furrow", "Farmyard", "Kitchen garden", "Garden bed",
         "Fence rail", "Garden fence rail")) else "prop"
    points = [obj.matrix_world @ v.co for v in obj.data.vertices]
    if obj.name.startswith(("Roof", "Barn roof", "Ridge cap", "Chimney", "Gable", "Barn gables")):
        stage = 2
    elif group in ("house", "barn") and not obj.name.startswith(("Stone foundation", "Barn foundation")):
        stage = 1
    elif group == "ground" or obj.name.startswith(("Stone foundation", "Barn foundation")):
        stage = 0
    else:
        stage = 3
    parts.append({
        "group": group,
        "stage": stage,
        "foundation": obj.name.startswith(("Stone foundation", "Barn foundation")),
        "anchor": [obj.location.x, -obj.location.y],
        "color": list(mat.diffuse_color[:3]),
        "roughness": mat.roughness,
        "vertices": [[v.x, v.z, -v.y] for v in points],
        "triangles": [list(t.vertices) for t in obj.data.loop_triangles],
    })
(out / "farm.json").write_text(json.dumps(parts, separators=(",", ":")))

# Group everything into one object with material slots for convenient import.
bpy.ops.object.select_all(action="SELECT")
bpy.context.view_layer.objects.active = bpy.data.objects["Farmhouse walls"]
bpy.ops.object.convert(target="MESH")
bpy.ops.object.join()
farm = bpy.context.object
farm.name = "Farm"
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
assert len(farm.data.polygons) < 12000
bpy.context.preferences.filepaths.save_version = 0
bpy.ops.wm.save_as_mainfile(filepath=str(out / "farm.blend"))
bpy.ops.export_scene.gltf(filepath=str(out / "farm.glb"), export_format="GLB",
                          use_selection=True, export_apply=True)

# Preview is not part of the exported asset.
world = bpy.context.scene.world
world.color = (0.32, 0.32, 0.32)
bpy.ops.object.light_add(type="AREA", location=(-4, -6, 10))
bpy.context.object.data.energy = 1200
bpy.context.object.data.shape = "DISK"
bpy.context.object.data.size = 7
bpy.ops.object.camera_add(location=(11, -15, 12))
camera = bpy.context.object
camera.rotation_euler = (Vector((0.4, 0, 0.8)) - camera.location).to_track_quat("-Z", "Y").to_euler()
camera.data.type = "ORTHO"
camera.data.ortho_scale = 19
scene = bpy.context.scene
scene.camera = camera
scene.render.engine = "CYCLES"
scene.cycles.samples = 32
scene.render.resolution_x = 1000
scene.render.resolution_y = 800
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = "PNG"
scene.render.filepath = str(out / "farm-preview.png")
bpy.ops.render.render(write_still=True)
print(f"FARM_OK vertices={len(farm.data.vertices)} polygons={len(farm.data.polygons)}")
