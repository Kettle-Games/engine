# engine-tests

A Kettle project.

- `kettle edit .` opens it in the editor; `kettle run .` plays it; `kettle build .` makes a standalone Windows build
  in `builds/` (checked from a clean folder).
- **Scenes** are in `Assets/Scenes` (the start scene and the scene list are in `kettle.project.json`). They're Kettle
  JSON documents: one object per component, readable and diffable. The editor saves into them.
- **Scripts** are the C# files in `Assets/Scripts` (the `scripts` folders in `kettle.project.json`), compiled into one
  assembly. Behaviours derive from `MonoBehaviour` (Kettle's component API keeps Unity's names). While `kettle edit`
  runs, saving a script applies the change to the running game.
- **Asset IDs** live in `kettle.assets.json` (one line per asset); references between files use those IDs, so files
  can be moved by editing one line.
- **Settings** (`settings` in `kettle.project.json`): `title` is the window title; `theme` the editor's theme (Frost,
  Solid Dark, Daylight, High Contrast); `input` the input map, `Assets/Input/Controls.inputactions` (Move, Look, Jump,
  Interact for keyboard, mouse and gamepad), which scripts get as `InputSystem.actions`; `fixedTimestep` FixedUpdate's
  step; `quality` the shadows (distance, cascades, resolution), MSAA (1 or 4) and LOD bias.
- `.kettle/` holds build output and generated project files; it isn't part of the project.
