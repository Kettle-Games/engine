# The Kettle editor — look and feel

Written 2026-12-18 with the user. The aim: **clean, modern, fresh, usable, functional and
delightful**, borrowing from the best tools. It's a tool: quiet, clear, obvious what to do next,
never in the way of the game. It has a little personality, and the user can restyle it. Mockups:
https://claude.ai/artifact/5x2nh4gxnwGRsosq3wfjrS (A Workshop, B Glass, C Daylight, Live mode,
the inspector up close, and today's editor). This doc is the merge of them. The shell (what sits
on screen and where) was redrawn with the user on 2026-12-19:
https://claude.ai/artifact/Ug9ywm8X6wtJhYnFur7kpR. Where the two differ, **The shell** below wins.
**To build it:** `docs/EditorSpec.md` has every measurement, colour and state, with the target
screens in `docs/editor-look/boards/` and the icons (SVG) in `docs/editor-look/icons/`.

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
  text legible: the tint darkens over bright scenes, so contrast always passes (*Glass you can
  always read*, below). Solid panels are a theme choice for those who want them. The heavy dark Workshop panel is *not* the default: it felt too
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
- One highlight colour, blue (#2270E8), for what's selected, active or yours: the
  Play button, the active tool, the selection outline and its tag, the selected hierarchy row
  and library category. Text and icons on it are white, and white on it is 4.6:1, which passes
  WCAG AA for small text (Figma's #0D99FF is 3:1, which fails it). It is a theme value the user
  can change (`accent`; the kettle menu offers blue, violet, pink, teal and rust, each checked
  for 4.5:1 with white). Everything else is neutral: white at a few strengths on the frost. **No other UI
  colour** (no live green): switches are monochrome, on = a near-white track with a dark knob
  at the right, off = a faint outlined track with a dim knob at the left, so a card full of
  "on" switches stays quiet and blue keeps meaning one thing. "Playing" is shown with the play
  icon, not a coloured dot. Amber (waiting on you) and red (#D93A3F, errors) stay for
  warnings only. Other people and agents each have their own colour (below), also with white
  text on it and also at least 4.5:1: pink #D03A70, teal #0B7F6F, violet #7C4DEB for agents.

## The shell (decided 2026-12-19, third round)

The user's direction after three rounds of mockups
(https://claude.ai/artifact/Ug9ywm8X6wtJhYnFur7kpR, pages "Round 3 · the shell", "Round 4 · the gaps" and "Round 5 · play and live edit" and "Round 6 · a lighter corner"; round 2
is kept on its own page for comparison). Figma's proportions: two side panels that grow out of
two anchored corners, a tool pill at the bottom, and the project as a library you call up.
Everything floats over the full-screen game as frost, 12 px from the edges; the side panels are
256 px wide.

- **Two anchored corners, no separate top bar.** There is no mode pill in the middle any more.
  - **Top left: the scene corner** (round 10, 2026-12-21). The Kettle menu, **Scenes ▾** and the
    panel toggle; no search button (the hierarchy has its filter; Ctrl K still opens the command
    bar) and no History (it moved to the right corner in round 8). **Scenes** opens a small window
    listing the project's scenes, the open ones first: **click a name to go to that scene** (it
    opens alone), **+ to add it** to the scenes already open, **− to take an open one out**, and
    *New scene*. Opened (H, or its toggle), the corner grows down into the full-height
    **hierarchy**: a filter and **one long list of every open scene**, each a header with its
    objects under it, then what the game keeps between scenes; drag objects between scenes and see
    them all at once.
  - **Top right: the people corner** (round 8). A panel toggle, the people here (overlapping
    avatars; an invite circle while you're alone), **History** and **Share**. The run is in its own
    pill at the top centre (see *Running or stopped*).
    Nothing under it. Opened (I, its toggle, or selecting something), it grows down into the
    full-height **inspector**; with nothing selected the inspector shows the scene's own settings
    (sun, sky, fog, music).
  - Collapsed, each corner is just its one-line pill: no tabs peeking from the edges.
- **Bottom centre: the tool pill.** From the left: **Library** (P), then Select (Q), Move (W),
  Rotate (E), Scale (R). While something is selected, Local/World (X) and Snap (Ctrl) join them.
  Last, a ▾ opens *Tools in the pill*: a switch per tool, drag to reorder, saved per workspace,
  Reset (groups: Transform, With a selection, View, From this game: Bards' Sculpt terrain, Paint
  and scatter, Water). The active tool is blue. Nothing else lives in the pill.
- **The library is the project, as an overlay.** Library (P) opens a large frosted window over
  the middle of the game, which dims slightly behind it (Esc closes it). Left: categories with
  counts (Everything, Prefabs, Models, Materials, Profiles, Sounds and music, Scripts, Scenes)
  and folders. Middle: assets as large tiles with how often each is used ("used 212×", "not
  used"), most used first; search, grid/list, New, Import at the top. **Click an asset to edit
  it right there:** an editor pane opens on the library's right with its fields, where it lives,
  and what uses it ("Used by 3 in Overworld" as chips that select them); a profile's sliders
  change the running game live, in Edit and in Play. This is where ScriptableObjects
  (profiles), materials and other data are edited, without leaving the game. **Drag an asset
  into the world to place it:** the library steps aside, the asset follows the cursor as a
  ghost on the ground with a readout of where it will land, release drops it, Esc cancels.
- **Adding an object:** the **+** in the hierarchy (Ctrl Shift N) opens a searchable menu:
  Basic (Empty, Cube, Sphere, Plane, Light, Camera, Sound) and From this project (the most-used
  prefabs, then *All prefabs…*, which opens the library). It says where the object goes
  ("inside Player, in front of the camera"). The scenes' + makes a new scene.
- **No saving.** Like Figma: every change is written as it's made (into the edit layer, as today),
  so there's no Save button, no unsaved count and no "save changes?" prompt on switching scenes or
  quitting. Undo (Ctrl Z) covers recent steps and toasts keep *Put back*. **History** (the clock
  in the scene corner) lists every change to the scene, newest first, by whom (you, a
  bandmate, an agent and what it was asked), older days grouped; *Name this version* pins a
  point; clicking an entry previews the scene as it was, and *Restore* goes back to it.
- **Editing together, live.** Each person has a colour (you: the highlight blue; then pink,
  teal, violet for an agent…), always with white text on it. Their avatars sit in the session
  corner. Others' cursors carry their name and what they're doing; their selections are
  outlined in their colour with a name tag; the hierarchy shows a small avatar beside what each
  person has selected; a collapsed component card shows the avatar of whoever is in it. **A
  value someone is editing:** the whole field row (label and input) is highlighted in their
  colour, a light fill with an outline, and their name sits on a small tab attached to the
  highlight's top-left edge. The input keeps its size; nothing in the row moves to make room.
  Changes arrive as toasts with *Put back*. Clicking an avatar follows that person's camera (a
  frame in their colour and "Following Mira's view · Stop (Esc)"). Someone in Play sees edits
  live. An agent's area of work is outlined dashed in its colour with its progress and Stop.

## Running or stopped, editor shown or hidden (fifth round, 2026-12-20)

The user dropped "the game is always running". There are two separate switches, and any mix of
them is allowed:

- **The game is running or stopped.** *Play* (Ctrl P) starts the scene from its base state in the
  same window, with no build and no boot screen; *Stop* (Ctrl P again) ends the run and the scene
  is back exactly as it starts. While running there is also **Pause** (F2). No Restart button
  (the user, 2026-12-20): Stop then Play does it.
- **The editor is shown or hidden** (round 10: **Editor | Game**, F4; there is no separate F1), whether running or not. Hidden while running is
  "playing": the game's camera, its HUD, and all of the mouse, keys and pad. Shown while running
  is the editor over the running game: the free camera (right-drag look, WASD/QE fly, Alt-drag
  orbit, F frame, scroll dolly; Unity's scene-view keys), picking, gizmos, panels, and the game
  doesn't get input. Hidden while stopped is a clean view of the scene. Showing the editor
  doesn't pause the game; F2 does.
- **Stopped, edits change the scene itself** (its base state). Nothing to save, as before: every
  change is kept as it's made, with History.
- **Running, each object's *Save play mode edits* decides** whether your edits to it are kept (below). Values the game
  itself changes are shown live in the inspector.
- **Keys:** Ctrl P Play/Stop, F4 Editor/Game, F2 Pause, F3 Step, Ctrl L Save play mode edits. No
  key left of 1: on Japanese keyboards that key switches the input method. Remappable; no editor
  buttons on a gamepad by default (an optional Select + Start chord and a VR button).
- **Editing together.** There is one world, so running or stopped, paused or not, is the
  session's: a toast says who pressed what. Showing
  or hiding the editor is per person. In a multiplayer game each person who hides the editor
  while running plays their own player; in a single-player game the first one plays and anyone
  else can watch through the game camera or **Take over**.

**How these states show (round 10, 2026-12-20).** After rounds 8 and 9 (an Editor toggle, then a
Game toggle and a 3-way Game · Watch · Fly switch in the run pill: too long and confusing), the
user settled on three separate places:

- **The run pill: Pause · Play · Step over Editor | Game** (2026-12-21: one element near the top,
  where Unity people expect Play). Three equal buttons on top, so Stop lands where Play was. **Pause** works before Play too (the run starts paused on its first frame);
  **Step** (F3) advances one frame. Play is blue; running, it becomes the blue Stop with the run time.
- **The run pill stays one row.** What happens to your changes at Stop is set per object, in the
  inspector: *Save play mode edits* (below).
- **Editor | Game is the run pill's second row** (F4), like Unity's Scene and Game windows. **Game:** you
  see and control the game: its camera, your keyboard and mouse, and the rest of the editor (the
  corners, hierarchy, inspector, the whole tool pill) hides; only the run pill stays.
  **Editor:** you control the camera and edit with the hierarchy and inspector; everything comes
  back as you left it. Play switches to Game, Stop to Editor, and you can switch any time without
  stopping. A gamepad always drives the running game.
- **No full screen button** (2026-12-21): Game already hides the editor.
- **Choices and pressed toggles** (Editor | Game, Pause before Play, the brushes' Place | Erase)
  show the current one with the same soft fill as an open panel toggle, never a near-white block.
- **Keys are drawn on the controls:** a small dark badge on each control's bottom-right corner, no
  outline. **Hold Alt** to see every key; they show only then, in Game too (showing them by
  themselves in Game was too messy). A pair shows its key only on the option it switches to.
  Tooltips on hover still name each control and its key. No strip of reminders.
- **The people corner** (top right): the inspector toggle, the avatars, History and Share. Avatars and Share open *People and sharing*: who is here, where, what they're doing,
  editing or playing; *Copy invite link*, *Invite by name*, *Follow…*.

The top left is *where* (scenes), the top centre *the run*, the top right *who and when*
(people, History, Share), the bottom pill *what you do* (library, tools, console).

## Show only what's needed

- **Resting Edit view:** the world, the two corner pills and the tool pill (see The shell).
  Nothing else.
- **Select something:** the people corner grows into the inspector, showing only that object's fields
  that matter (profile values first; engine plumbing folded away under "More"). Deselect and it
  slides away.
- **Hierarchy:** inside the scene corner, collapsed until asked for (H, its toggle, or the
  command bar).
  Most of the time you pick in the world or search, not browse a tree.
- **Tools:** the active tool's options appear beside it only while it's in use. The brush size
  shows while sculpting, and the keys show near the cursor while a tool runs.
- **Changes:** each edit appears as a toast at the bottom ("Trot stride 2.2 → 2.4 · Undo") and
  fades. The full feed and timeline open on demand.
- **Workspaces** (Tune, World, UI, Audio, Perf) decide which panels and tools are offered, not
  which are shown at once.
- **Nothing permanent but the pills.** Every panel can be summoned, pinned or dismissed. Pinned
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
- **The inspector lists the thing's components** as cards: a title and an on/off switch, and the
  fields when open. A folded card shows nothing under its title (no value preview). A behaviour that reads a profile shows the profile and how many share it, and links
  to its script. Below the cards: what it's linked to ("pulls Caravan 0").
- **Use the familiar names.** Position, Rotation, Scale, Component, Add component: the words
  Unity users already search for. A name changes only where the familiar one is wrong.
- **Labels above values, never beside them.** Each field is a small label with its value(s)
  across the whole width under it, so the panels stay a fixed 256 px and nothing truncates: a
  long field name gets the whole line. Vectors are three chips with a small X/Y/Z letter in the
  axis colour. Two short values (numbers, toggles, short enums) share a line side by side, so the
  stacked layout costs little height. Lists are rows with their index; nested classes fold.
- **No resizing, no dragging panels around.** The side panels have one width. Anything that
  needs room (a long list, a curve, a big nested class, a table) has *Open large*, which opens
  it in the library's editor pane, the wide window in the middle of the screen.
- **Several selected.** The hierarchy rows and the outlines all turn blue; the inspector's header
  says "3 objects · 2 Birch, 1 Stone" with a chip per object (a click narrows to it). It shows
  only the components they all have. A value that differs shows **—**; typing a value sets it on
  all of them, as one undo step. A component on only some of them is named at the bottom with
  "select only those".
- **Add component** is a search grouped Engine / This game, plus "New component…". That writes a
  C# file from a template and adds it at once, live through hot reload.

## Save play mode edits (round 10, 2026-12-21; replaces Edit | Test, "Start and Now", the Apply buttons and the Live switch)

The user found per-value Apply buttons, counts and an Apply all bar too busy (2026-12-20), then
moved the run's Edit | Test into the inspector (2026-12-21): **we can't guarantee the hierarchy at
runtime** (things get spawned and destroyed), so the choice belongs to the objects that were in the
scene when Play was pressed, one at a time.

- **Stopped, edits change the scene,** as always; nothing to save, with History.
- **Running, a scene object shows *Save play mode edits*** at the top of the inspector: one
  toggle in its own container, faint when off and blue when on. **On:** what you change on that
  object is kept in the scene at Stop, exactly as if you had made it stopped (History records it);
  only your edits, never what the game did. **Off:** your changes last until Stop, like Unity's
  play mode.
- **Each object remembers its own setting for the run;** every object starts with the default,
  **Preferences › Save play mode edits** (off unless you change it). Ctrl L flips it.
- **No toast for edits** (the user, 2026-12-20: a callout with Keep on every edit "will just get
  distracting"); Stop's toast is the one place to keep what wasn't saved.
- **Spawned objects** (made by the game while running) have no toggle and **can't be kept**: they
  always go at Stop. A plain **"spawned" tag** in the hierarchy (never greyed: grey means inactive)
  and a dashed outline in the world.
- **Active state is in the hierarchy,** not by the inspector's title: an inactive object's row is
  dimmed, and hovering a row shows the switch that turns it on or off.
- **Nothing per value.** No Apply buttons, no counts in the top bar, no change list. What drives a
  value is still written under it (gear, "Player Controller"), and folded components show only
  their title and switch. All switches are one small, quiet size.
- **Assets edited while running** (profiles, materials in the library) follow the default.

## Terrain brushes (round 7, 2026-12-20; drawn before the user has seen it)

Terrain is one tool in the tool pill (T). While it's the tool, its brushes fill the pill's second
row (Raise, Lower, Smooth, Flatten, Set height, ▾ more sculpt brushes; Paint, Scatter, Grass) and
the inspector shows the brush: size, strength, a falloff curve to drag, the brush's own choices
(ground-layer swatches, prop tiles with where-they-may-go rules, a picked height, Grow/Mow), which
edit layer the strokes go into, and the overlays. In the world, one white ring (never a colour per
brush, so blue keeps one meaning) with the falloff dashed inside, a small label with the brush and
its size, and its keys floating under it. Hold Tab for every brush on a wheel at the cursor, the
same on a pad and in VR. Sizes in `docs/EditorSpec.md` 4.15.

## The console

- **Lives in the tool pill**, on the right: a console button (C) with a red count of errors since
  the last look. It's in *Tools in the pill* under "Always", so it can be moved but is on by
  default.
- **An error while running** shows one toast above the tool pill: the exception, the method,
  the line and the object ("NullReferenceException in HorseGait.Update · line 88 · Horse 2"),
  with *Open* and *Pause on errors*. Repeats of the same error don't make new toasts.
- **The console window** is an overlay like the library (Esc closes it): filters on the left
  (Everything, Errors, Warnings, Messages, Changes; from This game, Engine, Agents, people),
  a search, *Pause on errors*, *Group repeats* (on: "14×"), Clear. The selected entry shows on the
  right: the message in full, the stack trace with the game's frames first and engine frames
  folded, *Open HorseGait.cs:88* (in the code editor), *Select Horse 2*, *Ask the agent*.
- Errors also land in the activity feed, so one place has everything that happened.

## The kettle menu

The kettle mark at the far left of the scene corner opens the project menu, Figma's logo menu:
the project's name and size, *Switch project…*, *Project settings*, *Build and publish…*,
*Preferences*, *Theme* (Frost, Solid dark, Daylight, High contrast; the highlight colour; glass
or solid panels), *Keyboard shortcuts*, *Help and docs*, *Quit*. Each opens its own window over
the game, like the library.

## Glass you can always read

- **The tint follows the light behind each panel.** The renderer already blurs the frame for the
  glass; its smallest level gives each panel's average brightness for free. The tint is raised
  from light (.35–.5) over dark scenes to about .75 over bright ones (snow, fog, sun on water),
  and the blur dims highlights slightly, so white text keeps at least 4.5:1. Changes ease over a
  quarter second, so a flash doesn't make the panels flicker.
- **Cheap on purpose.** The blur runs once a frame at quarter resolution, shared by every panel
  (about the cost of one post effect). The Perf workspace shows the editor's own cost and has
  *Measure without the editor*, which hides the editor for a few frames and reports the game's
  own frame time.
- **Solid panels** are a theme choice (Kettle menu > Theme > Panels: Glass · Solid) for people who
  prefer them, for very busy scenes, or for slow machines.

## Undo when editing together

Ctrl Z undoes your own changes only, newest first, as in Figma. If someone changed the same value
after you, undo still puts yours back and the toast says so ("Tomás had changed it since ·
Undo that too?").

## How it behaves

- **Never saved.** Play/Stop, Pause and Step are in the run pill; speed is in
  the command bar. Every change to the base is kept as it's made; History replaces saving (The shell).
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
- **Tools.** The tool pill at the bottom (The shell); Q W E R for select, move, rotate and scale
  (Unity's keys). The pill has a maximum width (about 520 px); past it, extra tools go to a second
  row rather than making it wider. The View group (Colliders, Navmesh, Wireframe, Gizmos, Camera
  speed, Field of view) is off by default and added from *Tools in the pill*. Tool wheels
  on a gamepad and in VR. While a tool runs, its keys show near the cursor.
- **Selection.** A blue outline and a name tag (white text on blue) on the object, with what it's doing now
  ("Horse 0 · trotting").
- **Jobs.** Background agents' work sits in its own panel, which comes up when a job starts.
- **Gamepad and VR.** Every panel is reachable with a pad, using one focus model for every
  panel. In VR the same panels float in space (M10).

## Delight, in small doses

- The kettle mark in the corner breathes a wisp of steam while an agent works, and is still when all is quiet.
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
10. The 2026-12-19 shell (third round): the scene corner growing into the scene panel and
    hierarchy; the session corner (people, Play/Stop, Pause) growing into the inspector;
    no top-centre pill and no edge tabs; the tool pill with Library first and *Tools in the
    pill*; the library overlay (browse, edit assets in place, drag to place); the blue
    highlight as a theme value; Play keeping a compact session pill with its keys, and F1
    to switch; + in the hierarchy and the scenes;
    no saving (History, named versions, Restore); presence for editing together.
11. The fourth round (the gaps): runtime objects with Keep; the console (button and count in the tool pill, error
    toast, console window); labels above values in a fixed-width inspector with *Open large*;
    several selected; the kettle menu; the tool pill growing a second row with the View group;
    the adaptive glass tint, *Measure without the editor* and solid panels; undo your own
    changes; the accessible highlight and people colours.
12. The fifth round: Play/Stop (Ctrl P) and the editor shown/hidden (F1) as two switches, shown
    in the session corner (option A: Play becomes Stop with the run time, Pause beside it; a
    compact pill when hidden); no Restart; round 8: the run in a top-centre pill (Editor | Pause · Play · Step | Live; Pause
    before Play starts paused; Step F3), people, History and Share at the top right; round 6
    (replaced): one joined run control, Play | Live edit
    stopped and Pause | Stop + time | Live edit running, no menu; Live edit a pen / crossed-pen
    switch on it; keys shown on hover and floating under the hidden pill, never on the buttons;
    people and sharing from the avatars; no toast for edits either way (on: your edits are kept;
    off: they last until Stop, with *Keep them* in Stop's toast); what drives a value written under it; no previews under folded components.
    Round 10 (replaces rounds 8 and 9's run pill): Pause · Play · Step; Editor | Game (F4; Game hides the rest
    of the editor), first in the tool pill, then (2026-12-21) the run pill's second row; keys as small badges on the controls, shown
    only while Alt is held; then (2026-12-21) *Save play mode edits* per object in the inspector
    (default in Preferences), spawned objects tagged, active state in the hierarchy (dimmed rows, a
    switch on hover), one small quiet switch, the optional camera tool, Scenes ▾ (go to / + add /
    − remove) and the hierarchy as one list of open scenes; no search button, no full screen.
