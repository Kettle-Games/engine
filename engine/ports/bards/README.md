# Bards' port: what Kettle needs to know about Bards, kept outside the engine

Kettle is a general engine; Bards is its first game. Bards stays a Unity project in its own repository; Kettle reads it
in place and never writes to it. Everything game-specific about bringing Bards over lives here, written by us. Nothing
in this folder is copied from Bards' own repository. See `modules/Unity/Kettle.Unity.Import/PortPlan.cs`.

- `port.json`: the project's name, where a Bards clone is usually found (`source`), scripts left out (`drop`), the
  folder of replacements, the shader map, the folder of shaders, and settings for the converted kettle.project.json.
- `replacements/`: hand-written Kettle scripts. One named like a Bards script stands in for it; one that matches none
  is added (an API Bards uses from a package Kettle doesn't have). They're written for Kettle, not copied from Bards.
- `shader-map.json`: Bards' shader, property and global names → Kettle's neutral ones (docs/Shaders.md). The
  converter copies it into the converted project, and `Kettle.Render.ShaderMap.Load` reads it when the project opens,
  so Bards' materials and scripts keep their own names.
- `shaders/details/`: Bards' surface details (docs/Shaders.md, "Surface details"), our reimplementations of what
  Bards' shaders do. `Roads` (on Flat Terrain) paints the roads, paving, moss, tone patches and specks from GroundDetail's
  globals and road mask (`_BardsGroundDetail`, `_BardsRoadMask`, …). `Masonry` (on Flat Lit, `_Masonry` or
  `_MASONRY_ON`) lays out blocks and mortar. `spirv/` keeps their compiled SPIR-V for Macs. The converter copies the
  folder into the project's `shaders/`. Checks: port-bards-roads, port-bards-masonry.

Each port choice is listed under "Bards port choices" in `QUESTIONS.md`, for the user to see and overrule.
