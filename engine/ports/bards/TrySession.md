# Bards on two machines

There are two ways to use Bards from two machines, and each works over your own network today:

- **Play together.** Two copies of the game share one world, joined by Bards' room code.
- **Edit together.** Two Studio editors are in one session: edits show on both, and one person's Play runs both
  games.

Both start from [TryBards.md](TryBards.md), so set up the first machine that way first.

## What each machine needs

- **Everything in [TryBards.md](TryBards.md)**: the .NET 10 SDK, this repository and Bards. A Steam Deck or a Linux
  machine runs `./engine/ports/bards/try-bards.sh` with the same options as below, spelt with two dashes (`--share`,
  `--join`).
- **The same commits on both.** Use the same engine commit (`git pull` on both) and the same Bards commit.
  - Each machine converts Bards for itself. Matching commits give byte-identical copies, so a joiner starts at once.
  - Editing still works when the commits differ: the session sends the joiner the scenes and the files edited in it.
    Anything else that differs (a model, a script) stays different, though.
- **The C++ build tools only for playing.** Editing together opens the Studio editor, which doesn't build the game, so
  a machine that only edits doesn't need them.

## Play together (the game)

1. On both machines: `.\engine\ports\bards\try-bards.ps1 -Play`. You can also build once with `-BuildOnly` and then run
   `Bards.exe` from `%LOCALAPPDATA%\Kettle\bards\project\build\windows`.
2. On the host: press **Host Game**. It shows the room code, six letters such as `4F2 K9A`; the Esc menu's Game page
   shows it again later.
3. **The firewall prompt** comes up on the host the first time: "Windows Defender Firewall has blocked some features of
   Bards". Tick **Private networks**, untick Public, and press **Allow access**.
   - If you dismissed it, open *Windows Security › Firewall & network protection › Allow an app through firewall*, then
     tick Private for Bards.
   - The joiner doesn't need to allow anything.
4. On the other machine: press **Join Game**, type the code (spaces and lower case are fine; O, I and L are read as 0,
   1 and 1), then press **Join**.

**What to expect:**
- Each player sees the other's bard. Horses, the caravan, outfits and songs are shared.
- Each player sends about 1 KB/s. The host sends 4–5 KB/s to each player.
- If the host quits, everyone goes back to the title with "Disconnected from the room". Bards has no host handover.
- The game uses UDP port 7777.
- If the join fails, the game's log (`%LOCALAPPDATA%\Bards\player.log`) says why.

**Over the internet.** A plain room code holds the host's address on its own network, and Bards' Join field takes six
characters, which is too short for a public address. Forwarding the port doesn't change that. Two ways around it:

- **A VPN that puts both machines on a private network works today.** For example, ZeroTier's networks use 10.x or
  172.16–31.x addresses. On the host, set `KETTLE_ROOM_ADDRESS` to the host's VPN address before starting the game, so
  the code holds that address rather than the home network's:

  ```powershell
  $env:KETTLE_ROOM_ADDRESS = "10.147.17.5"
  .\engine\ports\bards\try-bards.ps1 -Play -Reuse
  ```

  Tailscale's 100.x addresses don't fit the six-letter field.
- **Steam's relay: built, but the check with two real accounts is yours, on your machines.** With Steam, Host Game
  opens a Steam lobby holding a six-letter code, and Join Game finds the lobby by that code and connects through
  Steam's relay. Nobody forwards a port or shares an address. See [Play through Steam](#play-through-steam) below.

### Play through Steam

On both machines:
1. Start Steam and sign in. Each account needs Bards (app 5582170) in its Steam library, because Steam only starts a
   game for an account that has it. A second account can get it with a key from Steamworks.
2. Build the game: `.\engine\ports\bards\try-bards.ps1 -BuildOnly`.
   - The build puts Steam's library (`steam_api64.dll`) beside `Bards.exe`. It comes from the Steamworks.NET package
     Unity fetched into Bards' `Library\PackageCache`, so open Bards in Unity once first.
3. Start the game with Steam:

   ```powershell
   & "$env:LOCALAPPDATA\Kettle\bards\project\build\windows\Bards.exe" --steam
   ```

   A game Steam itself starts (once a build is uploaded to Steam) uses Steam without `--steam`.

Then use Host Game and Join Game as above.
- **The code shows a moment after Host Game**, once Steam opens the lobby.
- **Both machines must play the same way.** A game started without Steam uses LAN codes, and it can't find a Steam
  room.
- **If Steam can't start,** the game plays on with LAN codes. Its log (`%LOCALAPPDATA%\Bards\player.log`) says why,
  for example `net: no Steam (Steam isn't running, …): rooms are LAN codes`. When Steam is on, the log says
  `net: rooms go through Steam as <your name>`.
- **What isn't known yet:** Bards' Steamworks.NET is newer than the binding Kettle uses ([Steam.md](../../docs/Steam.md)). If
  the game says the library "is a different version", that's the place to look.

## Edit together (the Studio editor)

### On the machine that shares

```powershell
.\engine\ports\bards\try-bards.ps1 -Share
```

Add `-Reuse` to keep the converted project, and the edits in it, from last time.

The command:
1. Converts Bards, as `-Studio` does, but doesn't build the game.
2. Copies the converted project into the session's own copy, `%LOCALAPPDATA%\Kettle\bards\project\.kettle\share`.
   The session writes everyone's edits there in one order. The first copy is about 270 MB and takes a few seconds;
   after that only what changed is copied.
3. Starts the session on TCP port 7777 over TLS, opens the Studio editor in it as the owner, and prints the link for the
   others:

   ```
   sharing Bards on 192.168.1.20:7777 (TLS; port 7777 TCP). Others join with:
     kettle://join/192.168.1.20:7777/Xq3…
     on their machine: .\engine\ports\bards\try-bards.ps1 -Join kettle://join/192.168.1.20:7777/Xq3…
   ```

**The firewall prompt** comes up here the first time: "Windows Defender Firewall has blocked some features of kettle"
(or of ".NET Host"). Tick **Private networks** and press **Allow access**. If you dismissed it, allow `kettle` as
described for the game above.

### On the other machine

```powershell
.\engine\ports\bards\try-bards.ps1 -Join kettle://join/192.168.1.20:7777/Xq3…
```

This converts Bards on this machine (`-Reuse` skips that) and opens the Studio editor in the session.

### What to expect

- **Faces:** each person's face is in the session corner (top right).
- **Edits:** a moved tree, a tuned value or a terrain stroke shows on both machines a moment later.
- **Undo:** Ctrl+Z undoes only your own edits.
- **Play:** one person's Play (Ctrl+P) starts both games from the same place, and Stop stops both. Play shows the
  Game; the **Editor** button (or F4) brings the editor back while it runs. **Pause** and **Step** (F3) hold and step
  everyone's game.
- **Save play mode edits:** while playing, an edit stays in your run only, unless its object's **Save play mode
  edits** is on (the inspector's switch, or Ctrl+L on the selection). Then it reaches everyone, running and saved. The
  switch is the session's: everyone's copy of the object follows it. Stop offers your run-only edits back ("Keep it" /
  "Keep them"), and keeping them shares them. Where every object starts is the Play presser's preference (Kettle menu ›
  Save play mode edits, off unless changed).
- **What the game spawned** (the bards, the caravan's visuals) is listed at the end of the hierarchy, tagged
  *spawned*, while it runs. Click one to inspect it. It goes at Stop.
- **Scenes:** open another scene beside the first (the Scenes menu, or `open "scenes/Menu.scene.json" additive` in
  Ctrl+K). That's for you only. Moving an object into it (`move <object> to scene "…"`) is an edit like any other: it
  reaches everyone, and Ctrl+Z takes it back.
- **Inviting more people:** the session corner's **Invite by name** makes another link, with this machine's network
  address in it.
- **Bandwidth:** about 15 KB/s up and 45 KB/s down per person while everyone moves the camera. Joining a session
  that's under way costs about 13 KB.
- **When the sharer closes the Studio,** the session goes on until the last person leaves. Ctrl+C in the sharer's
  window ends it at once.
- **Where the edits end up:** in each machine's converted project, never in Bards. The next `try-bards` run without
  `-Reuse` converts afresh and replaces them.

**When the connection has trouble**, the Studio says so in a toast, and nothing you do is lost:
- **Wi-Fi drops, or a cable is pulled:** "Lost the link to the session: reconnecting". Keep editing. Your edits wait
  and go out once it's back: "Back in the session: caught up with 3 edits; 2 of yours sent".
- **A laptop sleeps and wakes:** the same. The session let it go while it slept, and it comes back with what it
  missed.
- **The host stops and starts the session again** (closes `-Share` and runs it again with `-Reuse`, or restarts
  `kettle serve`): "The host stopped the session: reconnecting when it's back", then "The host restarted the session:
  …". Undo starts afresh from there: edits made before the restart can't be undone with Ctrl+Z.
- **The host's machine crashes or the process is killed:** the same as a stop, without the goodbye ("Lost the link
  to the session: reconnecting"). The host's unsaved edits come back from its command log when it starts again.
- **No edit is made twice,** even one sent at the moment the link went, or one the host took just before it crashed.
- **Restarting without `-Reuse`** converts Bards afresh on the host, so the session starts from Bards as it is. A
  joiner whose copy has the old session's edits is sent the session as it is now.

**The link is a key.** Anyone who has it can edit, until it's revoked:
- `-Share` makes a new link each time, and the old ones keep working.
- To list the links: `dotnet run --project engine\hosts\Editor -c Release -- invite --project "$env:LOCALAPPDATA\Kettle\bards\project\.kettle\share" --list`
- To revoke one: the same command with `--revoke <id>` instead of `--list`.

**Over the internet:**
- **Forward a port.** On your router, forward TCP port 7777 to the sharing PC. Then give the others the link with your
  public address in place of `192.168.1.20`.
- **Or use any VPN.** The session doesn't care which kind of address it is, so no change is needed.

Either way the link pins the session's certificate. A joiner can't be sent to another server, and nothing travels in
the clear.

### When joining fails

| It says | Why, and what to do |
|---|---|
| `…: no answer in 10 s` or `Connection refused` | The machines can't reach each other. Check they're on one network, that the sharer allowed kettle through the firewall, and the address in the link (the sharing PC's `ipconfig`). |
| `… isn't the server this invite is for` | The link is from before the session's copy was deleted (its certificate is new). Ask for a new link. |
| `that invite isn't valid here (wrong or revoked)` | The link was revoked or mistyped. Ask for a new one. |
| `Is port 7777 in use?` (on the sharer) | Another session or program holds the port. Give `-Share` another one: run `kettle share` with `--port 7778` (see below), and forward that one instead. |

`-Share` and `-Join` run Kettle's own commands, `kettle share` and `kettle join`. To use those directly, for example
with another port, start them from the repository:

```powershell
dotnet run --project engine\hosts\Editor -c Release -- share --project "$env:LOCALAPPDATA\Kettle\bards\project" --port 7778 --shell studio
```

## How it's checked

- **Connection trouble:** `live-sessions-drop`, `live-sessions-sleep` and `live-sessions-host-restart` run on every
  push, over TLS:
  - five dropped links, each with an edit in flight;
  - a joiner that stops running while the others edit and the server lets it go;
  - the host stopping and starting again on the same port, with edits made while it was away and one it took just
    before stopping;
  - a real `kettle serve` killed outright (no save, no goodbye) just after taking a raise of the ground whose answer
    never arrived, then started again on the same port (`live-sessions-host-killed`, slow suite).

  Each ends with every copy the same, every edit made once, and the message the Studio shows.
- **Edit together:** `live-sessions-share` runs on Linux and on Windows CI on every push, with Meadow standing in for
  Bards. It runs `kettle share`, then a second copy joins over TLS using the printed link, at the machine's own network
  address rather than loopback. The check runs twice: the second time only what changed is copied.
- **The Bards editing session:** `bards-session` runs `kettle serve`, two Studios, an agent and a late joiner over TLS
  on converted Bards. It needs Bards, so it runs on a machine with Bards, not on CI.
- **Play together:** on Windows CI, `net-meadow-room` has two built games join by room code. `net-bards-room` does the
  same with Bards where Bards is converted.
- **Through Steam:** `net-steam` and `netcode-rooms` use a stand-in Steam (lobbies, the relay's connections and
  callbacks, all in one process). `netcode-rooms` hosts and joins a room the way Bards' Host and Join buttons do once
  the game runs with Steam: the code arrives when the lobby opens, and it is typed with a space and in lower case.
- **Not checked yet:** two real machines, and real Steam. Every check runs on one machine. The check with two Steam
  accounts on two machines is yours.

## Not yet

- **Steam with real accounts.** The relay path is built and checked against a stand-in Steam, but not against Steam
  itself.
- **A host handover** when the game's host leaves.
- **Sessions through Steam's relay.** Editing over the internet needs a forwarded port or a VPN.
