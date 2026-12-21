# Bards' port plan

Bards stays a Unity project in its own repository; Kettle reads it in place and never writes to it. This folder says
how its scripts come over beyond the converter's rewrite rules (see `modules/Unity/Kettle.Unity.Import/PortPlan.cs`):

- `port.json`: the project's name, where a Bards clone is usually found (`source`), scripts left out (`drop`), the
  folder of replacements and (with render's rename) the shader map. See `PortPlan.cs`.
- `replacements/`: hand-written Kettle scripts. One named like a Bards script stands in for it; one that matches none
  is added (an API Bards uses from a package Kettle doesn't have). They're written for Kettle, not copied from Bards.

Each choice is listed under "Bards port choices" in `QUESTIONS.md`, for the user to see and overrule.
