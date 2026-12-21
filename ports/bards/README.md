# Bards' port: what Kettle needs to know about Bards, kept outside the engine

Kettle is a general engine; Bards is its first game. Everything game-specific about drawing Bards lives here, written
by us. Nothing in this folder is copied from Bards' own repository.

- `shader-map.json`: Bards' shader, property and global names → Kettle's neutral ones (engine/docs/Shaders.md). The
  converter copies it into the converted project, and `Kettle.Render.ShaderMap.Load` reads it when the project opens,
  so Bards' materials and scripts keep their own names.
- Next: Bards' own custom shaders (the terrain's roads and paving, masonry) once Kettle has a custom-shader API.
