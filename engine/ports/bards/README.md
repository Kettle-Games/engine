# bards-kettle: Bards' port to the Kettle engine

Bards is a Unity project (Kettle-Games/bards, `C:\Projects\bards`); [Kettle](https://github.com/Kettle-Games/engine)
is a general game engine. This repository holds everything game-specific about bringing Bards over, written by us.
Kettle reads Bards in place and never writes to it; nothing here is copied from Bards' own repository. Converted Bards
output may later be kept here too: this repository is private, and the engine's is public, so it never goes there.

## Using it with the engine

Keep this repository beside the engine's (as **Get Kettle.cmd** in the engine's repository sets them up):

```
C:\Projects\engine         Kettle (git clone https://github.com/Kettle-Games/engine)
C:\Projects\bards-kettle   this repository
C:\Projects\bards          the Bards Unity project (only read)
C:\Projects\meadow         Kettle's example game (for Kettle Editor.cmd)
```

- **Play Bards.cmd** / **Bards in Studio.cmd**: double-click. They run the engine's `launch.ps1`, which updates both
  repositories, checks the .NET 10 SDK and C++ tools, then runs `kettle try --port <this folder>`.
- **try-bards.ps1** (Windows) / **try-bards.sh** (Linux, macOS): the same from a shell, with more options
  ([TryBards.md](TryBards.md), [TrySession.md](TrySession.md) for editing together).
- The engine elsewhere: set `KETTLE_ENGINE` to its `engine` folder (the one holding `Kettle.slnx`). Bards elsewhere:
  set `KETTLE_BARDS`, or give its folder to the script.

## What's here

- `port.json`: the project's name, where a Bards clone is usually found (`source`, relative to this folder), scripts
  left out (`drop`), the folder of replacements, the shader map, the folder of shaders, and settings for the converted
  kettle.project.json. See the engine's `modules/Unity/Kettle.Unity.Import/PortPlan.cs`.
- `replacements/`: hand-written Kettle scripts. One named like a Bards script stands in for it; one that matches none
  is added (an API Bards uses from a package Kettle doesn't have). They're written for Kettle, not copied from Bards.
- `shader-map.json`: Bards' shader, property and global names → Kettle's neutral ones (the engine's docs/Shaders.md).
  The converter copies it into the converted project, and `Kettle.Render.ShaderMap.Load` reads it when the project
  opens, so Bards' materials and scripts keep their own names.
- `shaders/details/`: Bards' surface details (docs/Shaders.md, "Surface details"), our reimplementations of what
  Bards' shaders do. `Roads` (on Flat Terrain) paints the roads, paving, moss, tone patches and specks from
  GroundDetail's globals and road mask (`_BardsGroundDetail`, `_BardsRoadMask`, …). `Masonry` (on Flat Lit, `_Masonry`
  or `_MASONRY_ON`) lays out blocks and mortar. `spirv/` keeps their compiled SPIR-V for Macs: after changing a detail,
  run the engine's `kettle shaders` with this repository beside it, and commit what it writes here.
- `checks/`: this port's checks. `checks/kettle-checks.props` puts them into the engine's check runner whenever this
  repository is beside the engine's (or listed in `KETTLE_GAMES`): from the engine's repository,
  `dotnet run --project engine/checks/Kettle.Checks -- port-bards try-bards`. Checks: port-bards-roads,
  port-bards-masonry, port-bards-reads, try-bards-script (pictures in `docs/status/`). The engine's slow `bards-*`
  checks find this folder the same way (or `KETTLE_BARDS_PORT`).

Each port choice is listed under "Bards port choices" in the engine's `QUESTIONS.md`, for the user to see and overrule.
