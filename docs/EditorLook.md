# The Kettle editor — look and feel

Written 2026-12-18 with the user. The aim: **clean, modern, fresh, usable, functional and
delightful**, borrowing from the best tools. It's a tool: quiet, clear, obvious what to do next,
never in the way of the game. It has a little personality, and the user can restyle it. Mockups:
https://claude.ai/artifact/5x2nh4gxnwGRsosq3wfjrS (A Workshop, B Glass, C Daylight, Live mode,
the inspector up close, and today's editor). This doc is the merge of them.

## Kettle's own identity: an engine, not one game's tool

Kettle is a general game engine for all of the user's upcoming games, of any genre or style.
The editor has its own look and must never borrow one game's style. Bards' glass panels, its
wheels, its fonts and colours belong to Bards. The mockups show the editor over Bards only
because it's the first game running.

- **Neutral over any game.** The frost takes its colour from whatever is underneath, so the
  editor sits as comfortably over a dark dungeon, a pixel-art platformer or a bright meadow.
  Type, icons and accent are Kettle's own.
- **Editor UI and game UI stay separate.** The game's UI is the game's (styles in its own files);
  the editor's theme never leaks into a game, and a game's styles never change the editor.
- **No genre assumptions.** Terrain, music, horses, wheels and the like appear only when the
  project uses them, through modules and game-provided tools, never built into the editor's
  chrome. A 2D game gets 2D views and tools; a UI-heavy game gets the UI workspace up front.
- **Workspaces are per project.** The Tune / World / UI / Audio / Perf set in the mockups is one
  project's choice. Each project names its own.

## What we borrow, and from whom

| From | We take |
|---|---|
| **Figma** | A properties panel that shows only what matters for the selection, grouped and compact. Values you scrub by dragging the number. Everything about how something looks is one click away. Multiplayer cursors (bandmates and agents editing too). |
| **Linear** | Speed as a feature: instant everything, keyboard-first, a command palette for every action, restrained colour, crisp type, gentle motion. |
| **Raycast / VS Code** | One command palette (Ctrl K) that finds values, objects, assets, actions and settings, and takes plain-language asks. Settings and keybindings as text files. Extensions later. |
| **Blender** | Pie menus for tools (radial menus work with a mouse, a gamepad and in VR alike). Workspaces: one saved layout per job (Tune, World, UI, Audio, Perf). Modal tools with their keys shown on screen while they run. |
| **Apple (macOS, visionOS)** | Materials: frosted panels over live content, legible over anything. Generous hit areas, calm motion, depth from shadow and blur, not borders. Panels that float in VR space. |
| **Unreal / Houdini** | A details panel with search and favourites. Values drawn as what they make: curves, gradients, arcs. |
| **Godot** | Docks that rearrange freely and remember where they were, and a small, honest editor that starts instantly. |
| **Things / Arc / Notion** | Delight in small places: a satisfying check, a well-timed animation, empty states that say what to do. |
| **Unity** | The familiar map: hierarchy left, inspector right, the scene in the middle, so the user is at home on day one. |

## The look (the merge)

**The user's direction (2026-12-18, after seeing the mockups):** the game is always full screen,
and the editor is a light layer floating over it, never a frame around a little game window. The
UI is not the main thing; the world is. Show only what the current task needs: Unity's wall of
buttons and windows is what we're getting away from.

- **The game fills the window, always.** No game-view rectangle, no docked frame. Panels float
  over the world with room between them.
- **Frosted glass, light.** Panels are a see-through frost over the game (the renderer's own blur), so you keep seeing the world under them. They tint just enough to keep
  text legible: the tint darkens over bright scenes, so contrast always passes. A solid option
  exists for those who want it. The heavy dark Workshop panel is *not* the default: it felt too
  much like Unity.
- **Two modes, like Unity's scene and game views, but one window** (next section).
- **Only what you need.** Panels appear when the task calls for them and go when it's done (rules
  below). An empty, quiet screen is the resting state.
- **Drawn values from C (Daylight).** Wherever a number shapes something, draw the result beside
  it (footfalls, jump arc, fog curve, colour ramp).
- **Themes are data.** One theme file holds colours, radii, spacing, type, glass strength (how
  see-through) and motion speed. It ships with Frost (default, light glass over the game), Solid
  Dark, Daylight and High Contrast. The user edits the file live, like any other asset.

**Tokens (Frost):**
- Type: Inter for the UI, 13 px base; JetBrains Mono for numbers and paths. White text with a
  soft shadow, so it reads over any scene.
- Panel: the blurred world, lifted slightly, with a tint of rgba(20,26,24,.35) (raised
  automatically over bright scenes). No hard borders; a faint highlight on the top edge. Radius:
  16 px for panels, 10 px for controls. Spacing on a 4 px grid.
- One accent, kettle copper (#E8894A), for what's selected, changed or yours. Live green
  (#6BD39A) means running and saved. Blue means an agent. Amber means waiting on you.

## Two modes: Play and Edit

One key switches between them (F1 by default, remappable; also a gamepad chord and a VR button).
The game keeps running in both. Both are full screen.

- **Play.** You're just playing. No editor UI at all: game input, the game's camera, the game's
  HUD. The command bar still opens with Ctrl K, so you can find a value or run a command
  mid-jump without leaving play. A change still shows as a brief toast, then fades.
- **Edit.** The scene view. The camera leaves the player and flies freely: right-drag to look,
  WASD/QE to fly, Alt-drag to orbit, F to frame the selection, scroll to dolly. These are Unity's
  controls, so your hands already know them. Click picks things in the world; gizmos move,
  rotate and scale them. The editor's panels are available here. The world keeps running (pause
  is one key), so you see the horse trot while you tune it.
- **Switching back** to Play puts the camera back on the player smoothly, where they are now.
- **Edit with the game camera** (a toggle in Edit): keep the play camera but get picking and
  panels. Good for tuning a HUD or framing.
- **Split** (optional, later): a second view, picture-in-picture, showing the game camera while
  you fly in Edit, or the other way round.

## Show only what's needed

- **Resting Edit view:** the world, a small top pill (mode, live dot, command bar) and the tool
  pill. Nothing else.
- **Select something:** the inspector slides in on the right, showing only that object's fields
  that matter (profile values first; engine plumbing folded away under "More"). Deselect and it
  slides away.
- **Hierarchy:** hidden until asked for (a key, the command bar, or hovering the left edge).
  Most of the time you pick in the world or search, not browse a tree.
- **Tools:** the active tool's options appear beside it only while it's in use. The brush size
  shows while sculpting, and the keys show near the cursor while a tool runs.
- **Changes:** each edit appears as a toast at the bottom ("Trot stride 2.2 → 2.4 · Undo") and
  fades. The full feed and timeline open on demand.
- **Workspaces** (Tune, World, UI, Audio, Perf) decide which panels and tools are offered, not
  which are shown at once.
- **Nothing permanent but the pill.** Every panel can be summoned, pinned or dismissed. Pinned
  panels are remembered per workspace.

## Selecting, moving, and what's on it (boards 10–13)

- **Click to select**, as in Unity's scene view. The thing gets an outline and a name tag, plus a
  small dot at its pivot (its feet) with a soft ring on the ground. Drag the dot to slide it along
  whatever it stands on. Shift-click adds, drag a box for many, and Esc or a click on nothing
  deselects.
- **Handles: when do they show?** Three ways, all offered. The default is a setting to try in use;
  the user hasn't chosen yet.
  - **A (default for now):** handles fade in as the cursor comes near the selection, and out as
    it leaves.
  - **B (Unity's way):** W, E and R pin the move, rotate and scale handles; Q hides them.
  - **C (Blender's way):** G, R and S grab, turn or size with the mouse, with no handles; X, Y or
    Z lock an axis, a click drops, Esc puts it back. The same works with a stick or a VR hand.
- **While dragging,** the panels fade back so you see the world. A ghost stays where the thing
  was, and a readout near the cursor shows the offset and what it snapped to. Ctrl snaps to the
  grid, and Alt-drag leaves a copy.
- **The inspector lists the thing's behaviours** (components) as cards. Each has a one-line
  summary when folded ("Rigidbody · dynamic · 450 kg"), an on/off switch, and only the key fields
  when open. A behaviour that reads a profile shows the profile and how many share it, and links
  to its script. Transform is one compact card. Below the cards: what it's linked to ("pulls
  Caravan 0").
- **Add behaviour** is a search grouped Engine / This game, plus "New behaviour…". That writes a
  C# file from a template and adds it at once, live through hot reload.

## How it behaves

- **Always live.** A dot in the top pill says Live, Paused or Stepping. Pause, step and speed sit
  beside it. "All saved" is the normal state, never a button you have to press.
- **One command bar.** Type or talk. It finds anything (a value, an object, a file, an action)
  and takes asks ("make the mist thicker by the pond"). Results come grouped: Values, Objects,
  Do, Ask.
- **The inspector shows the asset.** Values live on profiles, so the panel shows the profile and
  who shares it ("used by 4 bards"). A dot means changed from the default. Sliders mark the
  default and use the designer's range. Each value keeps its history: what it was, who changed
  it (mouse, VR hand, command bar, agent, a file changed on disk) and when, with one click to put
  it back. Filter with /.
- **One activity feed.** Every change lands in the same feed, whatever made it: the mouse and
  keys, the command bar, an agent (or the inbox), a script, a file changed on disk (an asset or
  the world plan edited outside, a hot reload, a git pull) or a networked peer. Each line says who
  or what made it, what changed (object → component → value, or the file) and when, with a
  revert where one is possible and a click that selects and frames the target. At rest it is
  brief toasts with the source's colour; opened (Ctrl H), the Activity panel has the full list
  with filters by source and the timeline. A change with a target in the world briefly outlines
  it in the source's colour, whoever made it. Agents get no special path: they run the same
  commands and show in the same feed.
- **Timeline.** Named checkpoints ("before the hills"), and you can go back to any of them.
- **Tools.** A slim rail; Q W E R for select, move, rotate and scale (Unity's keys). Tool wheels
  on a gamepad and in VR. While a tool runs, its keys show near the cursor.
- **Selection.** A copper outline and a name tag on the object, with what it's doing now
  ("Horse 0 · trotting").
- **Jobs.** Background agents' work sits in its own panel, which comes up when a job starts.
- **Gamepad and VR.** Every panel is reachable with a pad, using one focus model for every
  panel. In VR the same panels float in space (M10).

## Delight, in small doses

- The kettle mark in the corner breathes a wisp of steam while something saves or an agent
  works, and is still when all is quiet.
- Empty states say what to do, in a warm voice: "Nothing selected. Click something in the
  world, or press Ctrl K."
- Motion is short (120–180 ms), eased, and never blocks input. It's all off under reduced
  motion.
- Numbers tick to their new value. Undo slides the change back out of the feed. A checkpoint
  rings a soft chime, and that can be turned off.
- Copy is short and human. No jargon where a plain word works.

## Build order (after the current editor UI work)

1. Play and Edit modes (one key; free fly camera with Unity's controls in Edit; panels only in
   Edit; camera returns to the player in Play).
2. The theme file and tokens, and moving the current ImGui panels onto them: frosted glass,
   spacing, type, radii and the accent. This step alone gets most of the look.
3. Show-only-what's-needed: the resting pill, inspector on selection, hierarchy on demand,
   change toasts.
4. The command bar (search across values, objects, actions and assets).
5. The inspector rebuilt on the rules above: profile header, changed dots, default marks, value
   history, filter, drawn previews for the first few kinds (curve, arc, colour ramp, footfalls).
6. The change feed and the timeline (shared with M12).
7. Floating and docking panels, plus workspaces.
8. One activity feed for every source (it replaced live mode's overlays when voice and the
   sentence grammar were taken out).
9. Move the editor from ImGui onto Kettle.UI once U-milestones allow, so the editor and games
   share one UI system.
