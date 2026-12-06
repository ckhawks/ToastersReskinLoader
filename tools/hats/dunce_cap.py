# Builds the dunce cap hat (hat id 16, HatSwapper.DUNCE_CAP_ID) shown on players with an active ban.
# Headless:
#   blender -b --python tools/hats/dunce_cap.py -- out.blend out.fbx
# Then copy out.fbx to "Assets/Toaster's Rink/hats/dunce_cap.fbx" in the hats Unity project and rebuild the
# hats bundle (LZMA, i.e. BuildAssetBundleOptions.None, target StandaloneWindows).
# Front is -Y; base sits at z=0, matching the other FBX hats.

import bpy, bmesh, math, sys
from mathutils import Vector, Matrix

OUT_BLEND = sys.argv[sys.argv.index("--")+1]
OUT_FBX = sys.argv[sys.argv.index("--")+2]

bpy.ops.wm.read_factory_settings(use_empty=True)

R_BASE = 0.15
HEIGHT = 0.58
BAND_H = 0.085
BAND_OFF = 0.006
TILT_DEG = 0.0

def cone_r(z):
    return R_BASE * (1.0 - z / HEIGHT)

def mat(name, rgb, rough=0.8):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*rgb, 1.0)
    b.inputs["Roughness"].default_value = rough
    m.diffuse_color = (*rgb, 1.0)
    return m

paper = mat("DuncePaper", (1.0, 0.86, 0.12))
band_m = mat("DunceBand", (0.80, 0.08, 0.08))
letter_m = mat("DunceLetters", (0.97, 0.97, 0.97))

# Cone body
bpy.ops.mesh.primitive_cone_add(vertices=32, radius1=R_BASE, radius2=0.0, depth=HEIGHT, location=(0, 0, HEIGHT / 2))
cone = bpy.context.active_object
cone.name = "DunceCone"
cone.data.materials.append(paper)
bpy.ops.object.shade_smooth()

# Band: tapered ring hugging the cone base
bpy.ops.mesh.primitive_cone_add(vertices=32, radius1=R_BASE + BAND_OFF, radius2=cone_r(BAND_H) + BAND_OFF, depth=BAND_H, location=(0, 0, BAND_H / 2))
band = bpy.context.active_object
band.name = "DunceBand"
band.data.materials.append(band_m)
bpy.ops.object.shade_smooth()

# Pom-pom at the tip
bpy.ops.mesh.primitive_uv_sphere_add(segments=16, ring_count=8, radius=0.03, location=(0, 0, HEIGHT - 0.005))
pom = bpy.context.active_object
pom.name = "DuncePom"
pom.data.materials.append(band_m)
bpy.ops.object.shade_smooth()

# Letters: flat text in XZ plane, then wrapped onto the band surface
def make_letters(text, center_angle):
    bpy.ops.object.text_add(location=(0, 0, 0))
    t = bpy.context.active_object
    t.data.body = text
    t.data.align_x = 'CENTER'
    t.data.align_y = 'CENTER'
    t.data.size = 0.062
    t.data.extrude = 0.0025
    t.data.space_character = 1.05
    t.data.resolution_u = 3
    bpy.ops.object.convert(target='MESH')
    t = bpy.context.active_object
    me = t.data
    bm = bmesh.new()
    bm.from_mesh(me)
    # Text lies in XY (x along text, y up). Slice along x so the wrap bends smoothly.
    xs = [v.co.x for v in bm.verts]
    x0, x1 = min(xs), max(xs)
    x = x0
    while x < x1:
        geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
        bmesh.ops.bisect_plane(bm, geom=geom, plane_co=(x, 0, 0), plane_no=(1, 0, 0))
        x += 0.014
    zc = BAND_H / 2
    r_mid = cone_r(zc) + BAND_OFF
    for v in bm.verts:
        tx, ty, tz = v.co.x, v.co.y, v.co.z
        z = zc + ty
        depth = tz  # 0 .. extrude*2, outward
        r = cone_r(z) + BAND_OFF + 0.0015 + depth
        ang = center_angle + tx / r_mid
        v.co = Vector((r * math.sin(ang), -r * math.cos(ang), z))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(me)
    bm.free()
    me.materials.clear()
    me.materials.append(letter_m)
    return t

front = make_letters("BANNED", 0.0)
back = make_letters("BANNED", math.pi)

# Join everything into one mesh
for o in bpy.context.scene.objects:
    o.select_set(o.type == 'MESH')
bpy.context.view_layer.objects.active = cone
bpy.ops.object.join()
hat = bpy.context.active_object
hat.name = "DunceCap"
hat.data.name = "DunceCap"

# Bake the parts' offsets first so the origin is the base center (the joined object's
# origin starts at the cone's mid-height), then tilt sideways around that base
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
hat.rotation_euler = (0, math.radians(TILT_DEG), 0)
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)

# Smooth only the cone/band/pom, keep letters crisp
bpy.ops.object.mode_set(mode='OBJECT')
for p in hat.data.polygons:
    p.use_smooth = hat.data.materials[p.material_index].name != "DunceLetters"

bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
bpy.ops.export_scene.fbx(filepath=OUT_FBX, use_selection=False, object_types={'MESH'}, apply_unit_scale=True, mesh_smooth_type='FACE')

import mathutils
ws = [hat.matrix_world @ Vector(c) for c in hat.bound_box]
print("M bbox", [round(min(v[i] for v in ws), 3) for i in range(3)], [round(max(v[i] for v in ws), 3) for i in range(3)], "verts", len(hat.data.vertices), "tris", sum(len(p.vertices) - 2 for p in hat.data.polygons))
