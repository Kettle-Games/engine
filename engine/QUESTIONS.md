# Kettle — questions and judgement calls (engine/)

Small decisions taken while working unattended: the safer, simpler option, written down so the user can overturn it.

## Scene format version 2 (2026-12-19)
- Version 1 (root `docs/Formats.md`) is Unity-shaped (fileIDs, `m_` fields, one document per component). Version 2
  keeps its envelope (`kettle`, `version`, `objects`, `$`-keys) and makes it native: one block per object with its
  components inside, 16-hex string IDs (JSON numbers can't hold 64 bits exactly), references as
  `{"$ref": id, "path": …}`. Upgrading Unity-shaped version 1 content to version 2 is the converter's job
  (milestone 13); main's engine reading version 2 is main's lane.

## Kernel details (2026-12-19)
- The command log stores the *applied* command (an undo is logged as its inverse), so a crash replay rebuilds the
  data exactly; replayed steps become ordinary undoable entries labelled "recovered: …".
- File commands change the disk at once, so the kernel saves right after each (they never sit in the log).
- A refused edit inside `begin … end` cancels the whole group (all or nothing); a refused query doesn't.
- `kettle.project.json` isn't in the file index (it's the project, not an asset).

## Shaders: HLSL through DXC first (2026-12-19)
- The plan says Slang. Its only NuGet package today is `Slang.Sdk` 0.5.1, a small third-party wrapper. Safer for
  now: write shaders in HLSL and compile with DXC (`Vortice.Dxc`, already proven on Linux → SPIR-V); HLSL is close
  enough to Slang to move later. Tracy has MIT bindings (`Tracy-CSharp`) for milestone 3.
