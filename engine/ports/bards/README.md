# Bards' port: what Kettle needs to know about Bards, kept outside the engine

Kettle is a general engine; Bards is its first game. Everything game-specific about drawing Bards lives here, written
by us. Nothing in this folder is copied from Bards' own repository.

- `shader-map.json`: Bards' shader, property and global names → Kettle's neutral ones (docs/Shaders.md). The
  converter copies it into the converted project, and `Kettle.Render.ShaderMap.Load` reads it when the project opens,
  so Bards' materials and scripts keep their own names.
- `shaders/details/`: Bards' surface details (docs/Shaders.md, "Surface details"), our reimplementations of what
  Bards' shaders do. `Roads` (on Flat Terrain) paints the roads, paving, moss, tone patches and specks from GroundDetail's
  globals and road mask (`_BardsGroundDetail`, `_BardsRoadMask`, …). `Masonry` (on Flat Lit, `_Masonry` or
  `_MASONRY_ON`) lays out blocks and mortar. `spirv/` keeps their compiled SPIR-V for Macs. The converter copies the
  folder into the project's `shaders/`. Checks: port-bards-roads, port-bards-masonry.
