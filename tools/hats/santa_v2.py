# Sculpted Santa variants: a bushy metaball beard and a floppy hat with folds and fur.
# Headless:
#   blender -b --python tools/hats/santa_v2.py -- <out_dir>
# Writes santa_beard_full.fbx and santa_hat_floppy.fbx (+ .blend). build_beard's hang_length
# makes it longer (1.6 was tried as a long variant and dropped).
# Beards are laid out in head .blend units (front +Y, z 0 = bottom of the head; measured face
# front y ~0.81 at the chin, 1.26 at the mouth, 1.44 at z 1.5) and converted to hat space for
# the default 3.7 offset. The hat is built in hat space for YOffset 3.1, like santa_hat.
# Preview with tools/hats/test_head.py.

import bpy, bmesh, math, os, random, sys
from mathutils import Vector, Matrix, noise

OUT_DIR = sys.argv[sys.argv.index("--") + 1]

RED = (0.78, 0.04, 0.05)
WHITE = (0.95, 0.95, 0.93)
BEARD_Y_OFFSET = 3.7
HAT_TILT_BACK_DEG = 12.0
HAT_SHIFT_BACK = 0.03  # hat units toward +Y (the back of the head)
HEAD_TO_HAT = Matrix.Scale(0.1, 4) @ Matrix.Rotation(math.pi, 4, 'Z') @ Matrix.Translation((0, 0, -BEARD_Y_OFFSET))


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def mat(name, rgb, rough=0.95):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*rgb, 1.0)
    b.inputs["Roughness"].default_value = rough
    m.diffuse_color = (*rgb, 1.0)
    return m


# ---------- metaball helpers ----------

def new_meta(name, resolution):
    mb = bpy.data.metaballs.new(name)
    mb.resolution = resolution
    mb.render_resolution = resolution
    mb.threshold = 0.6
    obj = bpy.data.objects.new(name, mb)
    bpy.context.collection.objects.link(obj)
    return obj, mb


def ball(mb, co, radius, stiffness=2.0):
    e = mb.elements.new(type='BALL')
    e.co = co
    e.radius = radius
    e.stiffness = stiffness
    return e


def ellipsoid(mb, co, radius, size, rot=None, stiffness=2.0):
    e = mb.elements.new(type='ELLIPSOID')
    e.co = co
    e.radius = radius
    e.size_x, e.size_y, e.size_z = size
    if rot is not None:
        e.rotation = rot
    e.stiffness = stiffness
    return e


def meta_to_mesh(obj, name):
    bpy.context.view_layer.objects.active = obj
    for o in bpy.context.scene.objects:
        o.select_set(o == obj)
    bpy.ops.object.convert(target='MESH')
    m = bpy.context.active_object
    m.name = name
    return m


def fluff(obj, strength, scale, seed=0):
    # Low-frequency noise pushed along the normals, so the surface reads as soft hair, not a blob
    me = obj.data
    me.calc_loop_triangles()
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.normal_update()
    off = Vector((seed * 13.1, seed * 7.7, seed * 3.3))
    for v in bm.verts:
        n = noise.noise(v.co * scale + off)
        v.co += v.normal * n * strength
    bm.to_mesh(me)
    bm.free()


def decimate(obj, ratio):
    mod = obj.modifiers.new("Decimate", 'DECIMATE')
    mod.ratio = ratio
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.modifier_apply(modifier=mod.name)


def decimate_to(obj, target_tris):
    tris = sum(len(p.vertices) - 2 for p in obj.data.polygons)
    if tris > target_tris:
        decimate(obj, target_tris / tris)


def export(name, out_name):
    meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH']
    for o in bpy.context.scene.objects:
        o.select_set(o.type == 'MESH')
    bpy.context.view_layer.objects.active = meshes[0]
    if len(meshes) > 1:
        bpy.ops.object.join()
    obj = bpy.context.active_object
    obj.name = name
    obj.data.name = name
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    # Low-poly geometry, smooth shaded
    bpy.ops.object.shade_smooth()
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT_DIR, out_name + ".blend"))
    bpy.ops.export_scene.fbx(filepath=os.path.join(OUT_DIR, out_name + ".fbx"), use_selection=False, object_types={'MESH'}, apply_unit_scale=True, mesh_smooth_type='FACE')
    ws = [obj.matrix_world @ Vector(c) for c in obj.bound_box]
    print("M", out_name,
          [round(min(v[i] for v in ws), 3) for i in range(3)],
          [round(max(v[i] for v in ws), 3) for i in range(3)],
          "verts", len(obj.data.vertices),
          "tris", sum(len(p.vertices) - 2 for p in obj.data.polygons))


# ==================== BEARDS ====================

# Chest front (head units) below the chin, measured on the official torso placed as in Player Mesh
CHEST_FRONT = [(0.0, 0.81), (-0.27, 0.96), (-0.5, 1.18), (-0.83, 1.51), (-1.17, 1.83), (-1.5, 2.05), (-2.17, 2.04), (-2.5, 1.9), (-3.17, 1.62)]


def chest_y(z):
    pts = CHEST_FRONT
    if z >= pts[0][0]:
        return pts[0][1]
    for (z0, y0), (z1, y1) in zip(pts, pts[1:]):
        if z1 <= z <= z0:
            return y0 + (y1 - y0) * (z0 - z) / (z0 - z1)
    return pts[-1][1]


def beard_core(mb, hang_length):
    # A Santa beard: bushy and wide, ear to ear, with a broad rounded bottom
    # Jaw line, hugging the lower face and bulging out past the cheeks
    count = 17
    for i in range(count):
        a = math.radians(-86 + 172 * i / (count - 1))
        side = 1.0 - math.cos(a)
        x = 1.2 * math.sin(a)
        y = 0.2 + 1.0 * math.cos(a)
        z = 0.25 + 1.45 * side ** 0.8
        ball(mb, (x, y, z), 0.85 - 0.25 * side)
    # Over the mouth and chin
    ball(mb, (0.0, 1.12, 0.55), 0.78)
    ball(mb, (-0.6, 1.0, 0.5), 0.7)
    ball(mb, (0.6, 1.0, 0.5), 0.7)
    # Sideburns up to the helmet straps
    for sx in (-1, 1):
        ellipsoid(mb, (sx * 1.15, 0.3, 1.95), 0.48, (0.6, 0.85, 1.6))

    # Hanging part: filled row by row across its width, draped over the chest. It stays wide
    # and only narrows a little before the rounded bottom.
    rows = max(3, int(hang_length / 0.28))
    half_w = 1.25
    for k in range(rows + 1):
        t = k / rows
        z = 0.1 - hang_length * t
        w = half_w * (1.0 - 0.3 * t ** 2)
        n = max(2, int(math.ceil(2 * w / 0.42)))
        for j in range(n + 1):
            x = -w + 2 * w * j / n
            edge = (x / half_w) ** 2
            y = chest_y(z) + 0.3 - 0.18 * edge
            ball(mb, (x, y, z), 0.6 - 0.12 * edge - 0.1 * t)

    # Broad U-shaped bottom
    w_end = half_w * 0.7
    z_end = 0.1 - hang_length
    for j in range(9):
        a = math.radians(-80 + 160 * j / 8)
        x = w_end * math.sin(a)
        z = z_end - 0.45 * math.cos(a)
        y = chest_y(z) + 0.26 - 0.15 * (x / half_w) ** 2
        ball(mb, (x, y, z), 0.5)


def mustache(mb):
    # Two swept puffs from under the nose, curling up at the ends
    for sx in (-1, 1):
        for k in range(10):
            t = k / 9
            x = sx * (0.12 + 0.78 * t)
            z = 1.0 - 0.18 * math.sin(t * math.pi * 0.9) + 0.35 * t ** 3
            y = 1.42 - 0.38 * t ** 1.5
            ball(mb, (x, y, z), 0.36 - 0.14 * t, stiffness=2.5)


def build_beard(out_name, name, hang_length, seed):
    reset()
    white = mat("BeardWhite", WHITE)
    obj, mb = new_meta("Beard", 0.09)
    beard_core(mb, hang_length)
    mobj, mmb = new_meta("Mustache", 0.07)
    mustache(mmb)
    beard = meta_to_mesh(obj, "BeardMesh")
    must = meta_to_mesh(mobj, "MustacheMesh")
    fluff(beard, 0.09, 2.2, seed)
    fluff(must, 0.05, 3.0, seed + 1)
    for o in (beard, must):
        o.data.materials.clear()
        o.data.materials.append(white)
        o.matrix_world = HEAD_TO_HAT @ o.matrix_world
    decimate_to(beard, 420)
    decimate_to(must, 90)
    export(name, out_name)


# ==================== FLOPPY HAT ====================

def build_floppy_hat():
    reset()
    red = mat("SantaRed", RED)
    white = mat("SantaWhite", WHITE)

    # Body: swept rings with fabric folds, the tip flopping down the back (+Y is the back),
    # a little off to one side
    p0 = Vector((0.0, 0.0, 0.035))
    p1 = Vector((0.0, 0.03, 0.30))
    p2 = Vector((0.04, 0.20, 0.40))
    p3 = Vector((0.07, 0.31, 0.19))

    def point(t):
        return ((1 - t) ** 3) * p0 + 3 * ((1 - t) ** 2) * t * p1 + 3 * (1 - t) * (t ** 2) * p2 + (t ** 3) * p3

    def tangent(t):
        d = 3 * ((1 - t) ** 2) * (p1 - p0) + 6 * (1 - t) * t * (p2 - p1) + 3 * (t ** 2) * (p3 - p2)
        return d.normalized()

    rings = 9
    seg = 8
    base_r = 0.138
    bm = bmesh.new()
    ring_verts = []
    prev_side = Vector((1, 0, 0))
    for i in range(rings + 1):
        t = i / rings
        c = point(t)
        tan = tangent(t)
        # Parallel transport the frame so the folds don't twist along the bend
        side = (prev_side - tan * prev_side.dot(tan)).normalized()
        prev_side = side
        up = tan.cross(side).normalized()
        r = base_r * (1 - t) ** 1.05 + 0.011
        verts = []
        for j in range(seg):
            a = 2 * math.pi * j / seg
            # Hand-made, not machined: uneven folds plus a low-frequency wobble
            p = c + side * math.cos(a) * r + up * math.sin(a) * r
            fold_amp = 0.06 + 0.05 * noise.noise(Vector((t * 3.0, j * 0.7, 1.3)))
            fold = 1.0 + fold_amp * math.sin(4 * a + 2.5 * t + 0.8) * math.sin(math.pi * min(t * 1.6, 1.0))
            sag = 1.0 + 0.12 * math.sin(math.pi * t) * max(0.0, math.cos(a))
            wobble = 1.0 + 0.09 * noise.noise(p * 14.0 + Vector((2.0, 5.0, 9.0)))
            rr = r * fold * sag * wobble
            verts.append(bm.verts.new(c + side * (math.cos(a) * rr) + up * (math.sin(a) * rr)))
        ring_verts.append(verts)
    for i in range(rings):
        a, b = ring_verts[i], ring_verts[i + 1]
        for j in range(seg):
            k = (j + 1) % seg
            bm.faces.new((a[j], a[k], b[k], b[j]))
    bm.faces.new(list(reversed(ring_verts[0])))
    bm.faces.new(ring_verts[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new("HatBody")
    bm.to_mesh(me)
    bm.free()
    body = bpy.data.objects.new("HatBody", me)
    bpy.context.collection.objects.link(body)
    body.data.materials.append(red)

    # Fur brim: a chunky low-poly ring, jittered so it reads as fur and sits slightly crooked
    bpy.ops.mesh.primitive_torus_add(major_radius=0.142, minor_radius=0.045, major_segments=12, minor_segments=5, location=(0, 0, 0.036))
    brim = bpy.context.active_object
    random.seed(3)
    for v in brim.data.vertices:
        ang = math.atan2(v.co.y, v.co.x)
        v.co.z += 0.007 * math.sin(ang + 0.6)
        v.co += Vector((random.uniform(-1, 1), random.uniform(-1, 1), random.uniform(-1, 1))) * 0.007
    brim.data.materials.append(white)

    # Lumpy, lopsided pom-pom
    tip = point(1.0)
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=1, radius=0.046, location=tuple(tip))
    pom = bpy.context.active_object
    random.seed(7)
    for v in pom.data.vertices:
        v.co *= random.uniform(0.85, 1.15)
    pom.scale = (1.0, 0.92, 1.08)
    pom.data.materials.append(white)

    # Worn tipped back on the head: lean the whole hat back around its base, then sit it a
    # little further back on the helmet
    tilt = Matrix.Translation((0.0, HAT_SHIFT_BACK, 0.0)) @ Matrix.Rotation(math.radians(-HAT_TILT_BACK_DEG), 4, 'X')
    for o in bpy.context.scene.objects:
        if o.type == 'MESH':
            o.matrix_world = tilt @ o.matrix_world

    export("SantaHatFloppy", "santa_hat_floppy")


build_beard("santa_beard_full", "SantaBeardFull", 1.0, 11)
build_floppy_hat()
