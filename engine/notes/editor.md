# Editor lane notes

The editor lane's status and questions from 19 Dec on (earlier ones are in STATUS.md's "Editor lane" section and
QUESTIONS.md). Folders: `shells/`, `hosts/Editor/`, `modules/UI/`.

## Status

**Component on/off switch.** Every inspector card but Transform has a switch before its name (Unity's tick).
Switching it off sends `set <obj>.<Comp>.enabled false`; switching it on sends `clear <obj>.<Comp>.enabled`, since a
missing key means on, so the file stays clean. An off component's name is dimmed, and its folded summary starts with
"off". `enabled` is never shown as a field row. The `editor-inspector` check covers it.

**A scene the size of a real game.** Check `editor-big-scene` writes a 3,032-object scene (30 areas × 10 blocks
× 9 props, three deep, each prop with a Shape, a Collider and a script-like component) and opens it in both shells.
- Studio hierarchy:
  - It keeps a flat list of the open rows, rebuilt only when the scene, the fold state or the search changes. Only
    the rows on screen are drawn, so thousands of rows cost what a screenful does.
  - Scenes over 300 objects start folded, as Unity's does; smaller ones start open as before.
  - Selecting an object (in the view, by command, or from another client) opens its parents and scrolls its row into
    view.
  - A search field finds objects by name across the whole scene, showing each one's parent path on the right.
- Picking: every object's world place and size is worked out once per change to the scene, not every frame. The hover
  pick over 3,000 objects went from about 10 ms to under 0.1 ms. Lock outlines now come from the session's lock list,
  so the shell no longer asks every object.
- Inspector: its model (addresses, widget ids, formatted values, summaries) is built when the selection or the scene
  changes, and a frame only draws it. The studio frame went from 46 KB a frame to under 0.5 KB with all panels, and
  0–0.1 KB in focus mode.
- Project window and level shell: their file, prefab and pick lists are cached the same way.
- Measured at 3,032 objects (the shell's own frame: layout, hover pick, drawing into the canvas): level 0.25–0.41 ms
  and 0.2–2.6 KB a frame; studio 0.26–0.71 ms and 0–0.4 KB a frame. The check's budget is 8 ms and 4 KB per frame for
  every shell and panel mode, idle and with a selection. The check also covers the hierarchy starting folded, the
  selection being revealed, searching for "Prop 5" (300 found, click one to select it) and picking a prop in the view.

## Questions

- Switching a component back on clears the key rather than saving `"enabled": true`, so the file goes back to
  exactly what it was. If the converter or a game needs an explicit `true`, it's a one-word change.
- The level shell shows and picks only roots and their children (it was made for Meadow's flat layout). Bards'
  deeper overworld objects can be picked in the studio. Should the level shell pick at any depth (the nearest
  object on the grid), or stay at prefab level?
- Studio hierarchy fold state and search are per session; neither is saved yet.
