# The Kettle editor — look and feel

Written 2026-12-18 with the user. The aim: **clean, modern, fresh, usable, functional and
delightful**, borrowing from the best tools. It's a tool: quiet, clear, obvious what to do next,
never in the way of the game. It has a little personality, and the user can restyle it. Mockups:
https://claude.ai/artifact/5x2nh4gxnwGRsosq3wfjrS (A Workshop, B Glass, C Daylight, Live mode,
the inspector up close, and today's editor). This doc is the merge of them. The shell (what sits
on screen and where) was redrawn with the user on 2026-12-19:
https://claude.ai/artifact/Ug9ywm8X6wtJhYnFur7kpR. Where the two differ, **The shell** below wins.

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
(https://claude.ai/artifact/Ug9ywm8X6wtJhYnFur7kpR, pages "Round 3 · the shell" and "Round 4 · the gaps"; round 2
is kept on its own page for comparison). Figma's proportions: two side panels that grow out of
two anchored corners, a tool pill at the bottom, and the project as a library you call up.
Everything floats over the full-screen game as frost, 12 px from the edges; the side panels are
256 px wide.

- **Two anchored corners, no separate top bar.** There is no mode pill in the middle any more.
  - **Top left: the scene corner.** A panel toggle, the open scene's name with a chevron (the
    scene list: the build list, then other scenes, then *New scene…*, with a filter), **search**
    (Ctrl K: the command bar; results grouped Objects in this scene, Assets, Do) and **History**.
    Nothing under it (no project name or object count). Opened (H, or its toggle), the corner
    grows down into the full-height **scene panel**: the open scenes (with + for a new scene)
    and the **hierarchy** under them (filter, tree, + to add an object), and what the game keeps
    between scenes at the bottom.
  - **Top right: the session corner.** A panel toggle, the people here (overlapping avatars; an
    invite circle while you're alone), **Pause** (F2), **Restart** (Ctrl R) and **Play** (blue).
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

## Two modes: Play and Edit

The game never stops or reboots: it runs the same in both. The modes only decide who gets your
keyboard, mouse and pad, which camera you look through, and whether the editor's UI is up.
Switching is instant and loses nothing, so there is no third, in-between state (no Unity-style
"Esc frees the cursor while still in Play"): to reach the editor, go to Edit, where the game is
still running exactly where you left it.

- **Play** (the blue Play button in the session corner). You're playing: the game's input, the
  game's camera, the game's HUD; the panels and the tool pill hide. **The session corner stays**,
  in one state (it doesn't fade or change), as a compact pill: the people here, "Playing",
  Pause, Restart and an **Edit** button, each with its key shown on it: **F1** Edit,
  **F2** Pause, **Ctrl R** Restart. The game owns the mouse in Play, so these are used by their
  keys; to click, go to Edit. Ctrl K still opens the command bar over the game, and a change
  still shows as a brief toast.
- **The Play/Edit key is F1.** The key left of 1 (`~`) was considered and dropped: on Japanese
  keyboards that key switches the input method, and on others it prints different characters.
  F1 is on every keyboard, games almost never bind it, and it sits next to F2 (Pause). In the
  editor it always belongs to the editor. Remappable. On laptops whose F-keys need Fn, the
  remap is the answer. No editor buttons
  on a gamepad by default (the game owns the whole pad); an optional chord (hold Select + Start)
  and a VR button can stand in for the key.
- **Edit.** The scene view. The camera leaves the player and flies freely from where it was:
  right-drag to look, WASD/QE to fly, Alt-drag to orbit, F to frame the selection, scroll to
  dolly. These are Unity's controls, so your hands already know them. Click picks things in the
  world; gizmos move, rotate and scale them. The corners, the tool pill and the library are
  here. The world keeps running (Pause is one key), so you see the horse trot while you tune it.
- **Switching back** to Play puts the camera back on the player smoothly, where they are now.
- **Per person.** When editing together each person has their own mode and their own editor
  (camera, selection, open panels): Tomás can be playing, walking the bard, while you edit beside
  him. Play only changes who has *your* controls; nobody is pulled into or out of Play.
- **Who controls what in Play.** In a multiplayer game, each person who presses Play controls
  their own player, as the game's own multiplayer does. In a single-player game there is one
  player: the first to press Play controls it; anyone else who presses Play watches through the
  game camera and can **Take over** (the one playing sees a toast and goes back to Edit).
- **Pause and Restart belong to the world, not to a person.** There is one running world, so
  pausing pauses it for everyone. That's fine (people look at the same thing), but it must
  never be a surprise: a toast tells everyone who paused or restarted. **Restart can be undone:**
  it keeps a snapshot of the world just before, and the toast has *Back to before*, so someone
  restarting mid-playtest costs nobody their run.
- **Edit with the game camera** (a toggle in Edit): keep the play camera but get picking and
  panels. Good for tuning a HUD or framing.
- **Split** (optional, later): a second view, picture-in-picture, showing the game camera while
  you fly in Edit, or the other way round.

## Show only what's needed

- **Resting Edit view:** the world, the two corner pills and the tool pill (see The shell).
  Nothing else.
- **Select something:** the session corner grows into the inspector, showing only that object's fields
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
- **The inspector lists the thing's components** as cards. Each has a one-line
  summary when folded ("Rigidbody · dynamic · 450 kg"), an on/off switch, and only the key fields
  when open. A behaviour that reads a profile shows the profile and how many share it, and links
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

## Start and Now: what's authored, what's live

The game never stops, so things in it move and change while you edit. Every object that is part
of the scene has a **Start**: its values when the scene begins (what Restart gives you, what
the scene file stores). While the game runs, the object has a **Now** that drifts from it: the
bard walks, the horse trots, a bandit loses health.

- **You edit the Start, and the running game takes the change at once** wherever the game hasn't
  taken that value over: tuning a speed, a colour or a material feels exactly live. This is the
  default and needs no thought.
- **Values the game has taken over are marked** with a small gear and what drives them
  ("Player Controller", "Physics", "Animator"), and the value under the field reads "now 412.6,
  18.0, -96.3". Editing such a value changes the Start; the running copy keeps doing what the
  game tells it until Restart, or *Reset to start* on that object.
- **In the world, a moved object shows its Start as a ghost**: a blue silhouette where it
  begins, a dotted line to where it is now, with the handles on the ghost. So "where does the
  horse start?" is answered by dragging the ghost, and placing things that must be in a set spot
  when the game boots is the same as in Unity's edit mode. An object that hasn't moved has no
  ghost: Start and Now are the same place.
- **Now** (a Start | Now switch at the top of the inspector, shown only when they differ) edits
  the running game only: a nudge or a cheat for testing. Those values get a dashed outline, the
  handles move to the live object, and a toast says "Moved Bard for now · Keep as start · Undo".
  The inspector counts them ("1 change") with *Keep as start*. They're gone at Restart.
- **Objects the game spawned while running** (projectiles, effects, a spawned enemy) are listed
  in the hierarchy in grey italics marked *runtime*. They have only a Now. **Keep** (on the row,
  or in the inspector) turns one into a scene object with its current values as its Start.
- **History holds Start changes** (they're the authored data). Now changes go to the activity
  feed only.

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
Undo that too?"). Restart is in the undo list too (*Back to before*).

## How it behaves

- **Always live, never saved.** Pause and Restart sit in the session corner; step and speed are in
  the command bar. Every change is kept as it's made; History replaces saving (The shell).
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
    hierarchy; the session corner (people, Pause, Restart, Play) growing into the inspector;
    no top-centre pill and no edge tabs; the tool pill with Library first and *Tools in the
    pill*; the library overlay (browse, edit assets in place, drag to place); the blue
    highlight as a theme value; Play keeping a compact session pill with its keys, and F1
    to switch; + in the hierarchy and the scenes;
    no saving (History, named versions, Restore); presence for editing together.
11. The fourth round (the gaps): Start and Now (start ghosts, driven-by marks, the Start | Now
    switch, runtime objects with Keep); the console (button and count in the tool pill, error
    toast, console window); labels above values in a fixed-width inspector with *Open large*;
    several selected; the kettle menu; the tool pill growing a second row with the View group;
    the adaptive glass tint, *Measure without the editor* and solid panels; undo your own
    changes; Restart with *Back to before*; the accessible highlight and people colours.
