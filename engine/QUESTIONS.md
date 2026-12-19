# Kettle — questions and judgement calls (engine/)

Small decisions taken while working unattended: the safer, simpler option, written down so the user can overturn it.

## Scene format version 2 (2026-12-19)
- Version 1 (root `docs/Formats.md`) is Unity-shaped (fileIDs, `m_` fields, one document per component). Version 2
  keeps its envelope (`kettle`, `version`, `objects`, `$`-keys) and makes it native: one block per object with its
  components inside, 16-hex string IDs (JSON numbers can't hold 64 bits exactly), references as
  `{"$ref": id, "path": …}`. Upgrading Unity-shaped version 1 content to version 2 is the converter's job
  (milestone 13); main's engine reading version 2 is main's lane.
