# UI — design (first draft, for the user to try and redirect)

Written 2026-12-17 from research into what people dislike about Unity's UI (uGUI, TextMeshPro,
UI Toolkit, the EventSystem), what other systems do instead (Clay's flexbox layout, SDF shape
renderers like Qt's and Bevy's, Slug and MSDF text), and what Bards had to build around Unity's
UI itself. The user will try it and give detailed direction; treat this as a starting point.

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
