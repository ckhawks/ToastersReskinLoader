# Renders TRL hat FBX files on the official Puck head + helmet (C:\PuckOfficialDev\puck), placed the
# way HatSwapper places head items: hat space -> head space is rotate 180 about Z, scale by Scale / 12 (the head is 0.12), then
# lift by the HatDefinition YOffset (3.7 when unset). Verified against in-game screenshots of the
# dunce cap at 3.5. Usage:
#   blender -b --python tools/hats/test_head.py -- <out_prefix> <hat.fbx> <yOffset> [<hat.fbx> <yOffset> ...]
# Writes <out_prefix>_front.png, _threeq.png, _side.png.

import bpy, math, sys
from mathutils import Vector, Matrix
HAT_SCALE = 100  # HatDefinition.Scale; 100 when unset
args = sys.argv[sys.argv.index("--")+1:]
out = args[0]
items = [(args[i], float(args[i+1])) for i in range(1, len(args), 2)]  # (fbx path, yOffset)
OFF = "C:/PuckOfficialDev/puck/Assets/Puck/Models/Player/Head/"
bpy.ops.wm.read_factory_settings(use_empty=True)
def append(blend, names):
    with bpy.data.libraries.load(blend, link=False) as (src, dst):
        dst.objects = [n for n in src.objects if n in names]
    for o in dst.objects:
        if o: bpy.context.collection.objects.link(o)
append(OFF + "head.blend", ["Head", "Eyes"])
append(OFF + "Helmets/Default/helmet_default_attacker.blend", ["Helmet Default (attacker)", "Visor", "Strap Left", "Strap Right", "Flag"])
def color(name, rgb):
    o = bpy.data.objects.get(name)
    if not o: return
    for m in o.data.materials:
        if m: m.diffuse_color = (*rgb, 1)
color("Head", (0.80, 0.66, 0.55)); color("Eyes", (0.25, 0.15, 0.12))
color("Helmet Default (attacker)", (0.07, 0.07, 0.08)); color("Strap Left", (0.07, 0.07, 0.08)); color("Strap Right", (0.07, 0.07, 0.08))
v = bpy.data.objects.get("Visor")
if v: v.hide_render = True
f = bpy.data.objects.get("Flag")
if f: f.hide_render = True
for path, yoff in items:
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=path)
    xf = Matrix.Translation((0, 0, yoff)) @ Matrix.Rotation(math.pi, 4, 'Z') @ Matrix.Scale(HAT_SCALE / 12, 4)
    for o in set(bpy.data.objects) - before:
        if o.parent is None:
            o.matrix_world = xf @ o.matrix_world
# The official torso, in head units: Player Mesh puts the torso root (scale 0.4) at y 0.55 and
# the head (scale 0.12) at 0.55 + 0.62, so the torso is 0.4 / 0.12 = 3.33x and its bottom sits
# (0.62 / 0.12) = 5.17 head units below the head origin. Both share the same 180 Y rotation.
append("C:/PuckOfficialDev/puck/Assets/Puck/Models/Player/Torso/torso.blend", ["Torso"])
t = bpy.data.objects.get("Torso")
if t:
    t.matrix_world = Matrix.Translation((0, 0, -0.62 / 0.12)) @ Matrix.Scale(0.4 / 0.12, 4)
    color("Torso", (0.75, 0.1, 0.1))
sc = bpy.context.scene
w = bpy.data.worlds.new("W"); sc.world = w; w.color = (0.6, 0.65, 0.7)
sc.render.engine = 'BLENDER_WORKBENCH'
sc.display.shading.light = 'STUDIO'; sc.display.shading.color_type = 'MATERIAL'
sc.render.resolution_x = 600; sc.render.resolution_y = 750
for name, loc in [("front", (0.0, 19, 2.5)), ("threeq", (11, 15, 4.0)), ("side", (19, 0.0, 2.5))]:
    bpy.ops.object.camera_add(location=loc)
    cam = bpy.context.active_object
    cam.rotation_euler = (Vector((0, 0, 2.3)) - cam.location).to_track_quat('-Z', 'Y').to_euler()
    cam.data.lens = 55
    sc.camera = cam
    sc.render.filepath = out + "_" + name + ".png"
    bpy.ops.render.render(write_still=True)
