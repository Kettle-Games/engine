# Shipping a Kettle game on Steam

How a Kettle build becomes a Steam build. Kettle lays the build out for Steam's content builder, and you upload it
yourself with Valve's `steamcmd`. Kettle never uploads anything, never asks for a Steam account, and never sets a build
live.

## 1. The game's Steam settings

In `kettle.project.json`:

```json
"steam": {
  "appId": "5582170",
  "depot": "5582171",
  "libraries": {
    "win-x64": "natives/steam/steam_api64.dll",
    "linux-x64": "natives/steam/libsteam_api.so"
  }
}
```

- `appId` is the game's app on Steam, and `depot` is the depot its builds go into.
  - Each target needs a depot of its own, because Steam would mix the files of two builds in one depot. To give a
    target its own, set `targets.linux.steamDepot` (or `targets.steamdeck.steamDepot`). You make the depot in
    Steamworks under App Admin › SteamPipe › Depots, and choose there which operating system it's for.
- `libraries` names Steam's own library for each runtime. It is Valve's redistributable file from the Steamworks SDK,
  and Kettle doesn't carry it.
  - A build copies it beside the program.
  - Without it the game runs, but without Steam. The build says so.

**Bards:** `kettle convert-unity` fills these in.
- The ids come from Bards' `BuildPipeline/Steam/steam.config.json`: app 5582170, depot 5582171, which is Windows.
- The libraries come from the Steamworks.NET package that Unity fetches into `Library/PackageCache`. Open the Unity
  project once before converting, so the package is there.
- Bards' Steamworks.NET is 2025.164.1, which is newer than Kettle's binding (2024.8.0). Steam's library is meant to work
  with older bindings. If it doesn't, the game logs "no Steam: …" and plays on without it. Try `--steam` once with
  Steam running before uploading.

## 2. Build

```bash
kettle build --project <game> --target windows --steam
```

- Use `--target linux` or `--target steamdeck` for those; each target is laid out beside the others.
- `--steam` is passed to `Builder.Build(..., steam: true)`, from the editor lane's command line.

This makes the usual build folder, then a `steam` folder beside it, laid out like the Steamworks SDK's
`tools/ContentBuilder`:

```
steam/
  content/windows/            the build, as shipped (no symbols, no steam_appid.txt)
  scripts/app_build_5582170.vdf
  scripts/depot_build_5582171.vdf
  output/                     steamcmd's logs and cache
```

- **The app script:**
  - names every depot that has a target laid out;
  - previews (`"Preview" "1"`): steamcmd checks the files and uploads nothing;
  - sets nothing live (`"SetLive" ""`).
- **Each depot script** maps `content/<target>/*` to the depot's top, and leaves out `*.pdb`, `*.dbg` and
  `steam_appid.txt`.
- **The app id:**
  - `build.json` in the build holds it (`"steamAppId"`).
  - Launched from Steam, Steam gives the game its app id itself.
  - Run any other way with `--steam`, the player passes the id from `build.json` to Steam (`SteamAppId`). That is what
    a `steam_appid.txt` beside the program does in development, so none is shipped.

## 3. Upload

These steps are yours. They need the Steam account that has the app.

1. **Get steamcmd.**
   - Windows: from the Steamworks SDK's `tools/ContentBuilder/builder` folder, or Valve's download.
   - Linux: the `steamcmd` package.
2. **Log in once**, so steamcmd caches the login. Steam Guard asks for a code the first time.

   ```bash
   steamcmd +login <account> +quit
   ```

3. **Preview the upload.** Nothing is uploaded; the log in `steam/output` lists the files it would send.

   ```bash
   steamcmd +login <account> +run_app_build <full path>/steam/scripts/app_build_5582170.vdf +quit
   ```

4. **Upload for real.** Change `"Preview" "1"` to `"0"` in the app script and run the same command again. The build
   appears in Steamworks under App Admin › SteamPipe › Builds, live nowhere.
5. **Set it live on a beta branch** in that same page, such as `kettle`, made under Builds › Manage betas. Players opt
   in from the game's Properties › Betas in Steam.
   - Setting a build live on `default` puts it in front of everyone, so leave that until the beta is tried.
   - Writing the branch into `"SetLive"` does the same in the script, but the partner site is the safer place for it.
6. **Launch options** (Steamworks › Installation › General):
   - Windows: `Bards.exe`, on Windows.
   - Linux and the Deck: `Bards`, on Linux. It needs no wrapper script.

## Not yet

- Signing the Windows program.
- Steam's library is checked only by the build's library scan (`Binaries`). The first run with a real Steam account
  is still to do (milestone 12b's list in STATUS.md).
- `SteamAPI.RestartAppIfNecessary` isn't called, so a copy started outside Steam doesn't relaunch through Steam. Bards
  runs offline without Steam, so this is left out.
