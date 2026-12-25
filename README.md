# Kettle

A lightweight, open-source C# game engine (.NET 10, SDL3, Jolt) for any kind of game, with an editor built around
live changes, one shared history and agents. Bards is the first game being brought over.

This page is the index: every document, once, with what it is for. Each topic has one source; if two files disagree,
the one listed here wins and the other is a bug to fix. The user's plan page (claude.ai) shows a copy of the goals,
the plan, who works on what and what's waiting on the user, kept in step with these files.

## Start here

**On Windows, no terminal needed:** download [Get Kettle.cmd](https://github.com/Kettle-Games/engine/raw/main/Get%20Kettle.cmd)
and double-click it. It puts the engine, Meadow (the example game) and Bards' port side by side in `C:\Projects`
(`engine`, `engine-meadow`, `bards-kettle`). Then double-click `Kettle.cmd` here: it gets the latest Kettle, offers to
install what's missing, and opens the start window (your recent projects, Open folder: a Unity project is converted on
the way in, with its port if one is beside the engine; New project). Bards: `Play Bards.cmd` / `Bards in Studio.cmd`
in `C:\Projects\bards-kettle`.

**Games live in their own repositories**, beside this one: [Kettle-Games/engine-meadow](https://github.com/Kettle-Games/engine-meadow)
(the engine's test game; CI checks it out at the commit [engine/checks/meadow.ref](engine/checks/meadow.ref) names)
and Kettle-Games/bards-kettle (Bards' port, private). The engine's repository holds the engine and small test
fixtures only. A game's `checks/kettle-checks.props` puts its own checks into the engine's check runner when it is
beside the engine (or listed in `KETTLE_GAMES`); `KETTLE_MEADOW` and `KETTLE_BARDS_PORT` point elsewhere.

| What | File |
|---|---|
| **Taking over**: what to read, the user's standing decisions, the lanes and the workflow | [docs/Working.md](docs/Working.md) |
| **The goals**: Kettle's flagship features, why our own engine, the costs | [docs/Goals.md](docs/Goals.md) |
| What the human makes and how Kettle keeps it (authored vs derived files) | [docs/Authorship.md](docs/Authorship.md) |
| **Waiting on you**: decisions, things only you can do, defaults to overturn | [engine/QUESTIONS.md](engine/QUESTIONS.md) (top) |
| **The plan**: layers, formats, milestones and their checks | [engine/PLAN.md](engine/PLAN.md) |
| **What works today**: per milestone, with pictures; what runs on each platform | [engine/STATUS.md](engine/STATUS.md) |
| **Try it**: Bards on your PC; a shared session | TryBards.md and TrySession.md in Kettle-Games/bards-kettle |
| **Rules for agents** working in this repository | [CLAUDE.md](CLAUDE.md) |
| **Driving Kettle as an agent** (`kettle mcp`, for Claude Code, voice and AI tools): run, look, change, check, undo | [engine/docs/Agents.md](engine/docs/Agents.md) |

## Design

| What | File |
|---|---|
| The editor: the final spec, then its look (boards and icons in `docs/editor-look/`) | [docs/EditorSpec.md](docs/EditorSpec.md), [docs/EditorLook.md](docs/EditorLook.md) |
| The parts list: what is engine, what is a module, what belongs to a game | [docs/Core.md](docs/Core.md) |
| Shells: what an editor interface may use, the check, and starting a new one from the template | [docs/Shells.md](docs/Shells.md) |
| Terrain editing (goal 11) | [docs/TerrainEditor.md](docs/TerrainEditor.md) |
| UI (goal 11) | [docs/UI.md](docs/UI.md) |
| Unity compatibility: the feature matrix and design questions | [docs/UnityCompat.md](docs/UnityCompat.md) |
| File formats (version 1; version 2 is in the plan, §6) | [docs/Formats.md](docs/Formats.md) |
| Shaders a game can use and extend, and its own surface details | [engine/docs/Shaders.md](engine/docs/Shaders.md) |
| Replacing `main` with Kettle: what changes, the options, the checklist | [engine/docs/ReplacingMain.md](engine/docs/ReplacingMain.md) |

## Research and guides

| What | File |
|---|---|
| Consoles and the web: what each needs | [engine/docs/ConsolesAndWeb.md](engine/docs/ConsolesAndWeb.md), [engine/docs/Web.md](engine/docs/Web.md) |
| Steam: packaging and upload | [engine/docs/Steam.md](engine/docs/Steam.md) |
| A study of Godot's source: what to copy, where Kettle can do better, what to match | [engine/docs/research/godot/](engine/docs/research/godot/README.md) |
| Voice tools on Windows that can drive Kettle live (OpenAI Skydive, Codex voice, Claude Code `/voice`) | [engine/docs/research/voice-tools.md](engine/docs/research/voice-tools.md) |
| Jolt built ourselves for iPhone and the browser: why nobody had, how, upkeep | [engine/natives/jolt/README.md](engine/natives/jolt/README.md) |
| The Unity API Bards uses (for the converter) | [engine/docs/bards-unity-api.md](engine/docs/bards-unity-api.md) |
| Bards' port: what is Bards-only and lives outside the engine | README.md in Kettle-Games/bards-kettle (private), beside this repository |
| Libraries and their licences | [engine/THIRD_PARTY.md](engine/THIRD_PARTY.md) |

## Working logs

Each lane's own running notes: what it tried, measured and decided along the way. Useful for detail; the files above
are the summary. Anything for the user goes to "Waiting on you".

[engine](engine/notes/engine.md) · [editor](engine/notes/editor.md) · [render](engine/notes/render.md) ·
[net](engine/notes/net.md)

## Folders

- `engine/`: Kettle (branch `main`; developed on `next` until 22 Dec 2026).
- The old engine that ran Bards before Kettle was removed on 22 Dec 2026; it is in the git history (before that
  date's "Remove the old engine" commit).
  Its plan, status and questions are in [docs/archive/old-engine/](docs/archive/old-engine/), kept for history.
