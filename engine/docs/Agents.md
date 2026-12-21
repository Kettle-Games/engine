# Kettle for agents

Everything the editor does is a command line, so an agent can run Kettle without a screen, read the world with
queries, see it in screenshots, change it and take its changes back. There are three ways in. All of them speak the
same command language (`kettle do help` lists it):

| Way | When |
| --- | --- |
| `kettle mcp` | An MCP server for Claude Code and other agents. It holds one project open headless, or a copy joined to a shared session. |
| `kettle do "<line>" …` | One-off lines against a project folder, or `--join` a running session. |
| `kettle --headless --script x.kcmd` | A script of lines, run in order: frames, screenshots (`shot`) and input included. |

## Set up the MCP server (Claude Code)

First build the editor once:

```sh
dotnet build engine/hosts/Editor -c Release
```

Then add the server. Use the built program, not `dotnet run`: that prints build output on stdout, which is the
protocol's channel.

```sh
claude mcp add kettle -- dotnet engine/hosts/Editor/bin/Release/net10.0/linux-x64/kettle.dll mcp --project engine/games/Meadow
```

On Windows the folder is `win-x64`, and on a Mac `osx-arm64`. Or add the same server to the project's `.mcp.json`:

```json
{ "mcpServers": { "kettle": { "command": "dotnet",
  "args": ["engine/hosts/Editor/bin/Release/net10.0/linux-x64/kettle.dll", "mcp", "--project", "engine/games/Meadow"] } } }
```

`kettle mcp` options:

| Option | What it does |
| --- | --- |
| `--project DIR` | The project to open (the current folder by default). |
| `--size WxH` | Screenshot size (1280x720 by default). |
| `--shell level\|studio` | Start with an editor view to aim, rather than the game's camera. |
| `--no-render` | No GPU, so no screenshots. Use it on a machine with no GPU. |
| `--attach` | Attach to the editor the user is in, on this machine. It must have been opened with `kettle share --project DIR` (see below). |
| `--join HOST:PORT --token T [--name N] [--role agent]` | Join a `kettle serve` session instead of editing the files. Your edits go through the host, people see them live, and roles and folders apply. An invite link works too: `kettle invite --role agent`. |
| `--http 127.0.0.1:PORT [--http-token T]` | Serve MCP's Streamable HTTP at `http://127.0.0.1:PORT/mcp` instead of stdio, for tools that take only a URL. It listens on this machine only, and every request needs `Authorization: Bearer <token>`. The token is new each run unless you give one; it's printed and written with the URL to `DIR/.kettle/mcp-http.json`. Requests from web pages (an `Origin` that isn't loopback) are refused. It serves until Ctrl+C. Port 0 picks a free one. |

On connecting, the server's `instructions` tell the agent how to work beside a person: read `context` first, put each
request in a `group`, act without asking (everything can be undone) and reply in one short sentence.

### A `kettle` command on PATH

`kettle install-cli` (run once from the build you use) writes a small launcher that runs that build, so configs say
`kettle mcp …` instead of `dotnet <path>/kettle.dll mcp …`:

```sh
dotnet engine/hosts/Editor/bin/Release/net10.0/linux-x64/kettle.dll install-cli
```

On Windows it writes `%LOCALAPPDATA%\Kettle\bin\kettle.cmd` and adds that folder to your PATH (open a new terminal
afterwards). Elsewhere it writes `~/.local/bin/kettle`. Run it again from another build to point the launcher there.

### On Windows

Build once and install the launcher (PowerShell, in the engine checkout):

```powershell
dotnet build engine/hosts/Editor -c Release
dotnet engine/hosts/Editor/bin/Release/net10.0/win-x64/kettle.dll install-cli
```

Open your project with a session (`kettle share --project C:/Games/MyGame`), then register the server with your tool.
Write paths with forward slashes: Windows accepts them, and a backslash inside a double-quoted TOML string (`"C:\Games"`)
is an escape that breaks the whole file.

**Claude Code**, stdio (it starts the server itself):

```powershell
claude mcp add kettle -- kettle mcp --attach --project C:/Games/MyGame --name claude
```

**Claude Code**, HTTP (you start `kettle mcp --attach --project C:/Games/MyGame --http 127.0.0.1:7340` yourself and
copy the token it prints):

```powershell
claude mcp add --transport http kettle http://127.0.0.1:7340/mcp --header "Authorization: Bearer <token>"
```

**Codex** (desktop app or CLI), in `%USERPROFILE%\.codex\config.toml`, stdio:

```toml
[mcp_servers.kettle]
command = "kettle"
args = ["mcp", "--attach", "--project", "C:/Games/MyGame", "--name", "voice"]
```

Codex, HTTP (with the server started as above; a fixed `--http-token` keeps the config valid across runs):

```toml
[mcp_servers.kettle]
url = "http://127.0.0.1:7340/mcp"
http_headers = { Authorization = "Bearer <token>" }
```

(The HTTP keys follow Codex's documented `url` and `http_headers`. They aren't tried here: no Codex in CI. If your
version names them differently, its MCP docs say how.) Without the launcher, use `command = "dotnet"` and put the `kettle.dll` path first in `args`.

## Attach to the editor the user is in (voice and AI tools)

A tool that runs all the time beside the user (a voice assistant, an AI pair) attaches to the editor they already
have open, so its edits show in their view at once and sit in the same history.

1. Open the editor with `kettle share --project DIR`. This is the editor with a session: the user is its owner. Once
   they're in, it writes `DIR/.kettle/attach.json`, holding the loopback address and an agent's invite, and removes
   it when the share ends.
2. Start the tool's server with `kettle mcp --attach --project DIR [--name voice]`. It joins that session as an agent
   and edits a copy of its own (`DIR/.kettle/agent`): two editors can't write one folder. If nothing is sharing the
   folder, it says so and how to start one.

Everything below works the same attached: your edits appear in the user's editor and feed as an agent's. `undo`
takes back only yours, and `run save` saves the shared project.

**Reading the user's context.** The `context` tool tells you what "this", "that one" and "over there" mean. For each
person it gives their selection (paths and `#ids`), the point under their pointer, their camera, the field they're
editing, their scene, and whether they're editing or playing. It follows them live, so read it when you need it.
`screenshot` with `view_of: "you"` shows exactly what that person sees, from their camera.

**How soon they see it.** An edit from an attached tool reaches the person's editor in about 1.5 ms over loopback
TLS. In the `agent-latency` check, about 52 of 60 edits showed on the person's next 60 Hz frame, and none took
more than 2 frames. The check fails if the median is over 1 frame, or if any edit waits more than 2 of the person's
frames once it has arrived (one may take 4), or if transport takes 8.3 ms or more at the 95th percentile. An edit's wait is
counted from when it arrived, as the smaller of two measures: how many of the person's frames began before the one
that showed it, and how long after it arrived that frame began. On a loaded machine, a stalled frame thread throws
off one measure or the other, never both. On macOS CI, a sleep overran by 130 ms (few frames, a long time), and
afterwards the thread ran frames back to back to catch up (many frames, no time). A delay of Kettle's own raises both.
On a loaded
machine, the limits also grow by what a bare loopback TLS stream measured during the same run takes beyond its idle
time. On an idle machine that is nothing.

## The loop: look, change, check, undo

1. **Look.** Use `objects` (a path's children, or every object with a component) and `query` (`get World/Oak`,
   `get World/Oak.Transform.localPosition`, `children root`, `count objects`, `history`). Use `screenshot` for a
   picture. With no shell it shows the game's camera; after `run shell level`, `look_at: "X Y Z [DIST [YAW PITCH]]"`
   aims the editor view.
2. **Change.** `run` takes lines, one per line. For example:
   - `place prefabs/pine.prefab.json at (4, 0, 1) as "Agent Pine"`
   - `create Lamp in World with Transform localPosition=(1, 0, 2) with Shape mesh=cylinder`
   - `set World/Oak.Transform.localPosition (5, 0, -2)`
   - `file create …`, `terrain raise …`

   The answer lists every change it made, marked as yours (`#12 agent: create Agent Pine (3 object created)`).
3. **Check.** Query the values, or `run expect World/Oak.Transform.localPosition == (5, 0, -2)`. Take a screenshot
   and compare it with the one before. Pause the game first (`game pause`), so only your edits change the picture.
   Read the `log` tool for script errors.
4. **Undo.** `undo` takes back your last change (or `steps: N`), as Ctrl Z does. In a shared session it is your own
   undo: other people's edits stay.
   **Group a burst into one step** with `group action:begin label:"rounder oak"`, then your edits (across as many
   calls as you like), then `group action:end`. One undo takes the whole burst back and one redo puts it back.
   The feed shows it as one line, in every copy of a shared session too ("voice: rounder oak"), and edits other
   people made in the middle stay theirs. A burst that contains an
   undo or redo of yours isn't grouped: you're told why, and its edits stay separate steps.
5. **Save.** Nothing is written to the project's files until `run save`. Unsaved edits are kept in
   `.kettle/session.log`, so a killed server's work comes back when the project reopens.

The running game follows every edit at once: there's no play mode to enter. `game` is for when the game's state
matters: `play` starts the scene from the saved data, `stop` goes back to editing, and `pause`, `resume`,
`step frames:N` and `advance frames:N` move it on. The game only moves on when a tool call runs frames, so two calls
in a row see the same frame unless you advance. Input you `run hold Vertical 1` stays held through later calls until `run release Vertical`
(or `release all`): hold, then `game advance`.

## When a line is refused

A refused line says why: the line, its number and the kernel's reason. Nothing after it runs. Lines before it have
already happened and are listed under `changed:`. Common fixes:

- **Names with spaces need quotes:** `as "Agent Pine"`, `select "Old Rock"`.
- **Paths start from the top:** `World/Oak`, not `Oak`. Use `objects` to see them.
- **Positions are vectors:** `(x, y, z)`. In `create`, `at N` is a child index, not a position.
- **`query` only reads.** It refuses `set`, `create` and the like, and names the tool that would work (`run`).
- **The help tool** prints the whole command language, with an example of each command.

## What's under it

- `kettle mcp` is the editor's own headless session. The same kernel, live game and renderer that `--headless`
  scripts use.
- Each tool is a few command lines, so whatever an agent does here can also be written as a script.
- The protocol is our own small JSON-RPC over stdio (`engine/hosts/Mcp`): newline-delimited JSON with MCP versions
  2024-11-05 to 2025-06-18, `initialize`, `ping`, `tools/list` and `tools/call`. Screenshots come back as PNG image
  content.
- `kettle share` writes `.kettle/attach.json` (git and the file index skip `.kettle`); the agent's invite in it is a
  loopback session's, valid until revoked.
- The checks:
  - `mcp-protocol`: the protocol and every tool's arguments, against a stand-in engine.
  - `mcp-meadow`: Meadow driven as an agent would. It places a pine and sees it in a screenshot, has a line refused
    with a reason, undoes the pine back to an identical picture, saves to the file, and joins a `kettle serve` to do
    the same through the session.
  - `mcp-attach`: `kettle share` with a script standing in for the user, waiting for the agent's edit, and
    `kettle mcp --attach` placing it. The user's editor has the edit and saves it. Attaching where nothing is
    shared says how to start a share.
