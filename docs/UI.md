# UI — one system for the editor and games

Written 2026-12-17 from research (below), and given a plan on 2026-12-22 for goal 11's gap: **one UI system** for the
editor and games. Today there are two: the editor's `UI` module and the games' `GameUI`.

## One UI system: the plan (2026-12-22)

### What there is today

| | `UI` (modules/UI, the editor) | `GameUI` (modules/GameUI, games) |
|---|---|---|
| Drawing | `UiCanvas`: immediate quads (fills, round fills by a coverage ramp, lines), one vertex buffer; `UiOverlay` draws it | a shape canvas: one instance per shape (rounded rects, circles, rings, arcs, lines, gradients, soft shadows), every shape a distance field in one shader (`Ui.hlsl`); shape clips (rounded, circle, faded edges); images; glass with a blurred backdrop; `GameUiOverlay` |
| Text | `UiFont`: one TTF baked at three sizes into a coverage atlas, **printable ASCII only** | `UiTextEngine`: fonts from TTF, MSDF glyphs (any size), outline, shadow, glow, bold and italic as style |
| Layout | none: shells place rectangles by hand (`Rect.TakeTop` …) | the `Ui` tree: flexbox rows and columns, anchors, scroll, transitions; `UiStyle` and style sheets as data |
| Input | `Widgets` (shells/Common): immediate-mode buttons, fields, scroll | `Ui.Input`, `Ui.TextField`: focus, spatial gamepad navigation, scopes |
| Unity | — | `Unity/*`: uGUI and TextMeshPro (Canvas, RectTransform, Image, Text, layout groups, Selectables, EventSystem, InputField, ScrollRect) drawn through the shape canvas: Bards' menu, HUD, map and journal |

The goals doc says the editor is built with "it"; in fact the editor is built with the smaller of the two, and the
two share no code: two canvases, two fonts, two shaders, two overlays.

### What merges into what

GameUI's core is the better one (any-size text, every shape anti-aliased, shape clips, glass, layout, focus), so it
becomes **the** UI, and the editor moves onto it:

1. **`UI` becomes the one core** (`modules/UI/Kettle.UI`): GameUI's `Draw` (shape canvas, `Ui.hlsl`, overlay, glass),
   `Text` (fonts, MSDF, the text engine), `Layout` (the tree, styles, transitions) and `Focus` move here, with no
   Unity in them. One overlay draws a frame's UI, editor and game alike: one shader, one glyph atlas, one picture atlas.
2. **The editor's `UiCanvas` stays as a thin immediate-mode face** over that core: `Fill`, `RoundFill`, `Text`,
   `Picture`, `Clip` … keep their names and arguments (so the shells, `Widgets` and their checks don't change) and
   become shape instances and shaped text on the shared canvas. Its ASCII-only font goes; the editor gets every
   language the game gets. `Widgets` stays immediate-mode: the editor's panels are rebuilt each frame by code and
   that suits them; the `Ui` tree is there for screens that want layout and styles as data.
3. **`GameUI` becomes the Unity layer only** (`modules/GameUI`, renamed `UnityUI` once nothing else is left in it):
   `Unity/*` (uGUI and TMP as Bards uses them) and `GameUiSystem` (the runtime's hook: a game's canvases drawn and fed
   input each frame). A thin compat layer: names and behaviour from Unity's docs and from how Bards uses them,
   drawing nothing itself, only calling the core.

Not merged: the pictures (`UIPictures`, the editor's thumbnails) stay an editor-only module on top of the core.

### Steps, each green

| Step | What | Check |
|---|---|---|
| **U7** (done) | The shared core: GameUI's Draw, Text, Layout and Focus and `gameui.hlsl` moved into `Kettle.UI` (`modules/UI/Kettle.UI/{Draw,Text,Layout,Focus}`), keeping their namespace `Kettle.GameUI` for now: the editor's `UiCanvas`, `UiFont` and `UiVertex` have the same names, and U8 settles them. No type forwards were needed (nothing names the types by assembly). `GameUI` is the Unity layer and `GameUiSystem` (97 KB); `UI` is 257 KB. Nothing looks different. | every gameui-*, unity-ui* check; the Bards pixel check (below) unchanged |
| **U8** | The editor on the core: `UiCanvas` draws through the shape canvas and the text engine; `UiOverlay` goes; the editor's font is the text engine's. | ui-canvas, ui-scale, editor-shell, the look boards' checks; the editor's shots compared with today's by eye, differences listed (text will be crisper, not the same pixels) |
| **U9** | Live editing of a game's UI in Studio: in Game view, click picks the UI element under the pointer (the `Ui` tree's hit test, and the Unity layer's raycast for uGUI); the inspector shows its style (colours, sizes, radius, font size, layout values); an edit is a kernel command (`ui set …`), undoable, kept where the value lives (a style sheet's file, or the scene's saved RectTransform/Graphic fields) | a new `editor-game-ui-edit`: pick a Meadow test screen's button, change its colour, undo, redo; the file and the drawn pixels follow |
| later | Typing in the player (the text field and IME), text shaping for every language (HarfBuzz), small-size hinted text | — |

### Bards must look the same

Bards' menu (title, settings), HUD (overworld), map (M) and journal (J) are drawn through the Unity layer. Before U7
starts, a slow check `bards-ui-pixels` records them with the built player (`--deterministic`, `--snap file@frame`,
`--hold` for M and J, as the coverage sweep does) into the checks' cache (never committed: Bards' pictures stay out
of the repository). After each step it draws them again and compares: **0 differing pixels** is the target; any
difference fails with the count and a diff picture, and is either fixed or explained in STATUS.md. It needs Bards
beside the engine (KETTLE_BARDS), so it runs locally, not in CI.

### Budgets

- **No allocation in a steady frame**, editor and game (SteadyAlloc: ui-canvas, shell-template, shell-director
  stay at 0 B; the Studio frame's tabs no higher than today: Project 232, Console 456, Changes 232, History 384 B,
  in-process).
- **Draw calls:** one per overlay in a frame without glass, two with (the backdrop blur), whatever mixes editor and
  game UI.
- **Time:** the Studio frame's UI no slower than today (editor-huge-scene's "studio focus", 1.39 ms); Bards' HUD
  and menus no slower in the player (gameui-menu's numbers).
- **Size:** `Kettle.UI` ≤ 320 KB (today UI 128 + GameUI 320 less the Unity layer); the Unity layer ≤ 160 KB.
- **Memory:** one glyph atlas, one picture atlas (today's 1024 × 1600).

### Who touches what

- Editor lane (this plan's owner): `modules/UI`, the shells, `hosts/Editor`, the steps above.
- Engine lane: `GameUiSystem` and the player's hookup (the runtime side); told before U7 moves files under them.
- Render lane: the overlay's GPU side and `Ui.hlsl` (drawing), the backdrop blur; asked before the shader changes.

### Open questions (picked the safer option; for the user to redirect)

- The editor keeps immediate-mode `Widgets` rather than moving to the `Ui` tree: less churn, and the editor's panels
  are code anyway. The tree is for data-driven screens (a game's, or a shell that wants them).
- A uGUI element's edited style is saved into the scene or prefab that holds it (its serialized fields), as an edit
  made in the inspector would be; Bards' screens built in code at run time can be inspected but not saved until they
  move to style sheets.

---

The research and the first draft follow; they were written for the user to try and redirect.

## What's wrong with Unity's UI (the research)

| Problem | What people hit | Source |
|---|---|---|
| **One change rebuilds the canvas** | Any change dirties the whole canvas batch; the official advice is to split UI over many canvases by hand | Unity's "Optimizing Unity UI" guide and optimisation tips |
| **Layout is slow and fragile** | Layout groups are "extremely bad" when nested; ContentSizeFitter fights layout groups ("rebuild requested inside a rebuild loop"); layouts update a frame late; people toggle components or force rebuilds to fix it | Unity guides, forums, issue tracker |
| **Masks can't anti-alias** | The Mask is a stencil, so a round mask has jagged edges; RectMask2D is rectangles only; UI Toolkit can't mask arbitrary shapes in world space | Unity docs, issue tracker |
| **Gamepad navigation is fragile** | First-selected ignored on console, input dead until the mouse is used (duplicate EventSystems), a mouse click clears the selection and breaks the pad, clicks firing when navigation is re-enabled, `SetSelectedGameObject(null)` hacks | Unity forums, issue tracker |
| **Text is a separate add-on** | TextMeshPro is its own package; effects fork the font material; SDF text goes soft at small sizes (no hinting) | Unity forums; Unreal and Godot docs on SDF text |
| **Three systems, none complete** | uGUI, UI Toolkit and IMGUI. UI Toolkit's runtime lacks custom shader features, ignores lighting in world space, and its focus navigation is weaker than uGUI's | Unity's UI Toolkit feedback threads and roadmap posts |
| **Custom looks need hacks** | Extra vertex channels must be switched on per canvas (`AdditionalCanvasShaderChannels`); a background blur needs a renderer feature | Unity docs |

**What Bards had to build around it** (from its code and CLAUDE.md): every screen is built in
code and rebuilt by hand (`[ExecuteAlways]` + `Rebuild()`), because the scene workflow didn't fit;
the map's circle needed its own anti-aliasing shader plus an oversized stencil mask just to cut
the text; frosted glass needed a renderer feature, `GlassPanel`, `GlassUnderlay` and a TexCoord1
channel on every canvas; gamepad focus is hand-written (`GameMenu.UpdateGamepadFocus`,
`ClearStraySelection`) so the mouse can't break it; scrolled lists fade their edges with a
CanvasGroup per row; a RectTransform's position under a plain parent was lost on save; the radial
wheels are LineRenderers on an overlay camera. Bards' UI code uses CanvasGroup 47 times, Mask 13,
ContentSizeFitter 11, layout groups 15, navigation 24, across 34 files.

## Principles for ours

1. **One UI system for everything.** HUD, menus, world-space labels and panels, VR panels, and
   eventually the engine's own editor. Not three.
2. **Describe the UI in code, and the engine keeps what didn't change.** Each frame (or when state
   changes) the game describes the UI as a tree — a panel, a row, some text — and the engine
   diffs it against last frame by stable IDs. Only changed parts are laid out again and redrawn.
   Bards already builds every screen in code, so this matches how it's written, with no
   `Rebuild()` calls and no canvas splitting. Hot reload applies to UI code like any other code.
3. **Looks and layout values are data.** Styles (Bards' UI Style) and placement (HUD Layout) stay
   design tables, editable live in the in-game inspector and saved to their files.
4. **One layout model**: rows and columns with grow, shrink, gap, padding, alignment and wrap (the
   flexbox model, as in Clay), plus "anchor to a screen point + offset" for HUD pieces. Laid out in
   one pass, the same frame. No fitter components and nothing to fight.
5. **Every shape is drawn analytically, anti-aliased at any size.** One shader draws rounded
   rectangles (per-corner radius), circles, rings, **arcs** (the wheels' wedges), lines with caps,
   borders, gradients and **soft shadows** (closed-form, no blur pass), each as a distance field.
   Most UI then needs no textures and stays crisp at any resolution or zoom, in VR too.
6. **Clip to any shape, anti-aliased.** A clip is a shape (rectangle, rounded rectangle, circle)
   evaluated in the same shader, so the map's round edge, a scroll list's faded edges and a round
   avatar all come free. No stencil.
7. **Frosted glass is a style property.** `backdrop: blur(…)` with saturation, brightness, grain and
   edge refraction, as on the web. The blur is made once per frame only while some glass is on
   screen, and the layers under a pane (Bards' dark map backdrop) are composited in draw order, so
   nothing like `GlassUnderlay` is needed.
8. **Gamepad first, mouse and touch alike.** Built-in focus: spatial navigation (the nearest
   element in the pushed direction) by default, explicit links where wanted, a focus scope per
   screen with a stack for modals, the last focus remembered per screen. Something is always
   focused while a pad is in use, the mouse can't clear it, and a button can never fire just
   because navigation came back. Click-versus-drag thresholds and key repeat are built in. Several
   pointers at once (two VR hands, touch).
9. **Text is part of it, done properly.** Fonts load straight from TTF/OTF, with no baked font
   asset step. Shaping with HarfBuzz (kerning, ligatures, Japanese and other scripts) and font
   fallback chains. Large text as multi-channel SDF; small text rasterised with hinting so it stays
   sharp. Outline, shadow and glow are style properties, not material forks. Rich text with inline
   images: input glyphs sit in a hint line as part of the text. Per-glyph effects for Bards'
   karaoke wipe. Wrapping, ellipsis, measured once and cached.
10. **Animation is declarative.** Enter and exit, hover, focus and press as transitions (tweens or
    springs) on any style value, not hand-written coroutines.
11. **World space and VR are the same tree.** Rendered onto a world quad or curved panel, sized in
    metres, optionally lit, interacted with by ray or finger poke.
12. **Cheap.** No allocations in a steady frame; most of the UI in one or two draw calls (one
    shader, one atlas); layout and text cached until they change.
13. **Inspectable.** In the in-game editor, hover any element to see its box, style and layout;
    change a style and it's saved to its data file.

## Bards' existing UI

Bards' 34 uGUI files and 31 TextMeshPro files keep working through the compatibility layer (M8),
which draws them with this renderer: the same shapes, text and glass underneath. New screens are
written with the new UI; existing ones move over one at a time when convenient. They're built in
code already, so each port is mechanical. Good first candidates: the radial wheels (native arcs
instead of LineRenderers on an overlay camera) and the map's circle (an anti-aliased clip instead
of the custom shader plus stencil).

## Libraries (to confirm licences before adding)

HarfBuzz (text shaping, MIT; HarfBuzzSharp binding, MIT) and FreeType (glyph outlines and hinting,
FreeType licence; FreeTypeSharp binding, MIT). MSDF generation written ourselves from the
outlines, or msdfgen (MIT). The layout and the shape renderer are ours: small, and the point.

## Milestones

- **U1** Shape renderer: rounded rectangles, circles, rings, arcs, lines, borders, gradients, soft
  shadows and shape clips, one shader, batched. Screenshot sheet of every shape at several sizes.
- **U2** Text: fonts from TTF, HarfBuzz shaping, MSDF plus small-size raster, outline, shadow,
  rich text with inline icons, wrapping.
- **U3** The tree, diffing by ID, flexbox layout, anchors; styles from data; transitions.
- **U4** Focus and input: spatial navigation, scopes, mouse, touch, gamepad, several pointers.
- **U5** Frosted glass as a style; world-space and VR panels.
- **U6** Port Bards' wheels and map circle to it; the in-game UI inspector. (Done engine-side: the compat layer draws
  uGUI/TMP, the map circle and the wheels' LineRenderers through Kettle.UI without changing Bards; see STATUS.md.)

## For the user to try first

A test screen with glass panels, a list that scrolls with faded edges, text at several sizes and
in Japanese, a circular clip, and a radial wheel, all driven by mouse and by gamepad. Then say what
feels wrong: how it looks, how it feels to navigate, how writing a screen in code feels.

Sources: Unity's "Optimizing Unity UI" guide and UI optimisation tips; Unity forums and issue
tracker (layout rebuilds, ContentSizeFitter errors, EventSystem navigation); Unity's UI Toolkit
feedback and status threads (custom shaders, world space, masking); Clay (nicbarker/clay); Raph
Levien's "Blurred rounded rectangles" and Qt 6.9's RectangularShadow; Red Blob Games on SDF fonts;
Terathon's "A Decade of Slug"; Unreal's and Godot's notes on SDF text at small sizes.
