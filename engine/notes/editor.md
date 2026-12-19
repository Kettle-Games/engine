# Editor lane notes

The editor lane's status and questions from 19 Dec on (earlier ones are in STATUS.md's "Editor lane" section and
QUESTIONS.md). Folders: `shells/`, `hosts/Editor/`, `modules/UI/`.

## Status

**Component on/off switch.** Every inspector card but Transform has a switch before its name (Unity's tick).
Switching it off sends `set <obj>.<Comp>.enabled false`; switching it on sends `clear <obj>.<Comp>.enabled`, since a
missing key means on, so the file stays clean. An off component's name is dimmed, and its folded summary starts with
"off". `enabled` is never shown as a field row. The `editor-inspector` check covers it.

## Questions

- Switching a component back on clears the key rather than saving `"enabled": true`, so the file goes back to
  exactly what it was. If the converter or a game needs an explicit `true`, it's a one-word change.
