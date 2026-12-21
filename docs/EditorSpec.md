# Building the editor's look: the measured spec

`docs/EditorLook.md` says **what** the editor is and **why**. This file says **exactly how it looks**,
so an agent can build it without the mockup canvas. Where the two disagree, EditorLook wins on
behaviour and this file wins on pixels. Written 2026-12-20 from the round-6 boards.

What's here:

- `docs/editor-look/boards/*.jpg`: the target screens, 1600 × 900, one per state (list below).
  Put your headless screenshot next to the matching board and compare.
- `docs/editor-look/icons/*.svg`: every icon the shell uses (82 + the remote cursor), with
  `icons.json` (name → SVG, stroke width, filled or not) and `sheet.png` (all of them at 24 and
  16 px, so you can see them without a viewer). They were drawn for Kettle and carry the engine's
  licence; nothing to add to `THIRD_PARTY.md`.
- The live canvas (pages "Round 3" to "Round 6"): https://claude.ai/artifact/Ug9ywm8X6wtJhYnFur7kpR

All sizes are logical pixels at UI scale 1 on a 1600 × 900 window; multiply by the editor's UI
scale (DPI). Colours are written as CSS (`#RRGGBB`, `rgba(r,g,b,a)` with `a` from 0 to 1).

## 1. Tokens

These go in the theme file (`src/Kettle.Editor/Themes/Frost.json`). The **Key** column names the
existing key where there is one; **new** means add it. Other themes (Solid dark, Daylight, High
contrast) set the same keys.

| Token | Frost value | Key | Notes |
|---|---|---|---|
| Highlight | `#2270E8` | `accent` (today `#E8894A`: change it) | Selected, active, yours. White on it is 4.6:1. The only UI colour. |
| Text on highlight | `#FFFFFF` | new `onAccent` | Never dark text on blue. |
| Text | `#FFFFFF` | `text` | |
| Text, secondary | white at .85–.88 | `textDim` (`#FFFFFFB0` today: raise to `#FFFFFFE0`) | Subtitles, counts, field labels. Never below .8 on glass: it must stay 4.5:1. |
| Text on light | `#1D2623` | `textOnLight` | Dark text on near-white chips (keycaps, switches' knob, "Keep"). |
| Text shadow | `0 1px 2px rgba(0,0,0,.45)` | new `textShadow` | On all white text on glass; none on blue or white fills. |
| Danger | `#D93A3F` | `danger` (today `#FF7A70`: change it) | Error badge, error icon tile. 4.5:1 with white. |
| Warning | `#F2B84B` | `waiting` | Amber, warnings only. |
| Glass tint | `rgba(20,26,24,.50)` over a dark scene, up to `.74` over a bright one | `panel` + new `panelTintMax` | Adaptive per panel (§2). |
| Overlay tint | `rgba(20,26,24,.66)` | `panelBright` | Library, console, kettle-menu windows. |
| Solid panel | `#1E2422` | `panelSolid` | When Panels = Solid. |
| Scrim behind an overlay | `rgba(10,14,12,.28)` | `scrim` (today `#00000000`) | |
| Glass top edge | inset `0 1px 0 rgba(255,255,255,.20)` | new `panelEdge` | A 1 px highlight inside the top edge. No other border. |
| Panel shadow | `0 8px 30px rgba(0,0,0,.18)` | `shadow` | |
| Control fill | `rgba(255,255,255,.12)` (chips, inputs), `.14` (buttons) | `control` | |
| Control hover | `rgba(255,255,255,.16)`, | `controlHover` | |
| Control on (toggled, not the tool) | `rgba(255,255,255,.20)` | new `controlOn` | Panel toggles when open, grid/list. |
| Near-white fill | `rgba(255,255,255,.92)` | `controlActive` | Switch track on, strong buttons ("Keep", "Copy invite link"), "Editor F1". |
| Separator | `rgba(255,255,255,.16)` (rules), `.28` (pill dividers) | `separator` + new `separatorStrong` | |
| People | you `#2270E8` (follows `accent`), then `#D03A70`, `#0B7F6F`, agents `#7C4DEB` | new `people` (a list) | Each ≥ 4.5:1 with white. More people: `#B4532A`, then repeat. |
| Highlight choices | `#2270E8`, `#7C4DEB`, `#D03A70`, `#0B7F6F`, `#B4532A` | new `accentChoices` | The kettle menu's swatches. |
| Axis letters | X `#F08A8A`, Y `#9BD98A`, Z `#8AB8F5` | `axisX/Y/Z` (close enough today) | Only the small letter in a vector chip. |
| Radius | panels 16; overlays 22; menus and popovers 14; toasts 13; tool buttons 11; buttons, rows, inputs 9; value chips 7; key caps 5 | `radius` (add `overlay`, `menu`, `chip`) | |
| Spacing | 4 px grid; screen inset 12 | `spacing` | |
| Motion | 150 ms ease-out (120–180) | `motionMs` | Off under reduced motion. |

**Type.** The mockups use Inter; Kettle uses the theme's `ui` font (Segoe UI Variable on
Windows). Match the size and weight, not the face. Numbers, times, paths and key caps use the
`mono` font.

| Use | Size | Weight |
|---|---|---|
| Overlay title ("Library", "Console") | 15 | 700 |
| Inspector title ("Bard"), menu items, popover names | 14 / 13 / 13 | 700 / 400 / 600 |
| Scene name in the corner | 13 | 700 |
| Rows, buttons, section titles, toasts | 12 | 400; section titles 600 |
| Field labels, subtitles, counts, captions under switches | 11 | 400 at .85–.88 |
| Value chips | 11 | mono 400 |
| Small caps headings ("KEPT BETWEEN SCENES", "FOLDERS") | 10 | 600, upper case, letter spacing .06 em, .8 |
| Key caps ("F1", "Ctrl P"), badges, avatar initials | 10 (initials 9) | 700, mono for keys |

## 2. Glass

- **Every floating thing is glass:** the world behind, blurred (24 px radius in the mockups;
  Kettle's quarter-resolution blur level that looks the same), saturation ×1.4, then the tint,
  then `panelEdge` and `shadow`. Text on it is white with `textShadow`.
- **Adaptive tint.** Per panel, read the average luminance behind it from the blur's smallest
  level. Map it to the tint's alpha: .50 over dark and mid scenes, rising to .74 over bright ones
  (also dim the blurred world by ×.8 there). Ease changes over 250 ms. The test: R4BrightAdaptive
  must read as well as R3Both.
- **Solid** (Kettle menu › Theme › Panels): no blur, `panelSolid`, same layout. Board R4Solid.
- Nothing has a visible border except the 1 px top-edge highlight.

## 3. The screen

```
12 ┌──────────────┐          ┌─ the run ─┐          ┌──────────────┐ 12
   │ scene corner │          │ ⏸ Play ⏭ │          │ people corner│
   │  (40 high)   │          │Edit│Test │ ← running │  (40 high)   │
   └──────────────┘          └───────────┘          └──────────────┘
          open: full height, 12 from top and bottom              open: the inspector

                         ┌ toast (bottom 72) ┐
            ┌──── tool pill: Scene│Game | Library | Q W E R … (bottom 16) ────┐
```

- Corners: `left/right: 12`, `top: 12`, width **256**, padding 5, radius 16. Collapsed, a corner
  is one 30 px row (so 40 tall). Opened, the same panel grows to `bottom: 12`; its first row
  doesn't move.
- **The run pill:** centred, `top: 12`, padding 5 on every side, radius 16, buttons 30 high:
  40 high, the same as the corners and the tool pill. While running it grows a second row
  (Edit | Test) downward, so it is 74 high; its first row never moves. **Every pill is 40 high** (the user,
  2026-12-20: 48 felt too tall).
- **Pill padding rule:** a pill's padding is the same on all four sides, and a filled button at
  either end of a pill has a corner radius of (the pill's radius − its padding): 16 − 5 = 11.
- Tool pill: centred, `bottom: 16`, padding 5, radius 16, max width 720 (then a second row).
- Toasts: centred, `bottom: 72` (just above the tool pill), padding `8 8 8 12`, radius 13,
  gap 10, one line.
- Overlays (library, console): 1080 × 710, centred, `top: 56`, padding 14, radius 22,
  `panelBright`, the scrim over the whole game behind it.
- Menus and popovers from a corner: `top: 62`, aligned to the corner's outer edge, radius 14,
  padding 6. Kettle menu 280 wide, people 300. From the run pill: tooltips only, `top: 58` stopped, `top: 96` running.

## 4. Components

Each lists its anatomy left to right, then sizes. "Button" = 30 × 30, radius 9, icon 15–16,
transparent until hovered unless said otherwise.

### 4.1 Scene corner (top left) — boards R3Rest, R3Both

Row (30 high, padding 0, gap 2):
1. **Kettle menu** — `kettle` 18 + `chevron-down` 11, 30 high, radius 11, padding 0 6, gap 4.
2. **Scene name** — "Overworld" 13/700 + `chevron-down` 11, fills the rest (flex 1), 30 high,
   left aligned, ellipsis.
3. **Search** (`search` 15, Ctrl K), **Panel toggle** (`panel-left` 16, H; `controlOn` fill while
   open). History moved to the right corner in round 8.

Opened, under the row: a rule (1 px `separator`, margin 6 0), then:
- **Section header** "Scenes" (30 high, padding 0 6 0 10, 12/600) with a 24 × 24 `add` 13 button
  (radius 7) at the right.
- **Scene rows** — 28 high, radius 9, padding 0 10, gap 8: `scene` 13, the name (12), the object
  count (11, .8) right aligned. The open scene: `rgba(255,255,255,.16)` fill, 600.
- Rule, then "Hierarchy" header with `add` (Ctrl Shift N), then a **filter**: 28 high, margin 0 4 4,
  radius 9, `control` fill, `search` 12 + placeholder "Filter…".
- **Tree rows** — 28 high, radius 9, left padding 8 + 16 per level; a 10 px twisty (▸/▾ at 10 px,
  .85), the type icon 13 (`object`, `camera`, `sun`, `sky`, `terrain`, `folder`, `effect`, `music`),
  the name (12). **Selected:** `accent` fill, white 600 text, no shadow. **Runtime objects:**
  italic at .62 with a "runtime" tag (10) and, on hover, a near-white "Keep" chip (10/700).
  **Someone's selection:** their 18 px avatar (initials 8, 1.5 px border) at the right of the row.
- At the bottom: "KEPT BETWEEN SCENES" small caps (padding 6 10 2), then those rows.

### 4.2 The run pill (top centre) — boards R10Stopped, R10RunGame, R10RunEditor, R10RunEdit, R10EditTip

Round 10 (2026-12-20, the user). **The pill holds only the run**; how the run treats your changes
appears under it while the game runs; who has the camera and your keys is in the tool pill (4.9).

**Row 1, always** (gap 2, never changes width, so Stop lands where Play was):
1. **Pause** — 30 × 30, radius 9, `pause` 14 (stroke 2.6). A toggle that works **before Play
   too**: pressed while stopped (near-white fill, dark icon), the run starts paused on its first
   frame. F2.
2. **Play / Stop** — `accent`, 30 high, radius 9, white 12/700. Stopped: padding 0 11, gap 7,
   `play` 10 (filled) + "Play". Running: padding 0 10, gap 7, a 9 × 9 white square (radius 2) and
   the run time `02:14` (mono 12/600). Ctrl P.
3. **Step** — 30 × 30, radius 9, `step` 14 (stroke 2.2): one frame. Stopped, it starts the run
   paused and steps once; running, it pauses and steps. F3.

**Row 2, only while running in Editor** (margin-top 4; the pill grows down, 120 ms ease-out; at
Stop, or on switching to Game, it folds away: in Game nothing is being edited, so it has nothing
to say; the setting is kept and shows again in Editor): **Edit | Test**, a *choice* (below) filling the row's whole width, the two halves
equal (flex 1).
- **Test** (`flask`) — what you change lasts until Stop, like Unity's play mode. **Every run
  starts in Test** (the user, 2026-12-20), whatever the last run used.
- **Edit** (`live-edit`) — what you change on the running game is also kept in the scene, as if
  you had made it stopped (History records it). Only your edits, never what the game did.
- Ctrl L switches between them. Nothing toasts for edits either way (4.10).

**Choices** (Edit | Test here, Editor | Game in the tool pill): a row of buttons, gap 2, **no track
or fill behind them**. Each: 30 high, padding 0 11, radius 11, gap 6, icon 14 (stroke 2.2),
12/600. **The current one:** near-white `rgba(255,255,255,.92)` fill, dark `#1D2623` icon and text.
**The other:** plain white icon and text, no fill; hover `rgba(255,255,255,.14)`. Names say the
state: never an on/off switch, never a crossed icon.

### 4.3 Keys on the controls — board R10KeysHold

**A control's key is drawn on the control itself**, as a small badge on its bottom-right corner;
never a strip of reminders, never a key covering the control.
- **Badge:** `right: −3, bottom: −5` from the control's corner (it hangs just outside it, under
  the label), 14 high, padding 0 4, radius 4, `rgba(22,28,26,.94)`, shadow `0 1 3` at .3, **no
  outline**; the key in mono 9.5/700 white (`Ctrl K`, `F2`, `Q`). Above everything in its pill.
- **Hold Alt** (after 0.4 s, so Alt-drags don't flash them): every visible control with a key shows
  its badge until Alt is released.
- **Only while Alt is held**, in every state, Game included (the user, 2026-12-20: showing them
  by themselves in Game was "too messy").
- **A choice shows its key only on the option the key switches to** (F4 on Editor while in Game;
  Ctrl L on Edit while in Test), so the badge reads as "press this to go there".
- Hovering a control (editor has the mouse) still shows its tooltip: glass, radius 9, padding
  6 6 6 10, 12, what it does and a key cap (16 high, padding 0 5, radius 5, 10/700 mono,
  `rgba(255,255,255,.2)`): "Edit · keep what you change in the scene · Ctrl L", "Test · your
  changes last until Stop · Ctrl L", "Stop · Ctrl P", "Pause · F2", "Step one frame · F3",
  "Full screen · hide the editor · F1", "Game view · the game takes the camera and your keys · F4";
  with Pause pressed while stopped, "Starts paused · Step to advance a frame · F2".
- *Pause on errors* is in the console window and on the error toast. Nothing needs a menu.

### 4.3b People corner (top right) — boards R10Stopped, R8People

Row (30 high, padding 0, gap 2): **Inspector toggle** (`panel-right` 16, I; `controlOn` while
open) · **People**: avatars 24 × 24, overlapping by 7, 2 px border `rgba(20,26,24,.6)`, initials
9/700 white on the person's colour; alone, a dashed invite circle (`add` 11 on white .2); they open
*People and sharing* · spacer · **Full screen** (`full-screen` 15, F1: hides the editor, 4.5) · **History** (`history` 15) · **Share** (30 high, padding 0 11,
radius 9, `rgba(255,255,255,.14)`, 12/600; opens *People and sharing* at its invite buttons).
Opened (I, or selecting something), the corner grows into the inspector.

### 4.4 People and sharing — board R8People

Popover 300 wide. A row per person (padding 7 10, gap 10): a 28 px avatar, the name (13/600) over
where they are and what they're doing (11, .88), and "Editing" / "Playing" (11) at the right.
A rule, then buttons (26 high, radius 8, 11): **Copy invite link** (strong: near-white, dark
700 text), *Invite by name*, *Follow…* (`control` fill).

### 4.5 Full screen (the editor hidden) — board R9Hidden

**Full screen** (F1, or its button in the people corner) hides **all** editor UI: no corners, no
pills, no badges. While running it also switches to Game; F1 again brings back exactly what you had
(panels, Editor or Game). In Game, full screen only hides the two pills left. F2 and F3 still work and flash the run pill for 1.5 s (fade 300 ms) so you
see what changed. Stopped, full screen shows the scene from the current camera with nothing over it.

### 4.6 Inspector — boards R10RunEdit, R3Both, R3NothingSelected, R4Multi

The people corner, opened. Under its row: a rule, then:
- **Title row** — padding 2 10 0: the name 14/700 (ellipsis) and a 30 × 17 switch (the object
  active).
- **Subtitle** — 11, .85, padding 2 10 6: "Bard.prefab · Overworld › Player".
- A rule, then **sections and components**:
  - **Section header** (Transform): as 4.1's.
  - **Component header** — 30 high, padding 0 10, gap 6: twisty 10, the title 12/600 (flex 1),
    the avatar of whoever is in it (18 px), a switch (26 × 15). **Folded: nothing under it.**
    Open: 5 px space, its fields, then a rule.
- **Field** — the label **above** the value, never beside:
  - Wrapper padding 4 8 6. Label row 15 high, 11 at .88, margin under 3; a 5 px `accent` dot
    before it when the value differs from the default.
  - Values: one row of chips, gap 4, each flex 1: 26 high, radius 7, `control` fill, 11 mono,
    padding 0 7. Vectors: three chips, each starting with its axis letter (10/700, axis colour).
    Differing values in a multi-selection show **—** at .75.
  - **What drives it**, when the game writes this value: a line under the chips, 10 at .88, padding
    3 2 0: `settings` 10 (stroke 2.2) + "Player Controller".
  - Two short fields share a row (each flex 1). A row of fields has padding 0 2.
- **Profile line** under a component that reads one: 11, .85, padding 2 10 6, "Profile: Player
  Movement · shared by 3".
- **Add component** at the bottom: full width, 32 high, radius 9, `control` fill, centred
  `add` 12 + "Add component" 12.
- **Several selected:** title "3 objects", subtitle "2 Birch, 1 Stone · Wood 3", then chips per
  object (22 high, radius 7, 11) that narrow the selection; only shared components; a note at the
  bottom (11, .88).
- **Nothing selected:** the scene's settings as label/value rows (label 88 wide, 12; chip flex 1,
  26 high, with a 14 × 14 colour swatch where it's a colour) and at the bottom "Click something
  in the world, or press Ctrl K" (11, .88).

**Switch** (monochrome, never coloured): 26 × 15 (17 high for the title's 30 × 17), fully
rounded. On: track `rgba(255,255,255,.92)`, knob `#1D2623` 11 × 11 at the right, 2 px in.
Off: track `rgba(255,255,255,.16)` with a 1 px inner ring `rgba(255,255,255,.28)`, knob
`rgba(255,255,255,.75)` at the left.

### 4.7 Someone else editing a value — board R3Together

The whole field (label and value) gets a rounded highlight (radius 9, inset 0 2): a 1.5 px inner
ring in their colour and a fill of their colour at 20 %. Their name sits on a **tab** attached
to the highlight's top-left: 12 high, padding 0 5, radius 5 5 0 0, their colour, 10/700 white,
11 px above the field's top. Nothing in the row moves or shrinks. Their cursor in the world is
`cursor-remote` (20 × 22, their colour, white 1.5 px edge) with a label (their colour, 11/600,
radius 6, padding 2 7) "Mira · moving". Their selection: outline in their colour with a tag.

### 4.8 Selection in the world

Outline 2 px `accent`, radius 10, glow `0 0 14px` accent at 53 %. Tag 6 px under it: `accent`
fill, 11/600 white, radius 6, padding 2 7 ("Bard"). Hover only (not selected): a 1.5 px dashed
white outline and a plain white label with a text shadow.

### 4.9 Tool pill — boards R10Stopped, R10RunEditor, R10RunGame, R3Both, R4Error, R4Tools

Padding 5, gap 2, radius 16. Tool buttons 30 × 30, radius 9, icon 17 (stroke 1.8).
1. **Editor | Game** — a choice (4.2): `editor-view` + "Editor", `game-view` + "Game". F4.
   - **Game:** you see and control the game. The game's own camera, your keyboard and mouse go
     to the game (the cursor is the game's), and **the rest of the editor hides**: both corners
     (hierarchy, inspector, people), the tools. Only the run pill (one row: Pause · Stop · Step) and this
     pill, folded to just Editor | Game, stay. Like Unity's Game window.
   - **Editor:** you control the camera and edit: the free camera, your keyboard and mouse go to
     the editor, and the corners, panels and tools come back exactly as you left them (open or
     collapsed, scroll, selection). Fade 120 ms both ways.
   - **Play switches to Game; Stop switches to Editor.** Switch any time while running without
     stopping; the game keeps running in Editor. Stopped, Game shows the game camera where it
     sits in the scene, with the editor hidden the same way; your keys stay with the editor.
   - **A gamepad always drives the running game**, in Editor too (watch values in the inspector
     while you drive with a pad).
2. Divider: 1 px `separatorStrong`, margin 8 4.
3. **Library** — 30 high, padding 0 11, radius 11, gap 7, `library` 17 + "Library" 12/600.
   `accent` while open. P.
4. Divider.
5. **Select** Q, **Move** W, **Rotate** E, **Scale** R. The active one: `accent` fill.
6. With a selection: a divider, **Local** (`space-local-world` 15 + "Local"/"World", padding 0 10, X)
   and **Snap** (`snap` 17, Ctrl).
7. Divider, **Console** (`console` 18, C) with the error badge: top −4 right −5, min 16 × 16,
   radius 8, `danger`, 10/700 white, the count.
8. **▾** — 24 × 30, `chevron-down` 13: *Tools in the pill*.

**Second row** (View tools, when added): under a 1 px `separator` line with 4 px above and below:
`colliders`, `navmesh`, `wireframe`, `gizmos` (30 × 30, icon 17), a divider, `camera-speed` +
"1×" and `field-of-view` + "60°" (padding 0 10).

**Tools in the pill** popover (R4Tools): 520 wide, `bottom: 112`, two columns. Small caps group
headings (Transform, With a selection, Always, View, From this game); a row per tool (30 high,
icon 15, name and key, a switch); footer (11, .9, top rule): "Drag to reorder · past its width
the pill grows a row · saved per workspace" and *Reset*.

### 4.10 Toasts — boards R4Error, R5StopToast

One line, centred above the tool pill, gap 10. An icon 13, the text 12 (the key words **700**),
then 26-high buttons (radius 8, padding 0 9, 11): plain `rgba(255,255,255,.14)`, strong
near-white with dark 700 text.

| When | Icon | Text | Buttons |
|---|---|---|---|
| Stop after a run with edits made in Test | `stop` | Stopped · **3 changes** from this run weren't kept | **Keep them** (strong) |
| An error while running | `error` 14 in a 22 × 22 `danger` tile, radius 7 | **NullReferenceException** in `HorseGait.Update` · line 88 · Horse 2 | Open, Pause on errors |
| Someone else's change | their avatar 18 | **Mira** changed Fog · Thickness 0.30 → 0.35 | Put back |

**Edits never toast**, in Edit or Test (the user, 2026-12-20): in Test, the run pill's second
row is the only sign, and Stop's toast is the one place to keep them. A toast fades
after 4 s (paused while hovered); a repeat updates the same toast.
Fade in 120 ms, out 300 ms, rising 6 px.

### 4.11 Library — boards R3Library, R3LibraryEdit, R3Placing

The overlay (§3), column gap 12.
- **Top row** (gap 10): `library` 17 + "Library" 15/700; the search field (flex 1, 38 high,
  radius 11, 14, `search` 16, "Search everything in Bards…"); grid / list (30 × 30 buttons,
  `controlOn` on the current one); **New** and **Import** (36 high, radius 10, padding 0 12,
  `control` fill, 12); close (`close` 14 + "Esc" key cap).
- **Left, 180 wide** (right rule, padding-right 10): categories as rows 30 high with counts
  (current one `accent`); "FOLDERS" small caps; folder rows 28 high.
- **Middle:** "**Prefabs** · 48 · most used first" (12), then a grid of tiles: 6 columns (4 with
  the edit pane), gap 4. A tile: padding 10 4 8, radius 12, a 84 × 84 thumbnail (radius 14),
  the name (12) and use count (10, .85, "used 212×", "not used"). Selected: 2 px inner `accent`
  ring, `rgba(255,255,255,.14)` fill.
- **Edit pane, 320 wide** (left rule, padding-left 14): name 15/700 with *Open script*; the path
  (11); "Used by 3 in Overworld" and chips per user; group titles (12/600); value rows 32 high:
  changed dot, label 92 wide (12), a slider (4 high track `rgba(255,255,255,.25)`, `accent` fill,
  12 px white knob) or space, the value chip (mono, min 56, right aligned). Footer note in a
  `rgba(255,255,255,.1)` box.
- **Bottom line** (12, .92): "Click to edit · Drag into the world to place · …".
- **Placing:** the overlay hides; the asset follows the cursor as a ghost with a 2 px `accent`
  edge over a dashed `accent` ellipse on the ground (fill accent at 18 %); a small glass readout
  near the cursor ("Horse · on the path · 412, 18, -88", mono numbers); a banner at the top
  centre: "Placing **Horse** from the library · release to drop · Esc cancels".

### 4.12 Console — board R4Console

The same overlay frame. Top row: `console` + "Console", a filter field, *Pause on errors* and
*Group repeats* (label 12 + switch), *Clear*, close. Left 170 wide: Everything, Errors, Warnings,
Messages, Changes, then "FROM": This game, Engine, Agents, people. Middle: entries (padding 6 8,
radius 9, gap 9): a 20 × 20 icon tile (radius 6: `danger` for errors, white .22 warnings, .12
messages; icon 12), the text (12, ellipsis), where (11, .85), a repeat count chip ("14×", 10/700),
the time (mono 10, 52 wide, right). The selected entry: `accent`. Right 330 wide: the exception
(14/700), the message (12), buttons (*Open HorseGait.cs:88* strong, *Select Horse 2*, *Ask the
agent*), the stack in a `rgba(0,0,0,.22)` box (mono 11, line height 1.7, the game's frames first,
engine frames folded "… 3 engine frames"), a hint line.

### 4.13 Kettle menu — board R4Menu

280 wide from the scene corner. Header (padding 8 10 10): a 34 × 34 project tile (radius 9, the
project's colour, its initial 800), the name (bold) over "Kettle project · 1,204 assets" (11).
Items 32 high, 13, icon 15, key or › at the right (11, .85), rules between groups:
`switch-project` Switch project… Ctrl O · `settings` Project settings › · `build` Build and
publish… Ctrl B | `profile` Preferences Ctrl , · `theme` Theme › · `keyboard` Keyboard shortcuts
Ctrl / | `help` Help and docs F12 · `quit` Quit Kettle Ctrl Q.
Theme submenu (250 wide): a check by the current theme (Frost, Solid dark, Daylight, High
contrast); a rule; *Highlight* with five 18 px swatches (the current one ringed 2 px white);
*Panels* Glass · Solid.

### 4.14 States every control has

These aren't drawn on the boards; use these.
- Hover: `controlHover` fill (a strong/blue control: 8 % lighter).
- Pressed: `rgba(255,255,255,.22)` (blue: 8 % darker).
- Keyboard and pad focus: a 2 px white ring 2 px outside the control, plus the `accent` fill on
  list rows.
- Disabled: .45 opacity, no hover.
- Tooltips: after 500 ms, popover style (radius 9, padding 6 9, 12): the name and its key, e.g.
  "Move (W)". Every icon-only button has one. Use the labels in §6.

### 4.15 Terrain brushes — boards R7Sculpt, R7More, R7Paint, R7Scatter, R7Grass, R7Wheel

Round 7 (2026-12-20), drawn for the kernel's brushes before the user has seen it; build it and
expect changes.
- **Terrain is a tool in the pill:** after Scale, a divider, then **Terrain** (`terrain` 17 +
  "Terrain", padding 0 12, T); `accent` while it is the tool. Local/World and Snap hide while it is.
- **Its brushes take the pill's second row** (as the View row, 4.9): `raise`, `lower`, `smooth`,
  `flatten`, `set-height`, a ▾ (24 × 30, `chevron-down` 12; `chevron-up` and `controlOn` while
  open), a divider, `paint`, `scatter`, `grass`. The current brush is `accent`.
- **The ▾ opens More sculpt brushes** (R7More): a popover 470 wide, `bottom: 116`, two columns of
  44-high rows (icon 17, name 12/600 over a hint 11/.85): Terrace, Roughen, Sharpen, Relax, Grab,
  Clone, Erode; footer "The one you pick takes the last sculpt slot in the pill".
- **The inspector shows the brush** while Terrain is the tool (the selection's components come
  back when it isn't). Title = the brush (14/700), subtitle "Terrain brush · builds the ground up"
  (11, .85). Then:
  - A **segmented choice** where a brush has two modes: Scatter *Place · Erase*, Grass *Grow · Mow*
    (2 px padding, 26-high segments, radius 7, the chosen one near-white with dark 600 text, icon 13).
  - **Brush** section: *Size* (m), *Strength*, and *Falloff*. Sliders follow the field rule
    (label above): a 4 px track `rgba(255,255,255,.25)`, the filled part and a 12 px knob white
    (not blue: a slider's fill isn't a selection), the value chip at the right (26 high, mono 11,
    min 66, never wraps). *Falloff* is a 216 × 36 curve (smoothstep from the hardness to the
    edge, fill white .16, line white 1.6) with a 4 px knob at the hardness; drag it.
  - The brush's own fields: *Set height* a height chip with **Pick** (`pick-height`; Alt-click
    the ground); *Paint* the **ground layers** as a 3-column grid of swatches (58 × 34, radius 7,
    name 11 under; the chosen one 2 px inner `accent` ring); *Scatter* *Density (per 100 m²)*,
    *Scale* (a range), the **props** as tiles (58 × 46 thumbnails, several can be picked: each a
    16 px `accent` circle with `check`), "2 kinds, mixed evenly · from the library", then switch
    rows *Keep off slopes over 30°*, *Keep out of water*, *Keep off roads*; *Grass* *Cut to* (m).
  - **Strokes go into**: the edit layers (Landform, Finish, Paint, Scatter…) as rows (`eye` 13 to
    hide, name, stroke count 11 at the right); the layer strokes go into is `accent`; + New layer.
    Each brush remembers its layer (sculpt → Landform, Set height → Finish, Paint → Paint…).
  - **Show**: chips Slope, Height, Contours (on = near-white with dark text).
- **The ring in the world** is white, never per-brush colours: the outer ellipse at the radius
  (2 px white over a 4 px `rgba(0,0,0,.35)` edge so it reads on snow), the falloff's start as a
  dashed inner ellipse (1.5 px, dash 4 4, .85), a 3 px centre dot, and a soft white wash inside
  (.22 at the hardness fading to 0 at the edge). The ghost of the result (today's brush ghost
  mesh) stays as it is, in white.
- **Beside the ring:** a glass label 12 px right of it, "Raise · 30 m · 0.60" (radius 9, padding
  5 9, 12), and the keys floating under it as small caps (10/600, own small glass): *Shift lowers*,
  *Ctrl smooths*, *[ ] size*, *Tab brushes* (per brush: *Shift erases*, *Alt-click picks*,
  *Shift grows*). While [ or ] is held the label shows the size changing.
- **Hold Tab: the brush wheel** (R7Wheel) at the cursor: a 360 px glass disc, the brushes around it
  (68 × 56 cells, icon 20 over the name 11; the current brush `controlOn`, the one under the
  pointer `accent`), a 116 px darker centre (`rgba(20,26,24,.72)`) naming the brush under the
  pointer (14/700) and its hint (11), and "let go of Tab to pick" under the disc. Same brushes and
  order on a pad and in VR.

## 5. Icons

`docs/editor-look/icons/`: 24 × 24 grid, stroked (no fill) with `currentColor`, round caps and
joins, stroke 1.8 at 17–20 px. Smaller icons need a thicker stroke to stay crisp: use
**stroke = clamp(1.3 × 24 / size, 1.8, 2.6)** (12 px → 2.6; 15 px → 2.1; 18 px → 1.8). Exceptions:
`play` is filled (no stroke); `theme` has one filled half; `colliders` has one dashed rect
(dash 3, gap 2.4); `cursor-remote` is filled with a white edge.

**What the files use**, so the loader can stay small: `<path>`, `<circle>`, `<rect>` (with `rx`);
path commands M L H V C S A Z in both cases; the attributes `d`, `cx cy r`, `x y width height rx`,
`fill`, `stroke-dasharray`. Nothing else (no transforms, gradients, text or `<g>`).

**How to draw them in Kettle** (our code, no new dependency): at load, parse each SVG into
polylines (flatten curves and arcs to 0.1 units), and for each size and UI scale in use, stroke
them into an 8-bit coverage atlas (round caps and joins, 4× supersampled or analytic AA) once;
draw an icon as a tinted quad from that atlas, so changing colour is free and nothing allocates
per frame. Re-bake when the UI scale changes. This replaces the line-drawn shapes in
`src/Kettle.Editor/Icons.cs`; keep the `Icon` enum, with one entry per file name.

| Icon | Where |
|---|---|
| `kettle` | Kettle menu (scene corner, far left) |
| `chevron-down/right/left/up` | Menus, twisties |
| `search`, `panel-left` (left); `panel-right`, `history` (right) | Corners |
| `scene`, `add`, `object`, `camera`, `sun`, `sky`, `terrain`, `folder`, `effect`, `music` | Scene panel, hierarchy |
| `play`, `pause`, `step`, `stop`, `live-edit` (Edit), `flask` (Test) | The run pill |
| `editor-view`, `game-view` | Editor \| Game, the tool pill |
| `full-screen` | Full screen, the people corner |
| `library`, `select`, `move`, `rotate`, `scale`, `space-local-world`, `snap`, `console` | Tool pill |
| `colliders`, `navmesh`, `wireframe`, `gizmos`, `camera-speed`, `field-of-view` | Tool pill, View row |
| `water` | Game tools (Bards: Water) |
| `settings` | What drives a value (under a field); Project settings |
| `profile`, `material`, `script`, `import`, `view-grid`, `view-list`, `close` | Library |
| `empty`, `sphere`, `plane`, `light`, `sound` | Add an object: Basic |
| `error`, `warning`, `info` | Console, error toast |
| `switch-project`, `build`, `theme`, `keyboard`, `help`, `quit` | Kettle menu |
| `cursor-remote` | Other people's cursors |
| `terrain`, `raise`, `lower`, `smooth`, `flatten`, `set-height`, `terrace`, `roughen`, `sharpen`, `relax`, `grab`, `clone`, `erode`, `paint`, `scatter`, `grass`, `mow`, `pick-height`, `check` | Terrain brushes (4.15) |

## 6. Labels, keys and tooltips

| Control | Tooltip / name | Key |
|---|---|---|
| Kettle menu | Kettle menu | |
| Scene name | Scene: Overworld. Switch scene | |
| Search | Search the scene | Ctrl K |
| History | History | |
| Scene panel toggle | Scene panel | H |
| Inspector toggle | Inspector | I |
| Avatars | People and sharing | |
| Play / Stop | Play / Stop | Ctrl P |
| Pause / Resume | Pause / Resume (stopped: Starts paused) | F2 |
| Step | Step one frame | F3 |
| Share | Share and invite | |
| Edit / Test (while running) | Edit · keep what you change in the scene / Test · your changes last until Stop | Ctrl L |
| Editor / Game | Editor · the free camera, your keys and the panels / Game · only the game, with its camera and your keys | F4 |
| Full screen | Full screen · hide the editor | F1 |
| Show every key | (hold) | Alt |
| Library | Library | P |
| Select, Move, Rotate, Scale | Select, Move, Rotate, Scale | Q W E R |
| Local / World | Local, click for world | X |
| Snap | Snap | Ctrl (hold) |
| Console | Console (3 errors) | C |
| Tools ▾ | Add or remove tools | |
| Add an object | Add an object | Ctrl Shift N |
| Close an overlay | Close | Esc |

## 7. The reference boards

| Board | Shows |
|---|---|
| R10Stopped | Stopped: Pause, Play, Step; Editor \| Game first in the tool pill; Full screen by History |
| R10RunGame | Play switches to Game: only the game, Pause · Stop · Step and Editor \| Game; corners, panels and Edit \| Test hidden |
| R10RunEditor | Running in Editor: the free camera, the corners and tools back, the scene panel open |
| R10RunEdit | Running in Scene, Edit: tuning the running bard, inspector open |
| R10EditTip | Hovering Edit, its tooltip |
| R10KeysHold | Holding Alt: every control's key on it |
| R9Hidden | Full screen: only the game |
| R8StartPaused | Pause pressed before Play (build its top pill as R10Stopped) |
| R8People | People and sharing, from the avatars or Share |
| R3Rest | At rest, nothing selected (the hover outline) |
| R3Both | Both corners open while stopped |
| R3NothingSelected | The inspector showing the scene's settings |
| R3Library, R3LibraryEdit, R3Placing | The library, editing a profile in it, placing from it |
| R3Together | Editing together: cursors, coloured selections, a field being edited by Tomás |
| R4Error, R4Console | The error toast and badge; the console |
| R4Multi | Several selected |
| R4Menu | The kettle menu and Theme submenu |
| R4Tools | Tools in the pill, the second row |
| R4BrightAdaptive, R4Solid | Glass over a bright scene (adaptive tint); solid panels |
| R5StopToast | Stopped after a run in Test with edits |
| R7Sculpt, R7More | Terrain brushes: sculpting; more sculpt brushes and Set height |
| R7Paint, R7Scatter, R7Grass | Painting ground layers; scattering props; growing and mowing grass |
| R7Wheel | The brush wheel (hold Tab) |

Boards on the canvas but **not** here are superseded (Start/Now, Apply buttons, Restart, round
2's pills, the ▾ run menu, round 6's run control in the right corner, round 8's Editor and Live
toggles, round 9's Game toggle in the run pill): don't build them. **The top of the screen and the
start of the tool pill are always as in the R10 boards:** older boards show History in the scene
corner, Play in the right corner or round 8's pill; build those parts as R10 (scene corner without
History; the run pill; Full screen, History and Share on the right; Editor | Game first in the tool
pill).

## 8. Checking your work

1. Get the editor into the board's state with an edit script (`tools/edits/*.json`, e.g.
   `editor-look.json`; `tools/check-menus.ps1` shows a replayed click), then
   `dotnet run --project hosts/Bards -- --editor --headless --frames 300 --edit-script tools/edits/<state>.json --shot docs/status/editor-<board>.png`.
2. Put it beside `docs/editor-look/boards/<board>.jpg` and check, in order: positions and sizes of
   the corners, pill and panels (within 2 px at scale 1); the highlight is `#2270E8` and only on
   selected/active/yours; text sizes and weights; icon shapes; the glass reads like the board.
   The game behind will differ (the boards were drawn over a still); the chrome must not.
3. Contrast: sample the panel behind white text in your shot over the bright test scene; it must
   be ≥ 4.5:1.
4. `logs/latest.log` has no exceptions; record what's done in `STATUS.md` with the screenshot.
