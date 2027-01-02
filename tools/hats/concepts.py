# Batch of concept hats in the style of the floppy Santa hat (santa_v2.py) and the jester hat:
# swept low-poly tubes with uneven folds and wobble, lumpy ico balls, chunky crooked bands.
# Headless:
#   blender -b --python tools/hats/concepts.py -- <out_dir> [name ...]
# Writes <name>.fbx (+ .blend) for each hat, or only the named ones. All are built in hat space for
# YOffset 3.1 (same as the Santa hat): front is -Y, +Y is the back of the head. Measured on the
# official attacker helmet: the helmet top is at z ~0.098, radius ~0.157 at z 0.03, ~0.138 at z 0.06.
# Preview with tools/hats/test_head.py.

import bpy, bmesh, math, os, random, sys
from mathutils import Vector, Matrix, noise

ARGS = sys.argv[sys.argv.index("--") + 1:]
OUT_DIR = ARGS[0]
ONLY = set(ARGS[1:])
Z = Vector((0, 0, 1))

WHITE = (0.95, 0.95, 0.93)
BLACK = (0.03, 0.03, 0.03)
RED = (0.78, 0.04, 0.05)
GOLD = (0.95, 0.66, 0.08)


# ---------- shared helpers ----------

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


def link_bm(name, bm, materials):
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    obj = bpy.data.objects.new(name, me)
    bpy.context.collection.objects.link(obj)
    for m in materials:
        obj.data.materials.append(m)
    return obj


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
          "tris", sum(len(p.vertices) - 2 for p in obj.data.polygons),
          "mats", len(obj.data.materials))


def bezier(p0, p1, p2, p3):
    def point(t):
        return ((1 - t) ** 3) * p0 + 3 * ((1 - t) ** 2) * t * p1 + 3 * (1 - t) * (t ** 2) * p2 + (t ** 3) * p3

    def tangent(t):
        d = 3 * ((1 - t) ** 2) * (p1 - p0) + 6 * (1 - t) * t * (p2 - p1) + 3 * (t ** 2) * (p3 - p2)
        return d.normalized()

    return point, tangent


def tube(name, materials, ctrl, radius, seed=0.0, rings=9, seg=8, flat=1.0, folds=1.0,
         panel=None, cap_start=False, cap_end=True, side_hint=None, squash_side=1.0, offset=None, panel_at=None):
    # The Santa hat body construction, generalised: parallel-transported frame, uneven folds, a
    # sag toward world -Z, a low-frequency wobble. radius(t) gives the profile, flat squashes the
    # "up" axis and squash_side the side axis, offset(t) shifts the centre along "up". panel(t,
    # normal) picks a material index per face; panel_at(t, normal, centre) also gets the ring
    # centre. Returns the ring frames
    # [(centre, side, up, radius)] so callers can place details on the surface.
    point, tangent = bezier(*ctrl)
    t0 = tangent(0.0)
    hint = side_hint if side_hint is not None else (Z.cross(t0) if abs(t0.z) < 0.95 else Vector((1, 0, 0)))
    prev_side = (hint - t0 * hint.dot(t0)).normalized()
    bm = bmesh.new()
    ring_verts = []
    frames = []
    for i in range(rings + 1):
        t = i / rings
        c = point(t)
        tan = tangent(t)
        side = (prev_side - tan * prev_side.dot(tan)).normalized()
        prev_side = side
        up = tan.cross(side).normalized()
        r = radius(t)
        if offset:
            c = c + up * offset(t)
        frames.append((c, side, up, r))
        verts = []
        for j in range(seg):
            a = 2 * math.pi * j / seg
            p = c + side * math.cos(a) * r + up * math.sin(a) * r
            fold_amp = folds * (0.06 + 0.05 * noise.noise(Vector((t * 3.0 + seed, j * 0.7, 1.3))))
            fold = 1.0 + fold_amp * math.sin(4 * a + 2.5 * t + 0.8 + seed) * math.sin(math.pi * min(t * 1.6, 1.0))
            down = max(0.0, -(side * math.cos(a) + up * math.sin(a)).z)
            sag = 1.0 + 0.12 * folds * math.sin(math.pi * t) * down
            wobble = 1.0 + 0.09 * folds * noise.noise(p * 14.0 + Vector((2.0 + seed, 5.0, 9.0)))
            rr = r * fold * sag * wobble
            verts.append(bm.verts.new(c + side * (math.cos(a) * rr * squash_side) + up * (math.sin(a) * rr * flat)))
        ring_verts.append(verts)
    for i in range(rings):
        a, b = ring_verts[i], ring_verts[i + 1]
        tm = (i + 0.5) / rings
        c, side, up, _ = frames[i]
        c = (c + frames[i + 1][0]) / 2
        for j in range(seg):
            k = (j + 1) % seg
            f = bm.faces.new((a[j], a[k], b[k], b[j]))
            mid = 2 * math.pi * (j + 0.5) / seg
            n = side * math.cos(mid) + up * math.sin(mid)
            if panel_at:
                f.material_index = panel_at(tm, n, c)
            elif panel:
                f.material_index = panel(tm, n)
    if cap_start:
        f = bm.faces.new(list(reversed(ring_verts[0])))
        if panel_at:
            f.material_index = panel_at(0.0, -tangent(0.0), frames[0][0])
        elif panel:
            f.material_index = panel(0.0, -tangent(0.0))
    if cap_end:
        f = bm.faces.new(ring_verts[-1])
        if panel_at:
            f.material_index = panel_at(1.0, tangent(1.0), frames[-1][0])
        elif panel:
            f.material_index = panel(1.0, tangent(1.0))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    link_bm(name, bm, materials)
    return frames


def lumpy(name, loc, radius, materials, seed, subdiv=1, scale=(1, 1, 1), jitter=0.1, rot=None, face_mat=None):
    # The Santa pom-pom: an ico ball with each vertex pushed in or out a little. face_mat(local
    # centroid) picks a material index per face.
    bm = bmesh.new()
    bmesh.ops.create_icosphere(bm, subdivisions=subdiv, radius=radius)
    random.seed(seed)
    for v in bm.verts:
        v.co *= random.uniform(1 - jitter, 1 + jitter)
        v.co = Vector((v.co.x * scale[0], v.co.y * scale[1], v.co.z * scale[2]))
    if face_mat:
        for f in bm.faces:
            f.material_index = face_mat(f.calc_center_median())
    m = Matrix.Translation(Vector(loc))
    if rot is not None:
        m = m @ rot
    bmesh.ops.transform(bm, matrix=m, verts=bm.verts)
    return link_bm(name, bm, materials)


def spike(name, material, base, tip_dir, across, radius, depth, thin=1.0, verts=4, wide_at_tip=False):
    # A low-poly cone from base along tip_dir. across is the wide direction; thin squashes the
    # other one. wide_at_tip flips it into a fan (tail fins).
    tip_dir = tip_dir.normalized()
    x = (across - tip_dir * across.dot(tip_dir)).normalized()
    y = tip_dir.cross(x).normalized()
    frame = Matrix((
        (x.x, y.x, tip_dir.x, 0.0),
        (x.y, y.y, tip_dir.y, 0.0),
        (x.z, y.z, tip_dir.z, 0.0),
        (0.0, 0.0, 0.0, 1.0),
    ))
    bm = bmesh.new()
    r1, r2 = (0.0, radius) if wide_at_tip else (radius, 0.0)
    bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=True, segments=verts, radius1=max(r1, 1e-4), radius2=max(r2, 1e-4), depth=depth)
    bmesh.ops.transform(bm, matrix=Matrix.Diagonal((1.0, thin, 1.0, 1.0)), verts=bm.verts)
    bmesh.ops.transform(bm, matrix=Matrix.Translation(base + tip_dir * (depth / 2)) @ frame, verts=bm.verts)
    return link_bm(name, bm, [material])


def band(name, material, major, minor, z, seed=3, jitter=0.005, crooked=0.006, major_segments=12, minor_segments=5, ribs=0.0):
    bpy.ops.mesh.primitive_torus_add(major_radius=major, minor_radius=minor, major_segments=major_segments, minor_segments=minor_segments, location=(0, 0, z))
    b = bpy.context.active_object
    b.name = name
    random.seed(seed)
    for v in b.data.vertices:
        ang = math.atan2(v.co.y, v.co.x)
        v.co.z += crooked * math.sin(ang + 0.6)
        if ribs:
            out = Vector((v.co.x, v.co.y, 0.0)).normalized()
            v.co += out * ribs * math.cos(ang * major_segments / 2)
        v.co += Vector((random.uniform(-1, 1), random.uniform(-1, 1), random.uniform(-1, 1))) * jitter
    b.data.materials.append(material)
    return b


def dome(name, materials, radius, zscale, z0, seed=5, segments=12, ring_count=6, face_mat=None):
    # Open, slightly lumpy hemisphere; the rim hides under a band or the helmet
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=segments, v_segments=ring_count, radius=radius)
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if v.co.z < -1e-4], context='VERTS')
    random.seed(seed)
    for v in bm.verts:
        v.co.z = v.co.z * zscale + z0
        v.co *= random.uniform(0.97, 1.03)
    if face_mat:
        for f in bm.faces:
            f.material_index = face_mat(f.calc_center_median())
    return link_bm(name, bm, materials)


def eye(name, loc, out_dir, radius, white, black, seed):
    out_dir = out_dir.normalized()
    lumpy(name + "White", loc, radius, [white], seed, jitter=0.05)
    lumpy(name + "Pupil", loc + out_dir * radius * 0.75, radius * 0.5, [black], seed + 1, jitter=0.05)


# ==================== BUNNY EARS ====================

def bunny_ears():
    reset()
    white = mat("BunnyWhite", WHITE)
    pink = mat("BunnyPink", (0.96, 0.62, 0.72))

    def outer(t):
        return 0.014 + 0.05 * math.sin(math.pi * (0.12 + 0.88 * t)) ** 0.8

    def lining(t):
        return max(0.004, 0.62 * outer(t) - 0.004)

    # Thin oval ears (side is across the ear, "up" starts pointing to the back of the head). The
    # pink lining is a thinner copy pushed out of the front face, so it reads as the inside of
    # the ear rather than a painted stripe.
    ears = [
        (Vector((-0.06, 0.0, 0.05)), Vector((-0.08, 0.0, 0.21)), Vector((-0.11, -0.01, 0.33)), Vector((-0.14, 0.0, 0.43))),
        (Vector((0.06, 0.0, 0.05)), Vector((0.08, 0.0, 0.23)), Vector((0.12, -0.02, 0.35)), Vector((0.21, -0.11, 0.27))),
    ]
    for k, ctrl in enumerate(ears):
        tube("Ear%d" % k, [white], ctrl, outer, seed=0.4 + 1.7 * k, rings=10, seg=10, flat=0.3, folds=0.15,
             side_hint=Vector((1, 0, 0)))
        # Sits just proud of the front face: offset by most of the ear's half-thickness
        tube("Lining%d" % k, [pink], ctrl, lining, seed=0.4 + 1.7 * k, rings=9, seg=8, flat=0.25, folds=0.0,
             side_hint=Vector((1, 0, 0)), offset=lambda t: -0.3 * 0.82 * outer(t) * min(1.0, t * 6.0))
    # Cotton tail on the back of the helmet: a low-poly UV ball, lightly jittered
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=8, v_segments=6, radius=0.04)
    random.seed(9)
    for v in bm.verts:
        v.co *= random.uniform(0.93, 1.07)
    bmesh.ops.translate(bm, vec=Vector((0.0, 0.2, 0.0)), verts=bm.verts)
    link_bm("Tail", bm, [white])
    export("BunnyEars", "bunny_ears")


# ==================== TOQUE ====================

def toque():
    reset()
    red = mat("ToqueRed", RED)
    white = mat("ToqueWhite", WHITE)

    def profile(t):
        return 0.153 * max(0.0, 1 - t ** 3) ** 0.5 + 0.006

    tube("Body", (red, white),
         (Vector((0, 0, 0.03)), Vector((0, 0, 0.13)), Vector((0, 0.02, 0.2)), Vector((0, 0.03, 0.215))),
         profile, seed=0.7, rings=10, seg=12, folds=0.5, panel=lambda t, n: int(t * 5) % 2)
    band("Cuff", red, 0.155, 0.04, 0.04, ribs=0.006, major_segments=16)
    lumpy("PomPom", (0.0, 0.035, 0.245), 0.055, [white], 7, subdiv=2, jitter=0.18)
    export("Toque", "toque")


# ==================== VIKING ====================

def viking():
    reset()
    metal = mat("VikingMetal", (0.55, 0.57, 0.6), rough=0.5, metal=0.6)
    bronze = mat("VikingBronze", (0.7, 0.45, 0.2), rough=0.5, metal=0.6)
    horn = mat("VikingHorn", (0.93, 0.88, 0.72))

    dome("Dome", [metal], 0.158, 0.75, 0.03)
    band("Band", bronze, 0.16, 0.022, 0.035)
    for i in range(10):
        a = 2 * math.pi * (i + 0.5) / 10
        lumpy("Rivet%d" % i, (0.181 * math.cos(a), 0.181 * math.sin(a), 0.035), 0.011, [bronze], 40 + i, jitter=0.05)
    # Nose guard down over the front of the visor
    spike("NoseGuard", bronze, Vector((0, -0.17, 0.05)), Vector((0, -0.25, -1)), Vector((1, 0, 0)), 0.022, 0.09, thin=0.35)

    def profile(t):
        return 0.05 * (1 - t) ** 0.9 + 0.006

    def bowl(c):
        # 1.0 on the bowl surface, less inside it
        return math.sqrt(c.x * c.x + c.y * c.y + ((c.z - 0.03) / 0.75) ** 2) / 0.158

    for k, sx in enumerate((-1, 1)):
        j = 0.01 * k
        # Rooted well inside the bowl, with a bronze sleeve where the horn comes out of it
        tube("Horn%d" % k, (horn, bronze),
             (Vector((sx * 0.05, 0.0, 0.07)), Vector((sx * 0.22, 0.0, 0.085 + j)), Vector((sx * 0.31, -0.01, 0.19)), Vector((sx * (0.29 + j), -0.05, 0.33))),
             profile, seed=1.1 + k, rings=12, folds=0.25, cap_start=True,
             panel_at=lambda t, n, c: 1 if bowl(c) < 1.22 else 0, side_hint=Vector((0, 1, 0)))
    export("VikingHelmet", "viking_helmet")


# ==================== PROPELLER BEANIE ====================

def propeller():
    reset()
    cols = [mat("PropRed", RED), mat("PropYellow", (0.98, 0.8, 0.1)), mat("PropBlue", (0.1, 0.3, 0.8)), mat("PropGreen", (0.1, 0.6, 0.2))]
    grey = mat("PropGrey", (0.6, 0.6, 0.62), rough=0.5, metal=0.5)

    def quadrant(c):
        return int(((math.atan2(c.y, c.x) + math.pi / 4) % (2 * math.pi)) // (math.pi / 2))

    dome("Cap", cols, 0.152, 0.8, 0.025, segments=16, face_mat=quadrant)
    band("Rim", cols[2], 0.152, 0.018, 0.03, crooked=0.003, jitter=0.003)
    top = 0.025 + 0.152 * 0.8
    tube("Stem", [grey], (Vector((0, 0, top - 0.01)), Vector((0, 0, top + 0.01)), Vector((0, 0, top + 0.03)), Vector((0, 0, top + 0.05))),
         lambda t: 0.01, rings=2, seg=6, folds=0.0)
    lumpy("Hub", (0, 0, top + 0.055), 0.016, [cols[0]], 3, jitter=0.03)
    # Two twisted blades, a little crooked
    for k, sgn in enumerate((1, -1)):
        bm = bmesh.new()
        bmesh.ops.create_cube(bm, size=1.0)
        bmesh.ops.transform(bm, matrix=Matrix.Diagonal((0.12, 0.035, 0.006, 1.0)), verts=bm.verts)
        bmesh.ops.translate(bm, vec=Vector((0.065, 0, 0)), verts=bm.verts)
        m = Matrix.Translation((0, 0, top + 0.055)) @ Matrix.Rotation(math.radians(20 + 180 * k), 4, 'Z') @ Matrix.Rotation(math.radians(sgn * 0 + 18), 4, 'X') @ Matrix.Rotation(math.radians(4 * sgn), 4, 'Y')
        bmesh.ops.transform(bm, matrix=m, verts=bm.verts)
        link_bm("Blade%d" % k, bm, [cols[1 + k]])
    export("PropellerBeanie", "propeller_beanie")


# ==================== OCTOPUS ====================

def octopus():
    reset()
    purple = mat("OctoPurple", (0.55, 0.2, 0.62))
    pink = mat("OctoPink", (0.96, 0.62, 0.74))
    white = mat("OctoEyeWhite", WHITE)
    black = mat("OctoPupil", BLACK)

    # Bulbous head sagging back, sitting on the helmet like it owns it
    lumpy("Head", (0.0, 0.03, 0.18), 0.13, [purple], 5, subdiv=2, scale=(1.0, 1.05, 1.15), jitter=0.06,
          rot=Matrix.Rotation(math.radians(-15), 4, 'X'))
    for k, sx in enumerate((-1, 1)):
        eye("Eye%d" % k, Vector((sx * 0.052, -0.1, 0.19)), Vector((sx * 0.3, -1, 0.1)), 0.034, white, black, 50 + k)

    def profile(t):
        return 0.036 * (1 - t) ** 0.9 + 0.006

    # Seven tentacles draped over the helmet, leaving the face clear, tips curling outward
    random.seed(17)
    n = 7
    for i in range(n):
        ang = math.radians(-90 + 40 + 280 * i / (n - 1) + random.uniform(-6, 6))
        d = Vector((math.cos(ang), math.sin(ang), 0.0))
        s = Z.cross(d)
        j = random.uniform(-0.02, 0.02)
        ctrl = (d * 0.08 + Z * 0.1, d * 0.19 + Z * (0.09 + j), d * (0.21 + j) + Z * -0.06, d * 0.27 + s * j + Z * (-0.11 + j))
        tube("Tentacle%d" % i, (purple, pink), ctrl, profile, seed=0.9 * i, rings=10, folds=0.4,
             panel=lambda t, nrm, d=d: 1 if nrm.dot(-d) > 0.45 and t > 0.2 else 0, side_hint=s)
    export("Octopus", "octopus")


# ==================== WIZARD ====================

def wizard():
    reset()
    navy = mat("WizardNavy", (0.13, 0.16, 0.5))
    gold = mat("WizardGold", GOLD)

    # Wide floppy brim that droops unevenly at the edge
    b = band("Brim", navy, 0.235, 0.08, 0.04, crooked=0.0, jitter=0.004, major_segments=20, minor_segments=6)
    for v in b.data.vertices:
        ang = math.atan2(v.co.y, v.co.x)
        dist = math.hypot(v.co.x, v.co.y)
        # Local coordinates: the brim object already sits at z 0.04
        v.co.z *= 0.16
        v.co.z -= 0.045 * max(0.0, (dist - 0.17) / 0.155) ** 2 * (1.0 + 0.6 * math.sin(2 * ang + 1.0))

    def profile(t):
        return 0.162 * (1 - t) ** 1.1 + 0.008

    frames = tube("Cone", (navy, gold),
                  (Vector((0, 0, 0.036)), Vector((0, 0.0, 0.32)), Vector((0.02, 0.07, 0.47)), Vector((0.0, 0.21, 0.5))),
                  profile, seed=2.2, rings=12, folds=0.6, cap_start=True, panel=lambda t, n: 1 if t < 0.1 else 0)

    # A chunky five-point star on the front. The cone's folds and wobble make its surface hard to
    # predict, so ray cast it and wrap the star onto it: each outline point sits just in front of
    # the surface, and the back face sinks into the cone.
    cone = bpy.data.objects["Cone"]
    bpy.context.view_layer.update()

    def surface_y(x, z):
        hit, loc, _, _ = cone.ray_cast(Vector((x, -1.0, z)), Vector((0, 1, 0)))
        return loc.y if hit else 0.0

    cz = frames[3][0].z
    bm = bmesh.new()
    front = []
    for i in range(10):
        a = math.pi / 2 + math.pi * i / 5
        rr = 0.04 if i % 2 == 0 else 0.017
        x, z = rr * math.cos(a), cz + rr * math.sin(a)
        front.append(bm.verts.new((x, surface_y(x, z) - 0.005, z)))
    centre = bm.verts.new((0.0, surface_y(0.0, cz) - 0.007, cz))
    back = [bm.verts.new(v.co + Vector((0, 0.03, 0))) for v in front]
    for i in range(10):
        k = (i + 1) % 10
        bm.faces.new((centre, front[k], front[i]))
        bm.faces.new((front[i], front[k], back[k], back[i]))
    bm.faces.new(list(reversed(back)))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    link_bm("Star", bm, [gold])
    export("WizardHat", "wizard_hat")


BUILDERS = {
    "bunny_ears": bunny_ears,
    "toque": toque,
    "viking_helmet": viking,
    "propeller_beanie": propeller,
    "octopus": octopus,
    "wizard_hat": wizard,
}

for key, fn in BUILDERS.items():
    if not ONLY or key in ONLY:
        fn()
