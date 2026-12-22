# Try Bards on Kettle

One command converts the Bards Unity project, builds the game for your PC and starts it, or opens it in Kettle's
Studio editor. Bards is only read: nothing is written into its folder, and nothing converted goes into this
repository.

## What you need (Windows)

1. **The .NET 10 SDK, x64**: <https://dotnet.microsoft.com/download/dotnet/10.0> (the SDK, not just the runtime).
   Open a new PowerShell window after installing it.
2. **Microsoft's C++ build tools.** The game is compiled ahead of time and linked with them. If you have Visual
   Studio (2022 or 2026), add the **Desktop development with C++** workload in the Visual Studio Installer. If you don't,
   install **Build Tools for Visual Studio** (2022 or 2026) from <https://visualstudio.microsoft.com/downloads/> with that
   workload.
3. **Bards** at `C:\Projects\bards`, opened in Unity at least once (Unity downloads the packages Bards takes from
   git into `Library\PackageCache`, and Kettle reads them there). Bards somewhere else? Give its folder to the
   command.
4. **About 3 GB free** where the output goes (`%LOCALAPPDATA%`, on C:, unless you give `-Out` a folder on another
   drive); the command checks before it starts.
5. This repository and Kettle's engine side by side, as **Get Kettle.cmd** (in the engine's repository) puts them:
   `C:\Projects\bards-kettle` and `C:\Projects\engine`. The engine somewhere else? Set `KETTLE_ENGINE` to its
   `engine` folder (the one holding `Kettle.slnx`).

## The command

Double-click **Play Bards.cmd** or **Bards in Studio.cmd** here. Or, in PowerShell, from this repository's top folder:

```powershell
.\try-bards.ps1
```

PowerShell may refuse to run scripts on a fresh PC. If it says running scripts is disabled, run this instead:
`powershell -ExecutionPolicy Bypass -File .\try-bards.ps1`.

The command:

1. Checks the .NET SDK, the C++ tools and the Bards folder, and stops with what to install if one is missing.
2. Compiles the Kettle editor (a minute or two the first time).
3. Converts Bards into `%LOCALAPPDATA%\Kettle\bards\project` (a few minutes).
4. Builds the game into `%LOCALAPPDATA%\Kettle\bards\project\build\windows` (several minutes the first time; much
   less after, because files that haven't changed come from the build cache).
5. Asks: **p** to play, **s** to open the Studio editor, **q** to stop.

Options:

| | |
|---|---|
| `.\try-bards.ps1 D:\Work\bards` | Bards in another folder |
| `-Play` / `-Studio` / `-BuildOnly` | skip the question |
| `-Share` / `-Join <link>` | edit together from two machines: [TrySession.md](TrySession.md) |
| `-Reuse` | use the last build: no converting or building (for example `-Studio -Reuse`) |
| `-Out D:\KettleBards` | another output folder (outside Bards and this repository, empty or made by this command) |

Run it again after pulling a newer engine, or after changing Bards in Unity: it converts and builds again.
The built game is a normal folder: run `Bards.exe` in `%LOCALAPPDATA%\Kettle\bards\project\build\windows` any time.

On Linux or macOS: `./try-bards.sh` (same options with two dashes: `--play`, `--studio`, `--reuse`,
`--out`). On Linux the build also needs `clang` and `zlib1g-dev`.

## What you should see

- **The menu**: Bards, with Play Offline, Host Game and Join Game (plain white buttons: Bards' own menu scene).
- **Play Offline** → the Overworld, in Swell: your bard by the caravan and the horse, with the zone's name and key
  ("Swell, G major, 4/4") fading in at the top.
- **Walk** with WASD and the mouse, **Space** to jump, **Shift** to dash. **E** at the caravan opens it: take an
  instrument (the lute, say) from its Instruments tab. **M** opens the map and **J** the journal (Q and E
  switch their tabs). **F1** hides the HUD.
- **Two players**: start the game twice (or on two PCs on the same network). In one, press **Host Game**: it shows
  a 6-letter room code. In the other, press **Join Game**, type the code and press **Join**. Each sees the other's
  bard. Two machines, the firewall prompt and editing together in the Studio: [TrySession.md](TrySession.md).
- **The Studio editor** (`s`, or `-Studio`): the converted Bards in Kettle's editor, on its first scene (the menu).
  **Scenes ▾** at the top left lists the scenes: click **Overworld** to go there (it opens running), **+** to open
  one beside the others, **−** to take one out. The run pill at the top centre is **Pause · Stop/Play · Step**
  (**F2**, **Ctrl+P**, **F3**), with **Editor | Game** (**F4**) under it: Play goes to Game (the game's own camera,
  only the pill showing), Editor brings the panels back while it runs. **H** shows the hierarchy, **I** the
  inspector, **Ctrl+Z** undoes.
  While it runs, edits are for that run only unless the object's **Save play mode edits** switch (top of the
  inspector, or **Ctrl+L**) is on; the default is in the kettle menu's Preferences. At Stop, a toast offers **Keep
  them** for the run-only edits. What the game made while running (your bard) is listed and outlined as *spawned*,
  and its inspector says when and by what it was spawned; it goes at Stop.
  **T** takes up the terrain brushes (raise, set height, paint); each stroke shows as a toast and undoes on its own.
  **C** opens the console, where `help` lists the commands; `terrain raise "Overworld Terrain" at (112, -200) radius
  26 strength 2.5` raises a hill north-west of the spawn (Ctrl+Z takes it back out). There's no Save: every change is
  kept as you make it, in the converted project, never in Bards (the next `try-bards` run converts afresh and replaces
  it).
- **Windows Firewall** asks about `Bards.exe` the first time you host: allow it on private networks for rooms on your
  network.

## Where things are

| | |
|---|---|
| Converted project | `%LOCALAPPDATA%\Kettle\bards\project` (`convert-report.md` and `scripts-report.md` say what was converted and what was left behind) |
| Built game | `%LOCALAPPDATA%\Kettle\bards\project\build\windows\Bards.exe` |
| The game's log and settings | `%LOCALAPPDATA%\Bards\player.log`, `prefs.json` |

To start over, delete `%LOCALAPPDATA%\Kettle\bards`.

## Known gaps

- **Not yet seen on a real GPU.** Everything above is checked on Linux with a software GPU and on Windows CI with
  WARP (Microsoft's software renderer). An RTX 4070 should be far faster, but D3D12 on real hardware hasn't been
  run; if the window is black or the game stops, `%LOCALAPPDATA%\Bards\player.log` says why.
- **Ground detail**: the roads' cobbles, ruts and moss near the camera aren't drawn yet (the painted ground map is).
- **3D sound levels**: sounds placed in the world (muses, songbirds) may be up to 3 dB louder than in Unity.
- **No microphone** is fine: Bards' voice chat is just silent without one.
- **Line endings and paths are fine**: Git for Windows checks Bards out with CRLF line ends, and converting that
  gives the same project (`unity-convert-crlf`, and the whole of Bards compared on Linux); the deepest file the
  build writes is about 120 characters under the repository, well inside Windows' 260.
- **The first run is slow**: the editor compiles, then Bards converts and the game compiles ahead of time.
- **Steam** rooms need Steam running and a Steam build; rooms by code work without it.
- What the converter leaves behind, and why, is listed in the converted project's `convert-report.md`.
