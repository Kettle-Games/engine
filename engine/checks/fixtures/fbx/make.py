# Makes the FBX fixtures for the unity-fbx check. Run from this folder:
#   blender --background --factory-startup --python make.py
# Writes props.fbx (Y up), props-zup.fbx (the same scene, Z up), walker.fbx (a skinned, animated figure) and wood.png.
import bpy, bmesh, math, os, struct, zlib

here = os.path.dirname(os.path.abspath(__file__))

def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.context.scene.render.fps = 30

def material(name, rgb, image=None):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = m.node_tree.nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = (*rgb, 1)
    if image:
        tex = m.node_tree.nodes.new("ShaderNodeTexImage")
        tex.image = bpy.data.images.load(image)
        m.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    return m

def png(path, w, h, pixel):
    rows = b"".join(b"\0" + bytes(c for x in range(w) for c in pixel(x, y)) for y in range(h))
    chunk = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))

def export(name, up="Y", forward="-Z"):
    bpy.ops.export_scene.fbx(filepath=os.path.join(here, name), axis_up=up, axis_forward=forward, add_leaf_bones=False,
                             bake_anim=True, bake_anim_use_all_actions=False, bake_anim_use_nla_strips=False, path_mode="RELATIVE")

# props: a crate with two materials (blue top, red sides) and a wooden post
wood = os.path.join(here, "wood.png")
png(wood, 8, 8, lambda x, y: (150, 100, 50) if (x + y) % 4 else (90, 60, 30))
clear()
bpy.ops.mesh.primitive_cube_add(size=1, location=(1, 0, 0.5))
crate = bpy.context.object
crate.name = crate.data.name = "Crate"
crate.data.materials.append(material("Red", (0.8, 0.15, 0.1)))
crate.data.materials.append(material("Blue", (0.1, 0.3, 0.9)))
for p in crate.data.polygons:
    p.material_index = 1 if p.normal.z > 0.5 else 0
bpy.ops.mesh.primitive_cylinder_add(vertices=12, radius=0.1, depth=2, location=(-1, 0, 1))
post = bpy.context.object
post.name = post.data.name = "Post"
post.data.materials.append(material("Wood", (1, 1, 1), wood))
export("props.fbx")
export("props-zup.fbx", up="Z", forward="Y")

# walker: a two-bone rig bending a tall box, 30 frames at 30 fps
clear()
bpy.ops.object.armature_add(location=(0, 0, 0))
rig = bpy.context.object
rig.name = rig.data.name = "Rig"
bpy.ops.object.mode_set(mode="EDIT")
hips = rig.data.edit_bones[0]
hips.name = "Hips"; hips.head = (0, 0, 0); hips.tail = (0, 0, 1)
spine = rig.data.edit_bones.new("Spine")
spine.head = (0, 0, 1); spine.tail = (0, 0, 2); spine.parent = hips; spine.use_connect = True
bpy.ops.object.mode_set(mode="OBJECT")
bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, 1))
body = bpy.context.object
body.name = body.data.name = "Body"
body.scale = (0.4, 0.4, 2)
bpy.ops.object.transform_apply(scale=True)
bm = bmesh.new(); bm.from_mesh(body.data)
bmesh.ops.subdivide_edges(bm, edges=[e for e in bm.edges if abs(e.verts[0].co.z - e.verts[1].co.z) > 0.5], cuts=7)
bm.to_mesh(body.data); bm.free()
body.data.materials.append(material("Skin", (0.9, 0.7, 0.5)))
gh, gs = body.vertex_groups.new(name="Hips"), body.vertex_groups.new(name="Spine")
for v in body.data.vertices:
    w = min(1, max(0, (v.co.z - 0.75) / 0.5))
    gh.add([v.index], 1 - w, "REPLACE"); gs.add([v.index], w, "REPLACE")
body.parent = rig
body.modifiers.new("Rig", "ARMATURE").object = rig
rig.animation_data_create()
action = bpy.data.actions.new("Bend")
rig.animation_data.action = action
bpy.context.view_layer.objects.active = rig
bpy.ops.object.mode_set(mode="POSE")
pb = rig.pose.bones["Spine"]
pb.rotation_mode = "XYZ"
for frame, angle in ((1, 0), (15, 60), (30, 0)):
    pb.rotation_euler = (math.radians(angle), 0, 0)
    pb.keyframe_insert("rotation_euler", frame=frame)
bpy.ops.object.mode_set(mode="OBJECT")
bpy.context.scene.frame_start, bpy.context.scene.frame_end = 1, 30
export("walker.fbx")
