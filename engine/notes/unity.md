# Unity lane

## Status

- **25 Dec: FBX import (D9) built**, branch `unity`.
  - `Kettle.Unity.Import/UnityFbx.cs` reads .fbx, .obj, .dae and .3ds files with AssimpNetter 6.0.5. Each one comes
    out as the prefab Unity makes of it, under Unity's file IDs.
  - Brought over: static and skinned meshes, materials (with the meta's remaps), clips (`animations/…kmodel`) and
    MeshColliders on FBX meshes.
  - Check: `unity-fbx`; picture: `docs/status/unity-fbx.png`. Fixtures: `checks/fixtures/fbx` (made by `make.py`
    in Blender, CC0).
- 22–25 Dec: the evaluation (`docs/UnityCompat.md`), the design of the top gaps (`docs/UnityCompatDesign.md`) and
  D23 (editing Bards in Unity and Kettle).
- Screenshots in a cloud container: `apt-get install mesa-vulkan-drivers` gives lavapipe, so the render checks run.

## Questions

- In Unity 2019.3 and later, metas with no ID table use hashed file IDs. Kettle follows Unity's form for the root and
  the meshes. Deeper objects (child GameObjects, components, clips) use a best guess, because there was no Unity
  output to compare against. An override on a deep part of an FBX in such a project may not land: it would be
  reported as left behind, not applied to the wrong part. A real project of that age would settle it.
