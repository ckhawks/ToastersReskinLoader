# Builds the Santa hat (hat id 17) and Santa beard (hat id 18).
# Headless:
#   blender -b --python tools/hats/santa.py -- <out_dir>
# Writes santa_hat.fbx / santa_beard.fbx (+ .blend) into out_dir. Copy the FBX files to
# "Assets/Toaster's Rink/hats/" in the hats Unity project and rebuild the hats bundle
# (LZMA, i.e. BuildAssetBundleOptions.None, target StandaloneWindows).
# Same frame as the other FBX hats: Z up, front is -Y. Fitted with tools/hats/test_head.py:
# the hat sits on the helmet at YOffset 3.1, the beard is placed for the default 3.7.
# (face front at y ~ -0.147, chin at z ~ -0.37, eyes at z ~ -0.18 at 3.7).

import bpy, bmesh, math, os, sys
from mathutils import Vector

OUT_DIR = sys.argv[sys.argv.index("--") + 1]

RED = (0.78, 0.04, 0.05)
WHITE = (0.95, 0.95, 0.93)


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def mat(name, rgb, rough=0.9):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*rgb, 1.0)
    b.inputs["Roughness"].default_value = rough
    m.diffuse_color = (*rgb, 1.0)
    return m


def finish(name, out_name):
    for o in bpy.context.scene.objects:
        o.select_set(o.type == 'MESH')
    meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH']
    bpy.context.view_layer.objects.active = meshes[0]
    bpy.ops.object.join()
    obj = bpy.context.active_object
    obj.name = name
    obj.data.name = name
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    bpy.ops.object.shade_smooth()
    blend = os.path.join(OUT_DIR, out_name + ".blend")
    fbx = os.path.join(OUT_DIR, out_name + ".fbx")
    bpy.ops.wm.save_as_mainfile(filepath=blend)
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=False, object_types={'MESH'}, apply_unit_scale=True, mesh_smooth_type='FACE')
    ws = [obj.matrix_world @ Vector(c) for c in obj.bound_box]
    print("M", out_name,
          [round(min(v[i] for v in ws), 3) for i in range(3)],
          [round(max(v[i] for v in ws), 3) for i in range(3)],
          "verts", len(obj.data.vertices),
          "tris", sum(len(p.vertices) - 2 for p in obj.data.polygons))


def sphere(loc, radius, scale, material, segments=14, rings=8):
    bpy.ops.mesh.primitive_uv_sphere_add(segments=segments, ring_count=rings, radius=radius, location=loc)
    o = bpy.context.active_object
    o.scale = scale
    o.data.materials.append(material)
    return o


# ==================== SANTA HAT ====================

def build_hat():
    reset()
    red = mat("SantaRed", RED)
    white = mat("SantaWhite", WHITE)

    # Body: rings swept along a bezier that rises, then flops over to the side
    p0 = Vector((0.0, 0.0, 0.04))
    p1 = Vector((0.0, 0.03, 0.40))
    p2 = Vector((0.18, 0.06, 0.25))
    rings = 14
    seg = 18
    base_r = 0.138

    def point(t):
        return (1 - t) ** 2 * p0 + 2 * (1 - t) * t * p1 + t ** 2 * p2

    def tangent(t):
        return (2 * (1 - t) * (p1 - p0) + 2 * t * (p2 - p1)).normalized()

    bm = bmesh.new()
    ring_verts = []
    for i in range(rings + 1):
        t = i / rings
        c = point(t)
        tan = tangent(t)
        side = tan.cross(Vector((0, -1, 0)))
        if side.length < 1e-4:
            side = Vector((1, 0, 0))
        side.normalize()
        up = side.cross(tan).normalized()
        r = base_r * (1 - t) ** 1.15 + 0.012
        verts = []
        for j in range(seg):
            a = 2 * math.pi * j / seg
            verts.append(bm.verts.new(c + side * (math.cos(a) * r) + up * (math.sin(a) * r)))
        ring_verts.append(verts)
    for i in range(rings):
        a, b = ring_verts[i], ring_verts[i + 1]
        for j in range(seg):
            k = (j + 1) % seg
            bm.faces.new((a[j], a[k], b[k], b[j]))
    bm.faces.new(list(reversed(ring_verts[0])))
    bm.faces.new(ring_verts[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new("SantaBody")
    bm.to_mesh(me)
    bm.free()
    body = bpy.data.objects.new("SantaBody", me)
    bpy.context.collection.objects.link(body)
    body.data.materials.append(red)

    # Fur brim around the base
    bpy.ops.mesh.primitive_torus_add(major_radius=0.142, minor_radius=0.036, major_segments=28, minor_segments=10, location=(0, 0, 0.036))
    brim = bpy.context.active_object
    brim.scale = (1.0, 1.0, 0.95)
    brim.data.materials.append(white)

    # Pom-pom on the flopped tip
    sphere(tuple(point(1.0)), 0.048, (1, 1, 1), white)

    finish("SantaHat", "santa_hat")


# ==================== SANTA BEARD ====================

BEARD_Y_OFFSET = 3.7  # HatDefinition default; the puffs below are laid out for it


def head_to_hat(x, y, z):
    # Head .blend space (front +Y, z 0 = bottom of the head) -> hat space at BEARD_Y_OFFSET
    return (-x / 10.0, -y / 10.0, (z - BEARD_Y_OFFSET) / 10.0)


def puff(x, y, z, r, scale, material):
    # Position and radius in head units (the head is ~2.8 wide, 3.56 tall)
    return sphere(head_to_hat(x, y, z), r / 10.0, scale, material)


def build_beard():
    reset()
    white = mat("BeardWhite", WHITE)
    # Measured on the official head mesh: the face front is y ~0.81 at the chin (z 0),
    # 1.26 at the mouth (z 1.0), 1.44 at z 1.5, and the jaw tapers to x ~0.8 at the bottom.

    # Jaw line: puffs on an arc hugging the lower face, rising up the cheeks at the sides
    count = 11
    for i in range(count):
        a = math.radians(-82 + 164 * i / (count - 1))
        side = 1.0 - math.cos(a)
        x = 0.98 * math.sin(a)
        y = 0.25 + 0.85 * math.cos(a)
        z = 0.30 + 1.35 * side ** 0.8
        r = 0.46 - 0.16 * side
        puff(x, y, z, r, (1.0, 0.85, 1.0), white)

    # Fill over the mouth and chin, under the mustache
    puff(0.0, 1.0, 0.55, 0.42, (1.2, 0.8, 1.0), white)
    puff(-0.45, 0.9, 0.55, 0.36, (1.0, 0.8, 1.0), white)
    puff(0.45, 0.9, 0.55, 0.36, (1.0, 0.8, 1.0), white)

    # The part that hangs below the chin onto the chest, narrowing to a point
    puff(0.0, 0.85, -0.2, 0.55, (1.15, 0.8, 1.0), white)
    puff(-0.5, 0.72, -0.1, 0.45, (1.0, 0.8, 1.0), white)
    puff(0.5, 0.72, -0.1, 0.45, (1.0, 0.8, 1.0), white)
    puff(-0.32, 0.78, -0.65, 0.4, (1.0, 0.8, 1.0), white)
    puff(0.32, 0.78, -0.65, 0.4, (1.0, 0.8, 1.0), white)
    puff(0.0, 0.8, -0.85, 0.42, (1.0, 0.8, 1.0), white)
    puff(0.0, 0.72, -1.3, 0.3, (1.0, 0.8, 1.0), white)

    # Sideburns up to the helmet straps
    for sx in (-1, 1):
        puff(sx * 1.12, 0.3, 1.95, 0.3, (0.7, 1.0, 1.8), white)

    # Mustache: two drooping puffs just under the nose
    for sx in (-1, 1):
        o = puff(sx * 0.45, 1.33, 0.98, 0.42, (1.25, 0.55, 0.5), white)
        o.rotation_euler = (0, math.radians(sx * 18), 0)

    finish("SantaBeard", "santa_beard")


build_hat()
build_beard()
