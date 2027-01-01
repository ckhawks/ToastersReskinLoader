# Jester hat in the style of the floppy Santa hat (santa_v2.py): three evenly spaced swept low-poly
# horns with uneven fabric folds, two-tone panels, a chunky crooked band, and lumpy bells on the tips.
# Headless:
#   blender -b --python tools/hats/jester_hat.py -- <out_dir> [plain|gem|points]
# Writes jester_hat.fbx (+ .blend). The optional front style adds a jewel on the band (gem) or a
# ring of pointed flaps with the jewel (points); it defaults to gem. Built in hat space for YOffset 3.1 (same as the Santa hat):
# front is -Y, +Y is the back of the head, the band sits at z ~0.035.
# Preview with tools/hats/test_head.py.

import bpy, bmesh, math, os, random, sys
from mathutils import Vector, Matrix, noise

ARGS = sys.argv[sys.argv.index("--") + 1:]
OUT_DIR = ARGS[0]
FRONT_STYLE = ARGS[1] if len(ARGS) > 1 else "gem"

RED = (0.78, 0.04, 0.05)
GOLD = (0.95, 0.66, 0.08)
BELL = (1.0, 0.80, 0.25)
HAT_TILT_BACK_DEG = 6.0
HAT_SHIFT_BACK = 0.02  # hat units toward +Y (the back of the head)


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def mat(name, rgb, rough=0.95, metal=0.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*rgb, 1.0)
    b.inputs["Roughness"].default_value = rough
    b.inputs["Metallic"].default_value = metal
    m.diffuse_color = (*rgb, 1.0)
    return m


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
    bpy.ops.object.shade_smooth()
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT_DIR, out_name + ".blend"))
    bpy.ops.export_scene.fbx(filepath=os.path.join(OUT_DIR, out_name + ".fbx"), use_selection=False, object_types={'MESH'}, apply_unit_scale=True, mesh_smooth_type='FACE')
    ws = [obj.matrix_world @ Vector(c) for c in obj.bound_box]
    print("M", out_name,
          [round(min(v[i] for v in ws), 3) for i in range(3)],
          [round(max(v[i] for v in ws), 3) for i in range(3)],
          "verts", len(obj.data.vertices),
          "tris", sum(len(p.vertices) - 2 for p in obj.data.polygons))


def bezier(p0, p1, p2, p3):
    def point(t):
        return ((1 - t) ** 3) * p0 + 3 * ((1 - t) ** 2) * t * p1 + 3 * (1 - t) * (t ** 2) * p2 + (t ** 3) * p3

    def tangent(t):
        d = 3 * ((1 - t) ** 2) * (p1 - p0) + 6 * (1 - t) * t * (p2 - p1) + 3 * (t ** 2) * (p3 - p2)
        return d.normalized()

    return point, tangent


def prong(name, materials, ctrl, base_r, seed, rings=9, seg=8, flat=0.82):
    # Same swept-ring construction as the Santa hat body: parallel-transported frame, uneven
    # folds, a sag on the underside of the bend, and a low-frequency wobble. The horn is a bit
    # flatter than round and split lengthwise into two coloured panels (seam along the top and
    # bottom). The base is left open since it's buried in the crown.
    point, tangent = bezier(*ctrl)
    bm = bmesh.new()
    ring_verts = []
    out = Vector((ctrl[3].x - ctrl[0].x, ctrl[3].y - ctrl[0].y, 0.0)).normalized()
    prev_side = Vector((0, 0, 1)).cross(out)
    for i in range(rings + 1):
        t = i / rings
        c = point(t)
        tan = tangent(t)
        side = (prev_side - tan * prev_side.dot(tan)).normalized()
        prev_side = side
        up = tan.cross(side).normalized()
        r = base_r * (1 - t) ** 1.05 + 0.010
        verts = []
        for j in range(seg):
            a = 2 * math.pi * j / seg
            p = c + side * math.cos(a) * r + up * math.sin(a) * r
            fold_amp = 0.06 + 0.05 * noise.noise(Vector((t * 3.0 + seed, j * 0.7, 1.3)))
            fold = 1.0 + fold_amp * math.sin(4 * a + 2.5 * t + 0.8 + seed) * math.sin(math.pi * min(t * 1.6, 1.0))
            down = max(0.0, -(side * math.cos(a) + up * math.sin(a)).z)
            sag = 1.0 + 0.12 * math.sin(math.pi * t) * down
            wobble = 1.0 + 0.09 * noise.noise(p * 14.0 + Vector((2.0 + seed, 5.0, 9.0)))
            rr = r * fold * sag * wobble
            verts.append(bm.verts.new(c + side * (math.cos(a) * rr) + up * (math.sin(a) * rr * flat)))
        ring_verts.append(verts)
    for i in range(rings):
        a, b = ring_verts[i], ring_verts[i + 1]
        for j in range(seg):
            k = (j + 1) % seg
            f = bm.faces.new((a[j], a[k], b[k], b[j]))
            mid = 2 * math.pi * (j + 0.5) / seg
            f.material_index = 0 if math.cos(mid) > 0 else 1
    cap = bm.faces.new(ring_verts[-1])
    cap.material_index = 0
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    obj = bpy.data.objects.new(name, me)
    bpy.context.collection.objects.link(obj)
    for m in materials:
        obj.data.materials.append(m)
    return point(1.0)


def crown(material):
    # Slightly lumpy open dome over the helmet top that fills the gaps between the horn roots.
    # No bottom: the band and the helmet hide the rim.
    bpy.ops.mesh.primitive_uv_sphere_add(segments=12, ring_count=6, radius=0.14, location=(0, 0, 0))
    dome = bpy.context.active_object
    bm = bmesh.new()
    bm.from_mesh(dome.data)
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if v.co.z < -1e-4], context='VERTS')
    random.seed(5)
    for v in bm.verts:
        v.co.z = v.co.z * 0.85 + 0.035
        v.co *= random.uniform(0.96, 1.04)
    bm.to_mesh(dome.data)
    bm.free()
    dome.data.materials.append(material)


def band(material):
    # Chunky low-poly band, jittered and a little crooked like the Santa fur brim, but slimmer
    bpy.ops.mesh.primitive_torus_add(major_radius=0.142, minor_radius=0.036, major_segments=12, minor_segments=5, location=(0, 0, 0.036))
    b = bpy.context.active_object
    random.seed(3)
    for v in b.data.vertices:
        ang = math.atan2(v.co.y, v.co.x)
        v.co.z += 0.006 * math.sin(ang + 0.6)
        v.co += Vector((random.uniform(-1, 1), random.uniform(-1, 1), random.uniform(-1, 1))) * 0.005
    b.data.materials.append(material)


def bell(tip, material, seed):
    # Lumpy, lopsided ball like the Santa pom-pom, hanging just below the prong tip
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=1, radius=0.038, location=tuple(tip + Vector((0, 0, -0.02))))
    b = bpy.context.active_object
    random.seed(seed)
    for v in b.data.vertices:
        v.co *= random.uniform(0.9, 1.1)
    b.scale = (1.0, 0.95, 1.05)
    b.data.materials.append(material)


def jewel(material):
    # Faceted gem on the front of the band (front is -Y)
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=1, radius=0.03, location=(0, -0.176, 0.04))
    g = bpy.context.active_object
    g.scale = (1.0, 0.55, 1.15)
    g.data.materials.append(material)


def points(materials, count=8):
    # Flat pointed flaps hanging off the band, alternating colours, each a slightly crooked
    # 4-sided pyramid flattened against the hat and tipped a little outward. The first one is
    # centred on the front.
    random.seed(11)
    depth = 0.085
    for i in range(count):
        ang = -math.pi / 2 + 2 * math.pi * i / count
        out = Vector((math.cos(ang), math.sin(ang), 0.0))
        tangent = Vector((-math.sin(ang), math.cos(ang), 0.0))
        lean = math.radians(18 + random.uniform(-5, 5))
        tip_dir = (out * math.sin(lean) - Vector((0, 0, 1)) * math.cos(lean)).normalized()
        y_axis = tip_dir.cross(tangent).normalized()
        base = out * 0.162 + Vector((0, 0, 0.045 + random.uniform(-0.004, 0.004)))
        frame = Matrix((
            (tangent.x, y_axis.x, tip_dir.x, 0.0),
            (tangent.y, y_axis.y, tip_dir.y, 0.0),
            (tangent.z, y_axis.z, tip_dir.z, 0.0),
            (0.0, 0.0, 0.0, 1.0),
        ))
        bpy.ops.mesh.primitive_cone_add(vertices=4, radius1=0.05, radius2=0.0, depth=depth, location=(0, 0, 0), rotation=(0, 0, math.pi / 4))
        f = bpy.context.active_object
        f.data.transform(Matrix.Diagonal((1.0, 0.4, 1.0, 1.0)))
        f.matrix_world = Matrix.Translation(base + tip_dir * (depth / 2)) @ frame
        f.data.materials.append(materials[i % 2])


def build_jester_hat():
    reset()
    red = mat("JesterRed", RED)
    gold = mat("JesterGold", GOLD)
    bell_mat = mat("JesterBell", BELL, rough=0.35, metal=0.8)

    crown(red)
    band(gold)
    if FRONT_STYLE == "points":
        points((red, gold))
    if FRONT_STYLE in ("gem", "points"):
        jewel(red)

    # Three horns 120 degrees apart: one down the back (+Y), two toward the front corners. Each
    # rises out of the crown, arcs outward and droops to about band height. Small per-horn
    # jitter so they don't look machined.
    random.seed(21)
    tips = []
    for i, deg in enumerate((90.0, 210.0, 330.0)):
        ang = math.radians(deg + random.uniform(-4, 4))
        d = Vector((math.cos(ang), math.sin(ang), 0.0))
        z = Vector((0, 0, 1))
        j = random.uniform(-0.015, 0.015)
        ctrl = (d * 0.02 + z * 0.07, d * 0.06 + z * (0.32 + j), d * (0.30 + j) + z * 0.38, d * 0.37 + z * (0.06 + j))
        tips.append(prong("Horn%d" % i, (red, gold), ctrl, 0.10, 1.7 * i))
    for i, tip in enumerate(tips):
        bell(tip, bell_mat, 7 + i)

    tilt = Matrix.Translation((0.0, HAT_SHIFT_BACK, 0.0)) @ Matrix.Rotation(math.radians(-HAT_TILT_BACK_DEG), 4, 'X')
    for o in bpy.context.scene.objects:
        if o.type == 'MESH':
            o.matrix_world = tilt @ o.matrix_world

    export("JesterHat", "jester_hat")


build_jester_hat()
