# Engine session notes (milestone 13: Bards moving over)

New notes go here from 19 Dec (see [README.md](README.md)). Earlier ones are still in ../STATUS.md and
../QUESTIONS.md ("Bards port choices").

## Status

- **Data assets and pictures come over** (`unity-assets`). A field that names a ScriptableObject `.asset`, a
  picture or a sprite now loads it. So do `Resources.Load` and Bards' design assets: UI Style, UI Text, HUD Layout,
  World Settings, Songbirds, Performance and so on. In the converted project:
  - a data asset is a Kettle asset document at its Unity path (`{"kettle": "asset", "type", "fields"}`);
  - a picture is copied to its own path (other formats become PNG), with `<picture>.sprite.json` holding its
    sprite's pixels per unit, pivot and border;
  - `resources.json` names what Resources folders hold.

  The runtime loads each asset once (`Runtime.Asset`, `ReadFile` set by the host), with the fields of the
  `[Serializable]` classes nested in it. A behaviour's fields can now be such classes, pictures, sprites and data
  assets. Unity's 0/1 flags and numbered enums read as bool and enum. Images and RawImages bring their sprite or
  texture over. Packages that Bards takes from git are found in Unity's package cache, or in the folders
  `KETTLE_UNITY_PACKAGES` names (`/home/user/core` gives the input glyphs' Kenney sprites). For Bards: 140 data assets,
  10 pictures named in fields, and 18 Resources entries; with the core packages, 242 pictures.

- Smaller Bards names: Unity's `m[i]` on a Matrix4x4 (a new rewrite kind, `indexer`, to `m.Element(i)`), `Debug.Log` in
  a class with its own `Log` method (written `Kettle.Log`), and `SystemInfo` (the GPU API from the player). Bards:
  356 of 405 scripts clean, 283 errors left.

- **Bards' display settings on Kettle** (replacement `games/Bards/replacements/Menu/DisplaySettings.cs`, a clean
  rewrite). The Settings tab's window mode, resolution, vertical sync, frame cap and field of view work as before.
  Render scale and anti-aliasing now go to `QualitySettings.renderScale` and `.antiAliasing`, which the player hands
  to the renderer. A quality level sets both; what the game sets after is kept until the level changes. The player
  now sets the quality level before the game starts, so the game sees it. Window mode and size are saved in
  PlayerPrefs (Unity kept them itself). The editor-only restore on quitting is gone: no play mode. Bards: 357 of 405
  scripts clean, 278 errors left.
- Fixed strings have `CopyFromTruncated` (Bards' journal, songs and trail sync use it), and
  `using UnityEngine.Rendering.Universal` becomes `Kettle.Render`. Bards: 358 of 405 scripts clean, 270 errors left.

- **Frosted glass in the game UI** (`gameui-glass`, picture `docs/status/m13-glass.png`). A graphic with
  `Graphic.frost` set is drawn as a glass pane. It shows the renderer's blurred picture of the scene, under
  `Canvas.frostUnderlay` (a screen's dark backdrop), tinted by the graphic's colour. The overlay asks the renderer for
  the backdrop only while glass is on the canvas. Bards' GlassPanel is a clean-rewrite replacement that sets it from
  UiStyle.frost; GlassBackdropFeature (URP's blur) is dropped by the port plan.
- A RawImage shows a camera's RenderTexture. The game UI keeps its own GPU copies of textures and leaves
  `Texture2D.gpu` to the renderer, as the render lane asked.
- DontDestroyOnLoad: kept objects move (as whole trees, at the next point between phases) into a scene called
  "DontDestroyOnLoad" that Single loads leave alone; it isn't counted by sceneCount or GetSceneAt and isn't the active
  scene. `SceneManager.MoveGameObjectToScene` moves a root to another loaded scene. Objects made before any scene
  loads land there too. Only the active scene is drawn, so a kept renderer isn't shown (none of Bards' kept objects
  draws).
- Rewrite rules: a new `generic` kind (a type argument, `$T` in the template). `GetComponent<NetworkManager>()` in a
  behaviour becomes `NetworkManager.Singleton`; `networkManager.GetComponent<T>()` finds the scene's one T.
- Bards' SessionController is a clean-rewrite replacement on Kettle.Net: no Unity Services or Relay; a room code is
  the host's LAN address and port (RoomCode). Joining counts as connected once the host's room arrives.
- Bards after the net lane's batch: 398 of 404 scripts clean, 16 errors left, all render or net names: MusicClock's
  `ServerTime`, PlayerController's `NetworkConfig`, SlotPreviews' studio camera, GroundFog's Blit and SetIndices,
  three Atmosphere members, and BardOutfit setting a skinned mesh's bounds.

## Questions

- A sprite that is one of a sheet's (Unity's Multiple sprite mode) isn't brought over: only whole-picture sprites.
  Bards' only sheet is TextMesh Pro's emoji.
- Data assets' own sub-objects (objects inside the same `.asset`) aren't brought over: their fields read null. Bards'
  design assets have none.
- The editor (hosts/Editor, the editor lane's folder) doesn't set `Runtime.ReadFile` or `Resources.Loader` yet, so
  assets load in the player only. It's a two-line change, routed through the Coordinator.
- Anti-aliasing: Kettle's is temporal, so Bards' 2×/4×/8× choices all mean "on". The menu's labels are unchanged
  (the menu is ported as is). A render scale above 1 (Bards offers 125% and 150%) draws at 100%: the renderer takes
  0.5 to 1.
- Bards' glass wedges on the radial menus (BardsGlassLine, drawn by an overlay camera in the world) aren't frosted
  yet: they're 3D meshes, not UI.
- The game UI's texture copies stay until the overlay is disposed, even after their Texture2D is destroyed. Bards
  makes few UI textures, so this is fine for now.
- Rooms are LAN or forwarded-port only (no relay), so playing across the internet needs a port forward until a relay
  or Steam transport goes under NetworkManager.Transport. The room codes stay the same either way.
