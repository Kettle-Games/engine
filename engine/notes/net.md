# Networking lane notes (branch `net`)

New notes go here from 19 Dec (see [README.md](README.md)). Earlier ones are in ../STATUS.md ("Live sessions beyond
one machine", "Online play over Steam", "Netcode on a bad network") and ../QUESTIONS.md.

## Status

### Terrain strokes in a session: undo across another's strokes (20 Dec)

The check `live-sessions-terrain` (in one process, on CI):
- Ada and Bo stroke the same terrain layer at once. Both strokes are sent with index -1, and the server appends them in
  its order.
- Then they undo and redo across each other's strokes.
- They also add a paint layer each, and Ada undoes hers.

This first failed: a stroke's undo took it out by index, and once Bo's undo moved Ada's stroke, her undo was refused
("no stroke 2"). After that her stack was stuck. Engine fixed it (457eaff): the undo carries the stroke it takes out
and finds it near its index, and paint layers and detail maps are undone by name. Every copy's terrain file stays the
server's, with nothing refused.

### A newcomer gets the ops since the start, not every scene (20 Dec)

Before this, anyone joining with no history in the session (`since` -1: everyone's first join) got every open scene in
full. For Bards that was 4 MB of Overworld text and a 170 ms stall on the server. Now:
- The server keeps a hash of each scene as it was when first opened, and of each file before the first file op
  changed it (`path`, `from`, `to` of file commands).
- A newcomer's welcome is all the ops since the start, plus those hashes ("start").
- The newcomer checks its own copy against the hashes: each scene as `SceneFormat.Write` gives it, and each file's
  bytes, with nothing pending here. If any differs (an uncommitted change, another commit), it sends "full". The
  server answers with the old welcome, every scene and the touched files (`FullWelcomes` counts these).
- More than `MaxOpsInWelcome` (20,000) ops: scenes, as before.
- A reconnect (`since` ≥ 0) is unchanged: the ops after `since`.

Measured:
- `live-sessions-scale`, 21,000 objects, 156 ops: a late joiner now gets 47 KB in about 330 ms (most of that is
  hashing its own scene), against 7 MB and 770 ms before. One whose copy differs gets everything: 7 MB, about 1 s.
- `bards-session`: the agent and Cy each receive 12–15 KB (it was 4 MB), and no one was sent everything.
- The longest server pump (about 200 ms) is now the first Overworld edit: that's when the server opens the scene and
  hashes it, once.

### Bards live-editing session: serve, two Studios, an agent and a late joiner over TLS (20 Dec)

The editor counterpart of the multiplayer sweep, as the check `bards-session` (Slow; skipped without the converted
Bards, so not on CI). Five copies of the converted project: the server's, Ada's, Bo's, Cy's and the agent's. The big
folders nobody writes are linked; each copy has its own `.kettle` with the script cache shared. `kettle serve --secure
--stats` runs, and each person joins with an invite from `kettle invite`. Ada, Bo and Cy are headless Studios
(`kettle join … --headless --script`); the agent is `kettle do --join … --role agent`. The check starts each program
when the one before reaches its mark in its output. Bo goes first, then Ada; the agent starts once Bo has placed the
flower, and Cy once Ada has redone. The scripts wait on each other with `await N SECONDS` (the edit numbers below).

What happens, and what it shows:
- Ada clicks Stop: her game's dump has no bard. Ada clicks Play: Bo's game runs too (his dump has the bard).
- Live edit on: Ada sets the Old Oak's x to 99 (#1), and Bo sets the Day Cycle's start hour to 18 (#2). Each sees
  both, running and saved.
- Live edit off on Bo: he drags a flower in. It runs for him only: Ada's and Cy's `diff` don't name it.
- The agent creates three boulders by command (#3–5). It then uses the terrain brushes that just arrived from
  engine (#6–8): a raise stroke (a mound), a paint layer "Trodden", and a paint stroke of it beside the rocks.
  These are `file-terrain-stroke` and `file-terrain-entry` commands, so they go through the session like other file
  edits. Every Studio's running terrain follows, and Cy gets them in his welcome. Ada's picture from above shows the
  mound, the stripe and the rocks. The `terrains` folder is copied, not linked, so the strokes are each copy's own.
- Ada's `undo mine` (#9) takes back the oak, and only it: the hour, the rocks and the terrain stay. Her `redo mine` is
  #10.
- Cy joins late, while the game runs, and gets the oak, the hour and the rocks. Cy scales a rock (#11).
- Bo clicks Stop, then "Keep them" on his toast: the flower is #12, and everyone's scene has it.
- At the end, all five copies' files are byte-identical. That includes the Overworld scene, the Day Cycle asset and the terrain file.

Found and fixed on the way:
- The server only had the project's start scene (the Menu) open. Every Overworld edit was refused: "scene
  scenes/Overworld.scene.json isn't open". Now an edit opens the scene it names on the server and on every client
  (`SessionServer.OpenScenes`), if that scene is in the project's file index. Nobody can make others open a path of
  their choosing.
- The server's pump made a list of people on every call. Now it goes by index: a quiet pump allocates nothing.
- Studio scripts' and `kettle do`'s `await N` gave up after 60 s. Now `await N SECONDS` (out of lane, in
  hosts/Editor). A late joiner loading Bards takes longer than that.

Measured. `kettle serve --stats` prints the server's pump cost (quiet and busy) and each person's bytes:
- A quiet pump takes about 1 µs and allocates 0 B (66,000 quiet pumps in the run).
- Before the smaller welcome above: pumps with messages averaged 5 ms, at most 160 ms. The cost was the welcome: a person with no history in the session
  (the agent, and Cy) gets every open scene in full, and the Overworld is 3.7 MB of text. That was 4 MB to each of them
  and 1.9 MB allocated on average per busy pump.
- Ada and Bo, in from the start, received about 38 KB in 77 s and sent 2–8 KB.
- `live-sessions-scale` (in one process, on CI) measures the server with 21,000 objects. Three people present every
  frame (their camera and pointer), Ada drags an object (an edit every 6 frames), Bo sets a field twice a second and
  the agent creates an object every second, for 10 s at 60 fps:
  - a quiet server frame: 0.1 µs, 0 B;
  - a frame with messages: about 0.1 ms on average, 99th percentile about 3.5 ms, at most about 6 ms;
  - each person sends about 14 KB/s and receives about 45 KB/s (the others' presences);
  - a late joiner catches up in about 0.8 s and receives 7 MB.
- The slow frames are the agent's creates, about 4 ms each with 21,000 objects. `CreateObject` checks that each new
  ID is free with `Workspace.UsesComponentId`, which walks every component in the scene, once per new ID. That is
  kernel code (not ours); told the Coordinator.

Not done:
- Bo's own feed shows his Day Cycle edit three times (10 → 18, 18 → 10, 10 → 18). A file edit is taken back until its
  place in the order comes, by design, and the feed's toasts show that wait as edits. That's for the editor's feed.

### Bards' multiplayer coverage: two built players by room code, and four (20 Dec)

The multiplayer half of the coverage sweep. The results are a column in STATUS.md's Bards table, with pictures from
both sides in `docs/status/bards/mp-*.png`.

How it was run:
- Built Linux players on one machine, `--headless --deterministic --realtime --shot-only`.
- The host presses Host Game in Bards' menu. Each joiner presses Join Game, types the code and presses Join.
- Everything is driven by Bards' own input (`--hold`, `--aim`, `--click`), plus `--place` and `--stand` to reach a spot.
- Each run logs `--watch` positions, so the two sides' tracks can be compared.
- For notes and the clock only, the scratch copy's HandNoteSync and DayNightCycle logged a line (removed afterwards;
  the Bards project is untouched).

| What | Result |
|---|---|
| Riding | The joiner rides. The host sees the horse on the same path about 1 s later. |
| Caravan | Hitched and ridden by the joiner. It follows on the host, the same track 1 s later. Both feeds say "Username hitched the caravan." |
| Singing together | Both sing at once. All 10 notes each way arrive in order, in 3–20 ms. Notes sent while the receiver was taking a picture (about 1 s each on this software GPU) wait for its next frame; that's the harness, not the network. |
| Day/night | The same hour on both, within 20 ms of clock. |
| Crows, boars | The host owns and simulates them. Its AI picks remote players: a Knell crow dives at the joiner again and again, and a Bellow Woods boar charges it. The joiner's copy follows the same track. |
| Journal, map | The joiner's map shows the host's marker where the host is. Its journal has the host's "Discovered Knell" and the host's crow incidents. |
| Leave Room, in again | Online, the Game page has Room Code, Copy and Leave Room (not Back to Title). Leave Room goes to the title; Join Game again gets in as player 2, and both see both bards. |
| Host leaving | The joiner goes to the title: "Disconnected from the room." Bards has no host handover (NGO has none either). |
| Four players travelling | One rides with the caravan hitched, three walk (W and Shift). While moving, the host sends 13.3 KB/s (4.4 to each joiner) and gets 1.7 KB/s. Each joiner sends 1.1 KB/s and gets 4.4–5.2 KB/s. Every machine puts the walkers at the same spots, to the centimetre. |

Things that look like bugs but aren't:
- The boar charges whoever is in its guarded box: 12 × 6 × 12 m, starting at the boar root's height. At Bellow Woods 1
  the ground is 0.7 m below the root, so nobody standing there is inside the box, host or joiner. Bellow Woods 2 works.
- Each player's prefs pick the outfit colours. Two copies on one machine need separate `XDG_DATA_HOME`s.

**Fixed: a game that goes online from its menu ran unpaced** (hosts/Player/Program.cs, the engine's file).
- Before: the player decided whether to keep the game's pace once, at startup (`--realtime`, or already connected).
  A Bards copy hosting from its menu with `--deterministic` then ran flat out, about 77,000 frames a minute, while it
  waited for players. Its offline audio capture grew until it threw OutOfMemory. A joiner raced through all its
  frames before its connection formed.
- Now: pacing starts at the first frame with a transport (hosting, or dialling). It counts from that frame, so menu
  frames before it don't have to be waited out.
- `net-bards-room` now runs both copies with `--deterministic` and no `--realtime`, and expects each to keep the pace
  (under 80 frames a second). With the old player it fails.

The rest, run with two (20 Dec), all with no exceptions in either log:
- Songs tab: the joiner presses J, E, then Enter twice (the first picks the song, the second plays it). The host gets
  LoopPerformanceSync's song, loop and start time in one frame, so both play the loop phase-locked on the shared
  MusicClock. They arrive loop first, then song, then start; Bards reads them together, so the order doesn't matter.
- Muses: per player. The joiner at The Old Bell with Tab sees the phrase on its own staff; nothing is sent.
- Wading: both wade in Bellow; each feed has both "waded into Bellow" lines, the joiner's journal both "Wet Boots".
- Climbing: ClimbStateSync carries it. The host sees the joiner's climb about 1 s behind, and its "lost their grip".
- Outfit at the caravan: the joiner changes to the Wanderer (#A82980); the host shows it. The host's `--dump-shot`
  lists only its own PlayerOutfit even while the joiner is there, though its picture shows the joiner's outfit; the
  dump looks like it walks only the local player's objects. Not looked into further.
- Bellow Woods 1's boar doesn't notice a player downhill of it: Bards' guarded box starts at the boar's root height,
  and the ground there is 38 cm lower. Kettle's terrain and feet match Unity's to a few cm, so it's Bards'; it is in
  QUESTIONS.md for the user.

### Play and Stop are the session's (20 Dec)

EditorLook's fifth round: Play and Stop belong to the whole session, not to one copy. A member's `play` or `stop`
line (or `SessionClient.PlayGame()` / `StopGame()`) goes to the server as the play actions `run` and `halt`. The
server keeps `Running` (null until the first Play or Stop, so a session nobody has stopped keeps its Pause and Restart
as before) and `RunBy`, and broadcasts them in every play state. On every member, `SessionClient` then calls the
kernel's own `LiveBridge.Play` or `Stop` itself (the Coordinator's ruling), joining included: a late joiner opens to the
session's state. `PlayChanged` fires with the action `run` or `halt` and who did it, for the toast.
- Stopped: pause, resume and restart are refused ("stopped: play first"). A second Play or Stop is refused too.
- Stop lets go of the player's input (nobody drives a stopped game). Viewers can't press either.
- There is no shared list of run changes. Each person's "Live edit" is the editor's: on, edits are ordinary shared
  `set`s and reach every running game; off, they stay local (`now`), and Keep at Stop sends ordinary sets.
- The session's Restart and Back to before are gone (the editor dropped them, editor ef494e9): Stop, then Play. The
  kernel's own `restart scene` and `back to before` stay for agents and checks (engine's call).
- Check: `session-play-stop` (a room of four with real runtimes: Stop holds everyone's game at its start, Play starts
  them together and they run alike, late joiners follow either state, the refusals, input let go, a shared set reaching
  every running game). With the client's follow-up removed it fails "Bo's game stopped with Bo's Stop".

### Presence for the editor's shell (19 Dec)

The editor lane asked for the presence API behind the new shell's avatars, follow camera, edit rings, agent areas,
History and Invite. In `SessionClient` (a person's id is their name throughout):
- `People`: name → (role, online, edits). Agent = `Role.Agent`. `Folders`: name → the scene path prefixes an agent may
  edit (empty: everywhere). Initials and colour are left to the shell (a stable hash of the name).
- `Present(camera, follow, pointer, editing, area)` sends this person's selection with whatever is given. Everyone's
  lands in `Presence`: name → {selection, camera, follow, pointer, editing, area}, passed on as sent (the shapes are the
  editor's). `SessionClient.Editing(object, component, field)` makes the `editing` value. Someone who joins later gets
  everyone's latest at once.
- `MadeBy(Entry)`: who made a `Who.Peer` history entry.
- `RequestInvite(role, name, folders)`: owners only, in a secure session (kettle serve). The answer lands in
  `Invites` as "kettle join ADDRESS TOKEN", with `Address` set by the app to what it dialled. Otherwise
  `Messages` gets "no invite: why".
- Already there: `Lock`/`Unlock` and `Locks` (soft locks while dragging or typing), and `FileLocks`.
Check: `live-sessions-presence`.

Round two (the editor's asks, the Coordinator's E3b items):
- Presence passes through whole: whatever members the editor sends (also `scene`, `mode`, `doing`, `progress` as
  `Present` arguments), stamped with `person`. Over 4 KB it's refused. With `PresenceEveryMs` set, `Present`
  sends at most that often: a newer call replaces a waiting one and `Pump` sends it, so the last always goes. It's 0
  by default, because the editor's shell paces its own (`ShareEveryMs`, 10 a second).
- `SessionSeqOf(Entry)`: the session's number for an entry, the one `revert #n` takes. It works for one's own edits
  once the server confirms them, for others' edits, and for checkpoints. A "checkpoint" from the session now also
  goes on each copy's own timeline (`Kernel.Checkpoint(name, Who.Peer)`), so History and `restore "name"` find it.
  `restore` counts as an edit, so a viewer is refused at home.
- Invite links: `SessionInvites.Link(address, token)` = `kettle://join/HOST:PORT/TOKEN`, `ParseLink`, and the
  owner's `InviteLinks`. `kettle join` takes a link as well (`hosts/Editor/Program.cs`, 3 lines). Registering
  kettle:// with the OS isn't done.
- `Stop(person)`: an owner sends someone away (an agent at work): "bye: ada stopped you", and the invite they came with
  is revoked.
- Playing together: the server keeps `Paused`/`PausedBy`, the last restart's snapshot name and `InputOwner`.
  `Pause`, `Resume`, `Restart`, `BackToBeforeRestart`, `TakeInput`, `ReleaseInput`; everyone gets
  `PlayChanged(action, by, previous)` with the state in `Paused`, `PausedBy`, `Snapshot`, `InputOwner`/`HasInput`, and
  a newcomer gets "state". The session only coordinates: each editor runs its own world, so on "restart" it keeps its
  world under `Snapshot` and restarts it, and on "back" it returns to that snapshot (the editor lane's runtime side).
  Viewers watch: they can't pause, restart or take the player. When the driver leaves, nobody drives.

### macOS allocations: LiteNetLib's pools filled up front (19 Dec)

engine-apple failed net-audit (280 B on the main thread over 300 frames) and net-predict (168 B a frame). Both came
from LiteNetLib's packet pool, not a macOS socket path. LiteNetLib makes a packet whenever its pool is empty, on the
thread that sends (ours), and the pool only fills as packets come back. So it allocates at each new peak of packets in
flight, and that goes on for longer on a slow machine (CI's Mac runs net-predict 5× slower than Linux).
`UdpTransport.FillPacketPool` now fills the pool at start with 256 full-size packets (~370 KB a transport), and the
event pool with 256 events, through LiteNetLib's own internal get and recycle. There is no public way to do it, so it
uses reflection, kept for NativeAOT with `DynamicDependency`; the built player logs a warning if a new LiteNetLib
breaks it (it doesn't now). `SimulatedTransport` makes its 128 buffers and queue room up front too.

- net-predict now allocates 0 B over its 60 frames after only 60 frames of warm-up (was 2–80 B a frame on Linux,
  168 B on macOS). Its budget is now 0, not 128.
- net-audit: 0 B on the main thread after 2 s of warm-up as well. LiteNetLib's background threads still make ~1 KB in
  the first seconds, so the check keeps its 10 s warm-up. Windows CI saw 2.5 KB there over the 5 s measured (before the pools were filled up front), so
  the whole-process limit is 16 KB: a per-packet cost would be tens of KB. The main thread must make exactly 0.
- Both checks now say where any bytes went (`NetAllocations`: the transport's poll, handling each kind of message,
  sending, and the rest of the frame) and, in net-audit, on which frames. A failure on a machine we can't run then
  names its cause.

### NetworkTransform's settings, and players' start spots (19 Dec)

**NGO NetworkTransform's inspector settings** are fields of Kettle's `NetworkTransform` (so a game's
`ClientNetworkTransform` loads from a converted scene with no "no public field" warnings), under Unity's names.
Honoured:
- `SyncPositionX/Y/Z`, `SyncRotAngleX/Y/Z`: followers take only those axes (rotation by Euler angle) and keep their own
  value on the others.
- `Interpolate`: off, followers jump to each pose (Kettle's `smoothing` still sets how; `Interpolate` off wins).
- `InLocalSpace`: poses are `localPosition`/`localRotation`, sent and applied in the parent's space.
- `PositionThreshold` (m), `RotAngleThreshold` (degrees): the mover sends once it has moved or turned past them since
  the last pose sent. The pose it comes to rest at is still sent exactly, once and reliably. Kettle's defaults are 0
  (any change); a converted scene brings Unity's.
- `AuthorityMode`: Server makes it host-moved; Owner (Kettle's default, unlike Unity's) leaves it to `ownerAuthority`.
  A game's override of `OnIsServerAuthoritative` (ClientNetworkTransform) still wins, as in Unity.

Accepted but not used yet: `SyncScaleX/Y/Z` and `ScaleThreshold` (Kettle doesn't send scale), `UseHalfFloatPrecision`,
`UseQuaternionSynchronization`, `UseQuaternionCompression` (always full floats and whole quaternions),
`SlerpPosition`, `SwitchTransformSpaceWhenParented`, `TickSyncChildren`, `UseUnreliableDeltas`,
`Position/Rotation/ScaleInterpolationType` and `…MaxInterpolationTime` (one way of gliding, `interpolationDelay`).
Also `Position/Rotation/ScaleLerpSmoothing`, `AutoOwnerAuthorityTickOffset` and `NetworkTransformExpanded` (Unity's
inspector foldout), which Bards' Player View saves.
The converter (`UnityConverterUi.cs`, outside this lane) copies these settings for the package's own NetworkTransform.
Check: `netcode-transform-settings`.

**Start spots.** A player's object now stands on its client number's spot (`PlayerStart + PlayerSpacing × id`), not
in the order players finished loading. That order was what made net-meadow-4 flaky on CI: players 1 and 2 finished
loading the other way round, so they swapped start spots, and player 1 ended 2 m from where the check expected. It
wasn't the timing of the walk. If a spot is taken (a rejoin), or an id is over 15, the player gets the first free spot.
net-audit checks the spots.

net-meadow-4 also failed on Windows CI: player 1 stopped after its fixed 360 frames while player 3, which had joined
later because process start-up is slow there, was still in the air. Players now take `--until-still [seconds]`
(`NetworkSession.WaitStill`): after their `--frames`, they keep playing until no networked object has moved for that
long, or a minute passes. In the check, player 1 waits for 1.5 s with nothing moving and the others for 4 s, so player
1 still leaves first. It passes with players joining 2 s apart. The flag is in `hosts/Player/Program.cs`, the engine's
file: 5 lines beside `--until-alone`.

### Four players: nothing allocated a frame, and the bytes each one costs (19 Dec)

Slow check `net-audit` (`checks/Kettle.Checks/NetAuditChecks.cs`): a host and three players in one process over
plain UDP on loopback, 60 frames a second, every pawn walking all the time (so every `NetworkTransform` sends at its
30 a second) and the host bumping a `NetworkVariable<int>` on every pawn twice a second; also a once-a-second clock.
After a 10 s warm-up it measures 5 s (300 frames):

- **Allocations: 0 B on the main thread and 0 B in the whole process** (`GC.GetTotalAllocatedBytes(precise)`, which
  takes in LiteNetLib's logic and receive threads). The check fails on any main-thread byte, and on more than 2 KiB in
  the process.
- Warming matters: after only 2 s the process still made ~300–900 B a second, all on LiteNetLib's threads. That is its
  packet pool growing to the most packets ever in flight, and pooled packets first used for a small send getting a
  full-size buffer when next used to receive; it settles within 10 s and stays at 0. Our side (the `NetWriter` pool,
  `Simulation`'s pool) is warm after the first frames. This is very probably what net-predict's 2–80 B a frame is too
  (it warms for only 60 frames, and per OS); I left its budget as it is.
- `UdpTransport` now counts: `PayloadBytesSent` (what the game handed it) and LiteNetLib's statistics
  (`WireBytesSent`, `WirePacketsSent`, `WireBytesReceived`: its headers, acks and pings included; not UDP/IP's 28 B).

Bytes a second (Linux, loopback; the same on every run to 0.1 KiB/s):

| | sends (payload) | sends (on the wire) | packets/s | with UDP/IPv4 headers | receives |
|---|---|---|---|---|---|
| host | 13.8 KiB/s | 14.6 KiB/s | 187 | 19.7 KiB/s (~160 kbit/s) | 4.7 KiB/s |
| each player | 1.5 KiB/s | 1.6 KiB/s | 34 | 2.5 KiB/s (~20 kbit/s) | 4.9 KiB/s |

So a moving player costs ~1.5 KiB/s up, and the host sends each player ~4.6 KiB/s (the three others' poses). It is
nearly all poses: a pose is 50 B (message 1, net ID 8, mover 4, kind 1, time 8, position 12, rotation 16) at 30 a
second. A player's upload grows by nothing with more players; the host's grows with the square of them (n·(n−1)
poses), which at 4 players is ~160 kbit/s up, well inside any home connection, and Steam relays the same bytes.

Not done, if it is ever needed (it isn't for 4 players): a pose could be ~20 B (net ID and mover as varints, the time
as a float since the clock's start or a tick, rotation as smallest-three in 4 B), and the host could put every pose
for one player into one packet a frame (LiteNetLib already merges some: 62 packets a second per player for 90 poses).

### Hard locks on binary files through Git LFS (19 Dec)

`file lock PATH` and `file unlock PATH` in a session. `kernel/Kettle.Kernel/SessionLocks.cs` holds the git side;
SessionServer and SessionClient share the locks.
- **Locking:** the person's client runs `git lfs lock` in its own copy, so the lock is held on the LFS server under
  that person's git credentials. Outside the session, too, LFS refuses others' pushes of that file. Then the session
  shares it (`FileLocks` on the server and on every client), and the server refuses others' file commands on that
  path: move, delete, label, or a create over it.
- **Who may lock:** only files Git LFS tracks lock (binary assets; text files merge). Viewers don't lock.
- **Unlocking:** the holder unlocks. The owner can clear someone else's lock from the session, but not from LFS
  (that's `git lfs unlock --force` with their own rights).
- **Leaving:** locks stay when their holder leaves, because they live in Git LFS.
- **Check `live-sessions-lfs-locks`:** the real `git lfs` against a small in-check LFS locking server, which tells
  people apart by a header their git sends.
  - ada's lock lands on the server and in the session.
  - bo's move of the file and his own lock are refused, both by the session and by LFS itself.
  - A scene doesn't lock.
  - Once unlocked, bo's move goes through.
  - The check skips with "not yet here" when git-lfs isn't installed.

### 8c's "Not yet", as it stands (19 Dec)

- ~~File commands in a session~~: done (live-sessions-files).
- ~~`checkpoint`/`back`/`revert` in a session~~: done (live-sessions-files).
- ~~A limit on wrong invites~~: done (live-sessions-limit, below).
- ~~Hard locks through LFS (`git lfs lock`) for binary files~~: done (live-sessions-lfs-locks, below).
- The panels (who's here, their selections and cameras in the view, following someone): the editor lane's
  milestone 11.

### Wrong invites wait, per address (19 Dec)

`kettle serve` (SessionServer) counts wrong invites from each address. The first 3 in a row are refused as usual.
After that the address must wait before it may try again: 1 s, then twice as long after each further wrong
invite, up to 5 minutes. While it waits, even a good invite from that address is turned away, at once and without
reading it. Other addresses aren't held up. A good invite clears the address's count. Each refusal is logged with
its address and count, and so is the wait when one starts.
- This applies to secure sessions only; plain loopback sessions have no invites.
- The TCP and TLS wires now report the other end's address (`IRemoteWire`). The limits are settable:
  `FreeTries`, `FirstWaitMs`, `MaxWaitMs`.
- Check `live-sessions-limit`: an injected clock, two addresses, the wait doubling, the 5-minute cap and a clean
  slate after a good invite.

### Milestone 12b's bar with the built player: join Meadow by room code (19 Dec)

Check `net-meadow-room` (slow).
- The built player hosts Meadow and prints its room code. A second built player joins with `--room CODE`.
- Each walks, and each sees the other's hero exactly where it stopped: the host's 2 m left, the joiner's 4 m right.
- The joiner leaves cleanly: exit code 0, the host logs where its hero was, and nobody reports the host gone.
- A picture from each side, both showing the two heroes in the same places:
  [host](../docs/status/net/meadow-host.png), [joiner](../docs/status/net/meadow-joiner.png).
- Outside this lane: `hosts/Player/Program.cs` now takes `--shot` at the last of `--frames`, before a host waits
  alone with `--until-alone`. Before, the host's picture came after its players had left.

### Unity's network clock: ServerTime and NetworkConfig (19 Dec)

The last two Bards compile errors outside render: MusicClock's `NetworkManager.ServerTime.Time` and
PlayerController's `NetworkManager.NetworkConfig.TickRate`. Both are in `NetworkManager.cs`.
- `NetworkTime`, Unity's struct: `Time`, `TimeAsFloat`, `Tick`, `TickOffset`, `FixedTime`, `FixedTimeAsFloat`,
  `FixedDeltaTime` and `TickRate`, plus adding seconds.
- `NetworkConfig.TickRate`: Unity's default is 30. It only counts the clock's ticks; Kettle sends poses at each
  NetworkTransform's own rate.
- `ServerTime` is the host's game clock:
  - on the host, its own;
  - on a player, an estimate. The host sends its clock once a second and when the player joins. Each reading,
    plus half the round trip, eases the player's offset, or replaces it when it's more than 0.25 s off.
  - offline, this machine's game time.
- `LocalTime` is the player's server time plus a round trip. On the host it equals server time.
- Wire key `kettle-net-5` (new message: Clock).
- Check `netcode-time`: the host runs 3 s ahead of the player, over a 100 ms round trip. The player reads the
  host's clock to within about 25 ms, and its clock doesn't run back.

### Room codes for the menu, any connection (19 Dec)

The engine session's Bards `SessionController` (games/Bards/replacements/Network) already makes LAN rooms with codes
from the menu. It encodes and decodes LAN codes itself, so a Steam room (whose code comes from its lobby, a moment after
hosting starts) wouldn't show or join. `NetworkManager` now has one way for both (Kettle's additions, beside
`Address`/`Port`/`Transport`):
- `RoomCode`: the code to show. A host's is known at once on a LAN; through Steam it turns non-null when the lobby
  opens. A player's is the code it joined. Null offline.
- `JoinRoom(code)`: through `Transport` when one is set (Steam finds the lobby by code), else a LAN code or a typed
  `a.b.c.d[:port]`. Spaces, dashes and lower case are fine. False, with `DisconnectReason`, for a bad code.
- Check `netcode-rooms`: a LAN room joined by a typed address, a bad code refused, and a Steam room (loopback Steam)
  joined by a loosely typed code.
- Suggested to the engine session: `SessionController` can use these two calls (and read `RoomCode` until it's set)
  so the same menu works when `Transport` is Steam.

### Predicted movement for host-moved objects (19 Dec)

`modules/Net/Kettle.Net/Prediction.cs`: `PredictedMovement<TInput>`, a NetworkBehaviour for an object whose
`NetworkTransform` the host moves (`ownerAuthority: false`). A game overrides `ReadInput()` (the owner's input for a
step) and `Simulate(in input, dt)` (one fixed step; it may use only the input, the transform, `Velocity` and `dt`).
- **The owner** runs each input at once, keeps the last 64, and sends each input to the host together with the 4
  before it (`inputRedundancy`), unreliably.
- **The host** runs the owner's inputs in step order, one per fixed step, or up to 3 when more than 4 are waiting.
  It sends the result back to the owner with the step it reached; its `NetworkTransform` sends the poses on to
  everyone as before. An input that is lost for good (3 later ones are already in) is replaced by the one before it.
- **Reconciling:** if the host's result for a step differs from what the owner predicted (by more than `tolerance`,
  1 mm), the owner takes the host's state and runs its later inputs again on top. `Corrections` counts these. The
  host's poses don't move the owner's copy; other players interpolate them as usual.
- The host's own object, and every object offline, just runs its input each step.
- Nothing allocates per step. Wire key `kettle-net-4` (new messages Input and State).
- **Check `net-predict`:** a host and two players, over a 100 ms round trip with 5% loss and jitter.
  - The owner moves on its first frame, while the host's copy hasn't heard yet.
  - A run, a jump and a turn: everyone ends within 0.1 mm of the owner, with no corrections (redundancy covered
    every loss).
  - A shove only the host applies is corrected on the owner.
  - The host's own runner moves at once and the players see it.
  - Under 64 B a frame for three machines.
  - One-off runs (not in the check): at 40% loss, still 0 inputs lost for good. With no redundancy at 30% loss, 27
    inputs were lost for good, 2 corrections were needed, and everyone still converged.
- `Simulation.cs` keeps its own buffers for held packets. With many packets in flight, the shared pool's per-thread
  cache overflowed and allocated.
- **Not yet:** smoothing a correction (the owner jumps to the corrected place, which is the right place); other
  objects in the owner's predicted world (it predicts only its own); physics bodies (`Simulate` moves the transform
  itself). Bards moves its heroes owner-side (`ClientNetworkTransform`), so it doesn't need this today.

### File commands, checkpoints, back and revert in a live session (19 Dec)

8c's other "not yet". `kernel/Kettle.Kernel/SessionServer.cs` and `SessionClient.cs`; check `live-sessions-files`
(no screen, in memory).
- **File commands** (`file create/move/rename/duplicate/delete/label`) go through the shared order like any edit. The
  server and every copy change their disk and save the index right after, as a kernel does alone. Viewers can't; an
  agent only inside its folders (both the old and the new path of a move). Undo takes them back per person.
- A file command **waits for its place** before it touches your disk (an ordinary edit shows at once). So a second file
  command on a file whose first is still on its way is refused here ("no file …"); wait for the first to come back.
  Two people making one path at once: the first in the order wins, the other is refused.
- **A late joiner** (one who gets the snapshot, not the missed ops) gets every file the session's file commands
  touched as the server has it now: made, moved, rewritten, relabelled or deleted on their copy, with the same IDs.
  Someone reconnecting gets the ops they missed, file commands included.
- **`checkpoint NAME`** is shared: a name for a place in the order, known to everyone (`SessionClient.Checkpoints`,
  and in the welcome). Setting a name again moves it.
- **`back NAME`** takes back *your* edits since the checkpoint, as one op; one `redo` puts them all back. Like undo,
  it never takes back someone else's edit and is refused when someone else changed the same thing since.
- **`revert #N`** (N is the op's number in the shared order) takes back one earlier op and keeps the later ones, as a
  new op that `undo` takes back. Your own ops, or anyone's for the owner; refused when a later op changed the same
  thing.
- Outside this lane's files: `kernel/Kettle.Kernel/module.json` lists the new check.

### Job 4: Bards' Netcode API (19 Dec)

Unity Netcode's names and meanings in `modules/Net/Kettle.Net`, enough for what Bards uses. A Unity-style script
goes through the converter and runs on a host and two players over UDP in one process. There is one no-screen check
per part, all on loopback:

| Part | Kettle | Check |
|---|---|---|
| `NetworkManager.Singleton`, `IsHost/IsServer/IsClient/IsListening/IsConnectedClient`, `LocalClientId`, `ConnectedClientsIds` (on players too), `ConnectedClients`, `OnClientConnectedCallback/OnClientDisconnectCallback`, `OnServerStarted/OnClientStarted/…Stopped`, `SpawnManager` (`SpawnedObjects`, `GetPlayerNetworkObject`, `GetLocalPlayerObject`), `StartHost/StartClient/Shutdown/DisconnectClient` | `NetworkManager.cs`: one per runtime, over `NetworkSession` (`session.Manager`); `Singleton` is `Runtime.Current`'s | `netcode-manager` |
| `NetworkObject`: `NetworkObjectId`, `OwnerClientId` (ulong), `IsPlayerObject`, `IsOwnedByServer`, `IsSceneObject`, `Spawn`, `SpawnWithOwnership`, `SpawnAsPlayerObject`, `Despawn`, `ChangeOwnership`, `RemoveOwnership`, `DontDestroyWithOwner`; an Instantiated copy waits for Spawn; behaviours on child objects count | `Components.cs` | `netcode-manager`, `netcode-transform` |
| `NetworkBehaviour`: `OwnerClientId` (now ulong), `NetworkManager`, `IsOwnedByServer`, `OnGainedOwnership/OnLostOwnership/OnOwnershipChanged` | `Components.cs` | `netcode-transform` |
| `[Rpc(SendTo.X, Delivery = RpcDelivery.Unreliable, RequireOwnership = …)]`, `RpcParams` (`Receive.SenderClientId`, `Send.Target`), `RpcTarget` (fixed kinds); every `SendTo` but per-client lists | `Rpc.cs`, and the converter's `NetcodeRpcs.cs` | `netcode-rpc` |
| `NetworkList<T>`, `NetworkListEvent<T>` (Add, Insert, Remove, RemoveAt, Value, Clear), host- or owner-written | `NetworkList.cs` | `netcode-list` |
| `INetworkSerializable`, `BufferSerializer<T>`, `IReaderWriter`, `SerializeValue` (unmanaged values, strings, arrays, nested serializables) | `Serialization.cs` | `netcode-serialize` |
| `NetworkTransform` subclassable: a game's `ClientNetworkTransform` (`OnIsServerAuthoritative() => false`); `AuthorityMode`, `Interpolate`, `CanCommitToTransform`, `Teleport` | `Components.cs` | `netcode-transform` |
| `NetworkSceneManager.LoadScene` (host), `OnSceneEvent` with `SceneEventType` (Load, LoadComplete, LoadEventCompleted with `ClientsThatCompleted`, Synchronize, SynchronizeComplete), a late joiner loading the host's scene first | `NetworkManager.cs`, `NetworkSession.cs` | `netcode-scenes` |

**How [Rpc] works without Unity's IL post-processor.** After its other rewrites, the converter gives each `[Rpc]`
method a first line and its class a receiver:

```csharp
[Rpc(SendTo.Server)]
void RingRpc(int times, RpcParams rpcParams = default)
{
    if (!__RpcSend(__RpcBegin(nameof(RingRpc))?.Arg(times), ref rpcParams)) return;
    ...
}
static void __Rpc_RingRpc(global::Kettle.Net.NetworkBehaviour __self, global::Kettle.Net.NetReader __args, ulong __sender)
{
    global::Kettle.Net.RpcArgs.Arg(__args, out int times);
    ((Bell)__self).RingRpc(times, new global::Kettle.Net.RpcParams { Receive = new global::Kettle.Net.RpcReceiveParams { SenderClientId = __sender } });
}
```

The call goes to its targets, and a player's call goes by way of the host. The host checks `RequireOwnership` and
puts the real sender in. The body runs on the caller at once only when the caller is a target. Calls are found by the
hash of the method's name. Bards' 4 `SendTo.NotMe` calls need nothing special: NotMe means "everyone but the caller",
as in Unity. One RPC a frame costs 5 B a frame.

**The join, Unity's way.** Hello, then Welcome, which names the host's scene. The player loads that scene if it isn't
there, then sends Ready. The host sends the room (objects, poses, variables), then Synced with the client list. Then
OnClientConnectedCallback runs on both sides, and SynchronizeComplete. A player loading a scene holds what arrives
meanwhile and handles it once the scene is there. The wire key is now `kettle-net-3`.

**Changed meanings, for Kettle's own games.** `NetworkBehaviour.OwnerClientId` is a `ulong` now (Unity's type). The
Kettle-style `NetworkObject.ownerClientId` (int) and `netId` are unchanged. `WaitJoined` also waits for the room to
arrive (`Synced`).

**Outside this lane's folders** (named in the commit):
- `modules/Unity/Kettle.Unity.Import`: `NetcodeRpcs.cs` (new) and its call at the end of `ScriptRewriter.Rewrite`.
- A using rule `Unity.Netcode.Components` → `Kettle.Net` (rewrite-rules.json).
- Netcode's NetworkObject and NetworkTransform package components map to Kettle's (UnityConverterUi.cs). No
  check covers this yet: `bards-convert` will, when it runs where Bards is.

### Bards multiplayer end to end: two built players by room code (19 Dec)

`net-bards-room` (slow; skips without bards-convert's output, so CI skips it) builds the converted Bards for this
desktop and plays it as two people would: one copy presses **Host Game** in Bards' own menu, the other presses **Join
Game**, types the host's code as it's read out ("000 00V") and presses **Join**. Both end in the Overworld with both
bards; each logs `in scene Overworld`, the joiner sees `NetworkPlayer of player 0` and `of player 1`, the host sees it
leave. No script throws on either side. Pictures: `docs/status/net/bards-host.png`, `bards-joiner.png`. 72 s here,
build included.

What it took:
- **Prefab copies the network makes kept the prefab's IDs in their references.** `LiveScene.SpawnPrefab` passed every
  object and component ID through the network's ID mix but copied field values as they were, so a reference to the
  prefab's own child (Bards' `PlayerController._collider` → its body's collider; `NetworkOwnershipContext.local`)
  named an ID nothing had. On a joiner its own controller threw every frame and was switched off. References to the
  prefab's own objects now follow the copy (runtime, the engine's file); `net-messages` checks each copy's pawn names
  its own body (it failed before the fix).
- **Room codes fit Bards' Join field** (6 characters): 10.x and 172.16–31.x addresses are now 6 characters like
  192.168.x.y (a 2-bit range and 24 bits of address), and so is 127.x (this machine). `KETTLE_ROOM_ADDRESS` names the
  address codes carry (a forwarded port's, or 127.0.0.1 for players on one machine: the check's, since cloud machines
  and CI runners have other addresses). Old codes decode as before. `netcode-rooms` checks every range round-trips.
- **The player, for scripted runs** (engine's `hosts/Player`): `--click` more than once; `--type "TEXT@frame"` types into
  the focused text field through its validation (`TMP_InputField.TypeInFocused`, GameUI); `--after-players N` counts
  `--frames` from when N others are in (a game hosting from its own menu); `--shot-only` plays every frame but draws
  only the picture (a software GPU takes ~0.6 s to draw the Overworld); `in scene <name>` logged at the end.
- `NetworkSession.Host` logs `net: room open on port P, code C` (any game's own hosting, not only `--host`).
- **Network variables are found whether or not a script's Awake calls `base.Awake()`.** Kettle found them in
  `NetworkBehaviour.Awake`; Bards' `PlayerOutfitSync` overrides Awake without calling it (Unity never needs it), so its
  owner-written outfit was never sent and each machine drew both bards in its own colours. They're now found as the
  object goes on the network (after every Awake, before `OnNetworkSpawn`, where Bards writes its outfit), or at
  first use; one still null then is logged and skipped rather than made with a constructor the ahead-of-time player
  may not have (a `NetworkList` did that, and switched the whole player object off). `net-messages` covers both (its
  Scorer's Awake no longer calls base, writes a 116-byte outfit as it spawns, makes a `NetworkList` in Awake), and
  `net-bards-room` gives each player its own palette and checks the joiner sees the host's.

Seen, not fixed yet (Bards' sync on Kettle; next):
- ~~The other player's bard looks doubled on both sides.~~ Solved (20 Dec): it wasn't the network and it wasn't the
  flock (that guess was wrong). Before the render lane's 4113f4a ("cameras keep their culling mask"), Bards' Instrument
  Overlay camera (fov 60, clear Nothing, meant to draw only layer 8) drew the whole scene again over the main camera
  (fov 50). So everything off-centre showed a second time, shrunk about 0.81× toward the screen's centre: the other
  bard, and the "hovering" second horse. Your own bard is near the centre, so its two copies overlapped. The two red
  heads in the old picture sit at 0.78× of each other's distance from the centre. Pictures from the current code have
  one of each (docs/status/net/bards-*.png). A close `--look` shot of the remote bard showed one rig too. `--dump` now
  records each object's layer and active flag, and the player logs the other loaded scenes (DontDestroyOnLoad) before
  its shot.
- The built player ignores SIGTERM while drawing on llvmpipe (`timeout` doesn't stop it; the checks kill with SIGKILL).

## Questions

- **Unlocking a file with uncommitted changes.** Git LFS won't unlock one unless forced. In a session the
  changes have already gone to everyone through the session, so the holder's unlock forces it (only ever for their
  own lock). The alternative is to make people commit before unlocking. That's safer for a lone LFS user, but in a
  session it would leave locks stuck.

- **`back` in a session takes back only your own edits.** A whole-room "back to the checkpoint for everyone" would
  undo other people's work without asking. If it's wanted, it should be the owner's, with everyone told first.

- **Spawned objects and a Single network scene load.** NGO moves spawned objects (`destroyWithScene: false`, players
  among them) into the next scene. In Kettle they go with the scene. Bards' way (spawn the heroes on
  LoadEventCompleted, or on connect) works; carrying objects across a load waits for Kettle to move an object between
  scenes.
- **An RPC without a session** runs its body where this machine would be a target. Offline, this machine is the host,
  the owner and everyone, so Server/Owner/Everyone run and NotMe doesn't. Unity logs and does nothing. I chose this
  for a single-player Bards that never hosts. If Bards always hosts, even alone, it makes no difference.
- **Not yet:** `RpcTarget.Single/Group` (per-client target lists), `DeferLocal` (runs at once), overloaded RPCs (only
  the first of a name is networked), `NetworkVariable<T>` of a managed `T` (unmanaged only, as before), `StartServer`
  without a player (it hosts), NetworkManager's own scene component (Kettle's manager is the session's; the converter
  still reports Unity's as left behind).
- **NetworkManager's address and port.** Unity sets these on UnityTransport (`SetConnectionData`). Kettle has
  `NetworkManager.Address`/`Port`/`Transport` (a factory: Steam or UDP), or the session's `Host`/`Join`. The engine
  session's bootstrap rewrite picks one.

## live-sessions-lfs-locks on Windows: "bo's move is refused: " (20 Dec)

Windows CI (next 2fbefd3) failed with an empty reason. Bo had no messages at all. The check sets up git and LFS for
three people with nobody pumping the session, which takes about 20 s on Windows. The server lets a silent person go
after 20 s (`SilenceMs`). It dropped bo in the same pump that delivered ada's lock, so bo still saw the lock. But a
check's in-memory client has no `Redial`, and a client that couldn't dial again never said its link had dropped. So
bo's move went into a closed link: no refusal, no word. With a 500 ms silence, Linux fails the same way.

- `SessionClient`: a link that drops with no way to dial again now ends the client and says so ("the link to the
  session dropped (and this copy can't dial it again)"), rather than taking edits silently.
- The check settles the session between each person's git setup, and allows 2 min of silence for its slow git. It
  now expects everyone still in the session before the locking starts.

## net-meadow-4 under load: a slow third player, and jumps nobody heard (20 Dec)

It failed once in the engine lane's loaded suite ("player 1 saw players 2 and 3 where they stopped"). I couldn't
reproduce it by loading the CPU: the built players stay at pace. Starting the third player late, as a busy machine
does, showed two faults:

- **The test's timing.** Player 1 left after 1.5 s with nothing moving, so a quiet spell before a late player got
  going could end it early. The player now has `--wait-for FILE`: it keeps playing until FILE exists. The check makes
  the file once players 2 and 3 have played their input, and only then does player 1 count its quiet. The others
  wait 6 s, not 4.
- **An engine bug: variables written by an RPC before the host's first frame weren't sent.** A host waiting for
  players (`--players 3`, a lobby) only polls, so a player object that has just come on has had no spawn callbacks.
  Its variables hadn't been looked up, so they didn't know their behaviour. Player 2's jump RPCs set the host's count,
  but the write was never marked to send: no one heard player 2 jump, not even player 2. Player 1's jumps were heard
  only because its hero's variables happened to have been looked up already. Now an RPC handler looks up its
  behaviour's variables before it runs.

net-meadow-room failed once on a Mac runner the same way: the joiner had played its 240 frames, and left, before
the host walked. The host starts its frames only once the joiner is in, and was busy starting its GPU, so the joiner
received 185 B in all. The joiner now gets `--wait-for`, released once the host logs its frames done, then
`--until-still 1`. It passes with the host walking 5 s late (frames 300–330), which the old timing can't.

net-meadow-4 now always starts the third player 3 s late. Old engine: "player a heard player 2's 2 jump(s)" fails.
Now it passes 3 of 3, taking about 14 s instead of 9. An in-process version didn't catch it: there a later join sends
the values again, which the built players' sequence doesn't. So the check stays with the built players.

## net-lossy's 8.29 m/s: playback snapping on after a rest (20 Dec)

next 95808f8 failed on Linux: a follower ran at twice walking speed for a moment (a 0.125 m step in a 16 ms frame).
`SimulatedTransport.DropPattern` (new) loses chosen unreliable sends, so the case can be forced. Losing the second
pose on the move as well as the first gave 17 m/s. Losing the first, second and fourth gave 21 m/s. There were three
faults in playing back a set-off from rest:

- While at rest, playback waits at the rest pose's time. A walker that sets off half a second later (its clock) left
  playback 0.4 s behind. Playback then snapped forward to catch up. If set-off had meanwhile been retimed earlier, it
  landed part way along the path: a 0.33 m jump. Now the first pose on the move skips playback over the idle time, up
  to the hold point. It stood still all that time, so nothing shows.
- Set-off is guessed at one send interval before the first pose on the move until the next pose gives the speed.
  With poses lost, the guess is too late, so the guessed glide is too fast. Now playback waits at the hold point
  until the next pose arrives.
- When the next pose moves set-off earlier than where playback already is, the copy stays where it is. Playback is
  retimed rather than jumping on, and it catches up at the usual pace.

One catch, found by the full suite (netcode-transform, intermittently): a single step and a stop. If its one moving
pose is lost, the stop itself sets off from rest, and nothing comes after it to give the speed. Waiting at the hold
left the copy there for good. A stop no longer waits: it glides there at the guess. net-lossy forces this too.

net-lossy now forces three of these patterns every run (walkers 1–3: lose the first two poses; the first and third;
the first, second, third and fifth). Old playback: 17 m/s. Now: at most 5.3 m/s, 0.080 m a frame, also with the CPU
squeezed. The limit stays as it was.

## A ridden horse swayed on the host (20 Dec)

Riding straight, the rider's own view of the horse kept x within 0.01 m; the host's swung 0.5 m from side to side.
The host's copy of the rider's `Player View` keeps its dynamic Rigidbody. Bards has no NetworkRigidbody, and Unity
doesn't make it kinematic either. Each physics step pushed it out of the horse's colliders and pulled it down. Its
NetworkTransform put it back only in LateUpdate (order 0). But `Horse.LateUpdate` (−90) places a ridden horse under
the rider's copy before that, so it read the pushed pose: 159.07–160.18 for a rider at 159.52.

Unity's NetworkTransform applies a follower's pose in Update. Kettle's now does too, after the physics step and
before every LateUpdate. The host's horse now holds 159.52–159.55 along the whole ride. `net-follower-physics`
(new): another player's copy with a dynamic body sits half inside a collider, and a script reads it in LateUpdate at
−90. Standing, then after riding on, it is 0.00 mm off. With the old LateUpdate placement it is 0.217 m off.

## macOS: 152 B in the transport poll (20 Dec)

engine-apple at next 2f93822 failed net-predict: "transport poll 152 B". LiteNetLib (2.1.5) keeps each peer's
unreliable packets in two arrays, swapped as it sends. They start at 8 and double on the sending thread (ours)
whenever more wait than they hold. 152 B is a 16-slot array: the first doubling. On a slow machine (the Mac's frames
reach 140 ms), or with SimulatedTransport letting a backlog of held sends go in one poll, more than 8 wait for one
peer between LiteNetLib's sends.

`UdpTransport` now makes both arrays 256 (`UnreliableUpFront`) when a peer connects. It does this under LiteNetLib's
own lock, through its internal fields (no public way), as the packet and event pools are already filled up front. A
`DynamicDependency` keeps the fields in the ahead-of-time player; the built players' logs show no warning.
`net-burst` (new) sends 100 unreliable messages to one player in a frame, five times. Without the change it
allocates 2016 B every run (the doublings 16 + 32 + 64 + 128); with it, 0.

## live-sessions-tls: "Oak readable on the wire", once (20 Dec)

Linux at next b272f88 failed once: the relay found "Oak" in the bytes between the clients and `kettle serve`. Nothing
goes out before TLS:
- `SessionDial.Connect` with a token, and `SessionListener` with a certificate, both finish the TLS handshake before a
  `StreamWire` exists. Every client in the check dials with a token, its redials too.
- The plain-TCP probe goes straight to the server, not through the relay.
- The handshake's only clear text is the certificate's "CN=kettle serve", and only under TLS 1.2.

It was chance. The relay sees about 26 KB of ciphertext, and any given 3 bytes turn up in that about one run in 700:
0.12% of 20,000 random 26 KB buffers hold "Oak". The longer strings in the same test ("FF0000", "localPosition") have
never matched.

The check now looks only for strings of 7 bytes or more, each of which is in the plain messages (an op's label
reads "set World/Oak.Shape.color #FF0000"): "World/Oak", "#FF0000", "\"hello\"", "localPosition" and the invite's
secret. A chance match is then about 1 in 10¹² per run. It also keeps each direction of each link apart, so a match
can't span two unrelated chunks.

On c2e5d3a's Linux CI the whole check run then crashed (exit 134) right after live-sessions-presence: "Stream was not
readable" in `TcpWire.Read`. That was a real bug, in the kernel's file. A TcpWire made its `StreamReader` on its
reading thread, so a wire disposed at once could hand that thread a closed stream, and the throw on a background
thread ended the process. live-sessions-tls's plain probe could do just that. The reader is now made in the
constructor, and the thread also ends quietly on ArgumentException and InvalidOperationException. live-sessions-tls
now opens and closes 200 plain wires at once: without the fix it ended the process in 3 runs of 3; with it, it passes.
(StreamWire, the TLS one, reads its stream directly and already caught a disposed one.)

## NetworkManager.Singleton is null without a NetworkManager (20 Dec)

Playing Bards' Overworld directly (the editor's Play, no menu) gave no player. Kettle's `NetworkManager.Singleton` was
the session's manager whenever the net module was there, so Bards' `OfflinePlayerSpawner` ("a NetworkManager exists:
the session spawns players") stood down. In Unity, Singleton is null until a NetworkManager in a loaded scene wakes,
and null again once it's destroyed. Kettle now matches:
- `NetworkManagerBehaviour` is Unity Netcode's NetworkManager as a scene's component. The converter maps
  `Unity.Netcode.NetworkManager` to it (it used to drop it as "no Kettle counterpart"). Its settings aren't read:
  the session's are used.
- The first one to wake claims Singleton, and destroying it gives it up. Another copy (the menu's, when the menu
  loads again) stays inert, as in Unity.
- A session started through Kettle's own `NetworkSession.Host`/`Join` counts as a manager while it runs. So Kettle's
  own games (Meadow), which have no scene manager, keep their Singleton.
- `bards-overworld-alone` (slow; skips without bards-convert's output) opens the converted Overworld by itself. It
  checks that Singleton is null and that one player stands at the start. It then loads the converted menu (its
  manager is the Singleton) and destroys that manager (null again). Without the fix it fails on the first check.
  bards-play and net-bards-room pass with the new conversion.

## Smaller poses, and fewer from far off (20 Dec)

The Coordinator asked for under 5 KB/s per joiner with Bards' 18 creatures, with net-audit kept at 0 B. Two changes
(wire version kettle-net-6):

**Smaller poses.** A moving pose is now 31 bytes; it was 51. A rest or teleport pose is 43.
- netId: 8 bytes.
- One byte holds the kind (2 bits) and the transform's index (6 bits, so 64 a network object).
- The mover is a varint.
- The mover's time is 4 bytes, in tenths of a millisecond. It wraps after 119 hours.
- The position is 12 bytes.
- A moving pose's rotation is 4 bytes, smallest-three. It is at most 0.19° off; net-interest checks 2000 random
  rotations.
- A rest or teleport keeps the whole quaternion, so a stop still lands exactly.
- netId stays 8 bytes: a scene object's ID is its 64-bit entity ID, so a varint wouldn't shrink it. Session-local
  handles could save about 6 more bytes a pose.

**Interest (host side).** `NetworkSession.NearDistance` = 50, `FarDistance` = 200 and `FarRate` = 5 decide how often
each other player gets a moving pose. The distance is from that player's own player object (its first networked
transform: Bards' `Player View`).
- Within 50 m: every pose.
- From 50 to 200 m: 5 a second.
- Beyond 200 m: none.
- Rests and teleports still go to everyone. So a creature that stops out of range is right when you come near, and
  one that moved meanwhile jumps there (teleportDistance) while you're still far off.
- `FarDistance = 0` turns interest off.
- Why 50 m: Bards' crow and boar calls are heard out to 40–45 m (`cawMaxDistance`, `callMaxDistance`).
- Every creature in the Overworld is 160 m or more from the start.
- At 5 Hz the follower still glides, with no stalls: its catch-up rule keeps it just behind the newest pose. I tried
  a playback delay that grows with the gap between poses, but it made no difference, so it isn't in.
- The per-player send times are a small array on each NetworkTransform, grown when a player first appears; nothing is
  allocated a frame.

`net-interest` (new): a host walks a creature round a circle 20 m, 120 m and 400 m from a player's walker.
- Bytes reaching the player: 936 B/s near, 171 B/s far, 6 B/s out of range (the clock).
- The far copy glides: the biggest step is 0.080 m against 0.067 m a frame, and it never stands still.
- It stops exactly out of range, and is where the host put it when it comes back near.
- With interest off it fails ("far: 936 B/s against 936 near").

net-audit (four players walking near each other, so interest doesn't apply; smaller poses only), payload a second:

| | before | now |
|---|---|---|
| host sends | 13.8 KiB/s | 8.7 KiB/s |
| each player sends | 1.5 KiB/s | 0.9 KiB/s |
| each player receives | 4.9 KiB/s | 3.2 KiB/s |

Bards, two built players (payload a second, after the joiner is in):

| Joiner | Joiner down, before | Joiner down, now | Joiner up |
|---|---|---|---|
| standing at the start | 15–20 KB/s | 0.4–0.9 KB/s | 0 |
| riding with the caravan hitched | 15–20 KB/s | 2.4–2.7 KB/s | 0.7–1.2 KB/s |
| standing among the Knell crows | — | 1.4–1.9 KB/s | 0 |
| the whole 18 s caravan run | 264 KB | 37 KB | 17 KB |

Pictures (current code): `docs/status/net/bards-caravan-host.png`, `bards-caravan-joiner.png` (the same run as
before, the same result) and `bards-crow-joiner.png` (beside a Knell crow).

## Bards' shared systems with two built players (20 Dec)

Two built players on one machine (host by Bards' menu, join by room code), each driven only through Bards' own input:
held keys, mouse buttons and mouse movement. The harness also stands the player beside a named object. Each run
logs bytes sent and received. Pictures from both sides are in `docs/status/net/`.

| What | Result | Pictures |
|---|---|---|
| Horse: the joiner gets on and rides (W, Shift for faster) | Works after two fixes (below). The host sees horse and rider on the same path about 1 s later. | `bards-ride-*.png` |
| Caravan: E at the coupler, E at the horse's hitch, E to mount, ride | Works. The joiner gets "Username hitched the caravan."; the host sees the horse pull it away. | `bards-caravan-*.png` |
| Day/night | Same hour on both. At the same wall-clock time the joiner's clock is 12 ms behind the host's (0.0002 game hours). No jump on joining. | — |
| Songs: hold the voice button (right mouse) and move the mouse round the wheel | Works both ways. Each note arrives 4–8 ms after it's played (same machine). The singer's pose shows on both sides. | `bards-song-*.png` |
| Names | Sync both ways (the remote copy is empty, then the owner's name). Both are "Username": Bards' name when there's no Steam. | — |
| Journal | Syncs both ways. Each side gets the other's "arrived in Swell" line as backlog when it joins. | — |

Ranked by how much each matters:
1. **Fixed: other players never moved.** Kettle synced only a NetworkTransform on the network object's root. Bards
   keeps the player's ClientNetworkTransform on a child (`Shared/Player View`), and the crows and boars keep theirs on
   children too. So each side saw the other's body stand where it spawned. A body left standing beside the host's
   bard made the host's bard "land" on the horse and ride it away. Every NetworkTransform under a network object is
   now synced, and each pose carries its index (1 byte). `net-messages` checks a child transform moves for the host
   while the root stays (it failed before).
2. **Fixed: a body made dynamic at runtime stayed kinematic** (physics, the engine's file). The joiner's horse is
   kinematic until its rider's machine simulates it. Kettle's physics noticed a layer change but not an `isKinematic`
   change, so the horse never moved for its rider. A change of `isKinematic` or FreezeAll now rebuilds the body.
   There is a new check, `physics-kinematic-switch` (it failed before).
3. **Bandwidth (since cut to 0.4–2.7 KB/s: "Smaller poses, and fewer from far off" above): the host sent each joiner
   about 15–20 KB/s from the moment they arrived, riding or standing.** Most
   of it is the 18 crows and boars, now synced for the first time: 30 poses a second each, about 51 bytes a pose.
   The rider sends 1.2–1.8 KB/s (riding with the caravan: about 18 s, 20 KB up, 264 KB down). The host's upload grows
   with each joiner (about 60 KB/s for four). Next: smaller poses (float32 position, smallest-three rotation, a short
   time field: about 20 bytes), and a lower rate for creatures far from everyone.
4. ~~The host's view of the ridden horse sways up to ~0.3 m sideways along the path.~~ Fixed (20 Dec): see "A
   ridden horse swayed on the host" above.
5. The note wheel wasn't drawn in the singer's picture: only the slot bar shows, though the notes play. It's meant
   to be Bards' Instrument Overlay camera drawing layer 8. That's for the render lane to look at (the culling-mask fix
   4113f4a is close).
6. Without Steam every player is "Username", so names and journal lines can't tell two players apart. That's Bards'
   default, not the network; it's for Bards to decide.

The player, for scripted runs (hosts/Player, the engine's file):
- `--hold KEY@a-b` can be given more than once. KEY can be a letter, a digit, space, shift, tab, ctrl, mouse1 or
  mouse2.
- `--aim "dx,dy@a-b"` moves the mouse that many pixels each frame. The platform Mouse gains `Hold` and `Move` for
  this.
- `--stand "Name:axis:m@f"` stands the player beside an object.
- `--place "Name+dx,dy,dz@f"` puts the player at an offset from an object.
- `--watch Name` logs where every object with that name is.
- `--net-stats N` logs bytes sent and received every N frames, from `NetworkSession.BytesSent` and `BytesReceived`.
- `--dump-shot file` writes the scene's state at the shot.

## Followers set off from rest without a jump (19 Dec)

net-lossy began failing on CI about one run in four (a 0.17 m step in one frame, "biggest step 0.170 m"). This was a
real snap in NetworkTransform's follower playback, not a slow runner. A stopped mover sends one rest pose (reliably)
and then nothing. When it moved again, the follower had only the rest pose (say t=0.97) and then the first moving
pose (t=1.63). Its playback had waited at the rest pose, so it was 0.5 s "behind", took the stall rule and jumped to
newest − delay. That lands 85% of the way along the first segment. It was intermittent because it depended on
timing and on the first moving pose being lost.

The fix is in `NetworkTransform.Receive`. Rest poses now pass `rest` (from `SendRest`).
- When the first pose after a rest arrives, the follower adds a hold pose: the rest position, one send interval
  before it.
- When the next pose arrives, the speed is known, and the hold is moved back to when the mover really set off: this
  pose's time minus the distance it had already come divided by the speed. That matters when the first moving pose
  was lost.
- Playback holds still, then glides at walking pace.

`SimulatedTransport.DropUnreliable = N` loses the next N unreliable sends. net-lossy now loses each walker's first
moving pose, so the case runs every time. The old code fails it every time (0.17 m); the new code gives 0.080 m, a
frame's walk at the 1.2× catch-up. The glide measure is now wall-clock speed (step / wall time between reads,
limit 1.6 × walking), with the longest frame reported, so a slow CI frame can't pass as a jump or hide one.

## Undo over someone else's edit in a shared session (20 Dec)

The session server now matches the kernel's `undo mine` (kernel/Kettle.Kernel/UndoMine.cs). An `undo` whose edit
someone else has changed since is no longer refused. It is applied as a normal op in the order, so everyone sees it,
and the undoer alone gets a `note` message: "undo set Oak.Shape.color … · bo had changed it since". The client puts
it in `Messages`. `redo` of an undo applies the undone edit's forward command again, not the undo's inverse, so your
value comes back even if others changed it in between: `Op.Undid`. `back NAME` and `revert #N` still refuse over a
later edit by someone else. live-sessions checks it with two people changing one field: ada's undo over bo's colour
gives the oak its earlier colour for everyone, ada is told and bo isn't; bo's undo and redo then give his blue back.

### Two machines: `kettle share`, try-bards -Share/-Join, docs/TrySession.md (20 Dec)

The Coordinator asked for the "two machines" item on the ReplacingMain checklist to be easy and checked from the
user's Windows PC.

**Editing together**
- `kettle share` (hosts/Editor/Share.cs) mirrors the project into `.kettle/share`. Only what changed is copied
  (size and time); `.kettle/serve` is kept so the certificate and links survive; the rest of `.kettle` is cleared so an
  old session log can't replay.
- It runs `kettle serve --any --until-empty` on that copy as a child process, with its log in `.kettle/share.log`.
- It makes a fresh owner invite and a fresh link for the others, then runs `kettle join` on the project itself as the
  owner.
- When the owner's editor closes, the session runs on until the last person leaves.
- The server is a separate process on a separate copy, because two kernels writing one folder would fight over
  `session.log`.
- try-bards `--share` and `--join <link>` convert Bards without building the game (the Studio doesn't need the
  player, so a joining machine needs no C++ tools).
- `try-bards.ps1` now passes no empty Bards argument. PowerShell 7 passes `''` on as an argument of its own, and
  `kettle bards` now ignores one.

**Addresses**
- `kettle serve --any` shows the LAN address (`RoomCode.LocalLanAddress`), not the host name, which doesn't always
  resolve on a home network.
- The server sends that address with every invite made in the session ("at"). The owner of a share joined by loopback,
  so links made in the Studio used to say 127.0.0.1.

**Measured**
- On converted Bards: the first mirror is 1,119 files in 0.4 s; after that it is 2 files.
- A second copy joins by the link and is in sync in 14 s, with 2 edits and the scenes byte-identical across host,
  friend and server.

**Check**
- `live-sessions-share` (slow, runs on Windows CI as well): two rounds of share plus a join by the link at the LAN
  address.
- The TLS check covers invite links naming the server's address.
- The try-bards check covers `--join` without a link, and on PowerShell `-Share -Play` and `-Join` with an address.

**Found while writing TrySession.md**
- Bards can't be played over the internet by room code. Bards' Join field (MainMenu, Bards' own script) takes six
  characters, and a public IPv4 address needs seven. TryBards.md said forwarding UDP 7777 was enough; it isn't.
- What works today: a VPN on a private range (ZeroTier's 10.x/172.x), with `KETTLE_ROOM_ADDRESS` set to the VPN
  address on the host, since `LocalLanAddress` prefers the interface with a gateway.
- The real fix is the Steam relay (a lobby carrying the code) in the SessionController replacement. That needs Steam
  and two accounts to check, so it is noted for the Coordinator, not done.

### Bards' rooms through Steam's relay (20 Dec)

The Coordinator approved this after the six-character finding.
- `NetworkManager.DefaultTransport` (static) is the transport every manager made from then on starts with. The new
  `HostRoom(maxPlayers)` hosts through it, or over UDP on Port.
- The player's `SteamRooms`, run before the game boots, starts Steam when the game is given `--steam` or was started by
  Steam (SteamAppId is set). It then sets Steam as both the default and the running manager's transport: one
  SteamTransport, restarted for each room.
  - A command-line session (--host, --join, --room) still starts Steam in StartNetwork.
  - With no Steam it warns and stays on LAN codes. Checked: Meadow built with `--steam` and no steam_api says so and
    runs.
- games/Bards/replacements/Network/SessionController.cs (out of lane, approved):
  - CreateRoom → HostRoom, and JoinCode = manager.RoomCode, which is null until the lobby opens; Update shows the code
    when it comes.
  - JoinRoom → manager.JoinRoom. Without a transport a code must decode as LAN; with Steam the lobby search decides.
  - Checked by running the converted scratch copy with the new file: `net-bards-room` passes, so the LAN path is
    unchanged.
- `netcode-rooms` now also does what Bards' buttons do with Steam as the default: managers made after the default was
  set use it, there's no code until the lobby opens, a six-character code, and a join typed with a space and in lower
  case.
- Not checked: real Steam with two accounts. It's the user's check, and docs/TrySession.md says how.

### Edit sessions across real trouble: drop, sleep, host restart (20 Dec)

**Already covered:** dropped and silent links within one run of the session (`live-sessions-tls`). Sleep is the same
thing, longer.

**What was wrong**
- *A host restart lost edits.* The restarted server's numbering starts at 0, but a client coming back with `since=N`
  was treated as a newcomer. After an empty ops catch-up it kept `Seq = N`, so it ignored the new run's edits 1..N.
- *The host stopping ended every client.* The server's goodbye was final ("the session ended"), so nobody tried
  again.
- *A doubled edit was possible.* An edit taken just before the stop, whose answer the client never heard, would be
  sent again into the new run.
- *The Studio said nothing about the link.* Messages went to the log only.

**Fixes**
- `SessionServer.Epoch`: each run has one, sent in every welcome. A client's `since` counts only if its hello names
  the same epoch.
- On a new epoch the client starts as a newcomer: Seq -1, its session numbers cleared, then the start check or full.
  After the welcome's ops it always takes the welcome's seq.
- The server's Dispose saves each person's (instance, lastId) in `.kettle/serve/people.json`, which `kettle share`
  keeps.
  - A restarted server seeds LastId for the same client instance.
  - The client drops pending edits with id ≤ the welcome's lastId after a restart: they're in the host's copy, and
    they stay applied here.
- The stopping server's goodbye carries `again: true`. A client that can redial keeps trying (backoff up to 5 s) with
  its edits waiting.
- Link messages (`SessionClient.LostLink`, `WentQuiet`, `HostStopped`, `BackIn`, `HostRestarted`, `AboutTheLink`)
  say what happened and what it caught up with. StudioShell.Heard toasts them (a small out-of-lane change, in
  StudioUndo.cs).

**Checks**
- `live-sessions-drop`: five cuts, each just after bo sent an edit (taken or not).
- `live-sessions-sleep`: bo not run at all while the server times it out and ada edits; bo edits first thing on
  waking.
- `live-sessions-host-restart`: a stop and a start on the same port, with an edit taken unanswered before the stop
  and edits made while it was down.
- All three are fast and over TLS.

**Not covered**
- ~~A host that crashes (no Dispose, so no people.json update): an edit in flight at that instant could be made twice
  in the new run.~~ Closed the same day, below.
- Undo of edits from before a restart: the new run has no stacks. The message says so.

### A host that crashes doesn't double an edit (20 Dec)

**The gap:** people.json was written only by the server's Dispose. A host killed outright (kill -9, power cut) after
taking an edit but before its answer reached the sender lost the record. The sender, never answered, sent the edit
again into the new run, and the new run took it again.

**Fix**
- `SessionServer.Taken(p, id)`: one line (`name\tinstance\tid`) appended to `.kettle/serve/people.log` (FileStream
  Append, AutoFlush) after the edit is applied and before it is broadcast. Only edits write it; quiet pumps still
  allocate nothing.
- `LoadResends` reads people.json, then the log on top (a torn last line is skipped). Dispose writes people.json and
  deletes the log.
- The client, told by a restarted host's welcome that it already has edits of ours that were still waiting here for
  their place (file edits wait), now applies them locally and saves their files, rather than dropping them.

**Check:** `live-sessions-host-killed` (slow): a real `kettle serve` process, ada direct and bo through a relay. bo
raises the ground and places a well; the host takes both; the relay holds the answers; the host is killed and the
held answers die with the link. Edits are made while it's down, then it starts on the same port. The check expects
the well recovered from the command log, one raise and one well everywhere, the files identical, and seq 2.
- With `Taken` commented out, it fails: "expected 2, got 3" (the raise taken twice).
- The first version passed without the fix: bo read the answers buffered in its socket before it saw the close, so
  it learned of its edits anyway. The relay's new `FreezeBack` (holds only the server-to-client direction) is what
  makes the answers truly lost.


**Found by the full suite (20 Dec):** live-sessions-host-killed failed once there with "that invite isn't valid
here". `kettle serve` prints its port, then writes its owner's invite as a read-modify-write of `invites.json`. The
check's invite for ada, made at that moment, was overwritten. The same could lose an invite made with `kettle invite`
while a server starts or revokes one, and two writers also shared one `.tmp` file. `SessionInvites.Make` and `Revoke` now
hold `invites.json.lock` (FileShare.None, waiting up to 10 s) for the change. New check: `live-sessions-invites-together`
(4 writers × 25 invites at once: all 100 kept and valid). Without the lock the writers crash on the shared temp file.
The hard-kill check now makes its invites before starting the server.

### Scene commands and a run's save-edits across two peers (21 Dec)

`session-scenes-run` (fast, Order 89) uses an in-memory room. Bo and Mira are editors and Vic is a viewer, each with a
running game:
- `open "p" additive` and `close "p"` stay with each person. Nothing is sent: the server's seq doesn't move.
- `move #id to scene "p" under/at` and its undo reach the server and every copy (each opens the scene the command
  names). Both scenes are compared to the server's. The viewer's move is refused, and nothing reaches the session.
- During a run, `save edits #id on|off` reaches everyone's LiveBridge. The viewer's switch is refused.
- Mira's link drops mid-run. Her redials find nothing while Bo switches the Player off and moves the oak back. Then she
  comes back in: both switches are off for her, the oak is back, and the scenes are the server's.
- Back in, Mira moves the Player into the cave and undoes it. Then she closes the cave: hers alone, Bo and the server
  still have it.

### Bards for two, the way the user will try it (21 Dec)

**Editor session (`bards-session`, rewritten).** On next, Play shows the Game and Live edit became per-object Save
play mode edits (off unless the presser's preference says otherwise). The check was broken by that, unnoticed because
it's slow-only and Bards-only. Now:
- Ada plays and switches the Old Oak on (Ctrl+L), so her move reaches everyone, saved and running.
- Bo's start hour and flower are his run's alone. His Stop's "Keep them" shares both.
- Bo picks the spawned bard from the hierarchy's *spawned* rows. That needed the panel scrolled: `wheel N at X Y` is
  new in the script runner, out of lane.
- Ada's Pause holds the session, and two Steps 20 frames apart answer consecutive frames.
- Ada opens Menu beside the Overworld and moves a rock into it: the Overworld has one object fewer, and the saved
  Menu has the rock.
- Late joiner Cy has the oak's switch, switches a rock on and scales it, which reaches everyone's base.
- All five copies end byte-identical. 12 edits, 0 refused, about 110 s.

**Found and routed:**
- The hierarchy hides spawned rows while its search has text.
- Every file command makes every copy save every dirty scene (the 3.7 MB Overworld). The server's busiest pump took
  613 ms.

**Built game for two (`net-bards-soak`, new, slow, Bards only).** The host presses Host Game, and the joiner types
the room code and presses Join. Each then plays bards-soak's cycle 7 times: 11.5 game minutes at the game's pace,
14 minutes in all. The live heap is read every 30 game seconds and the bytes every cycle.

| | Live heap, late in the run | Working set | Up | Down |
|---|---|---|---|---|
| Host | +27 KB a game minute | 487 → 486 MB | 2.0 KB/s | 0.7 KB/s |
| Joiner | +25 KB a game minute | 518 → 517 MB | 0.7 KB/s | 2.0 KB/s |

- No census count climbs.
- Each cycle's bytes are within 0.1 KB/s of the others.
- No script threw.

### File edits no longer stall a session on a big scene (21 Dec)

The Coordinator handed this over from the engine lane, which agreed. In bards-session, the server's busiest pump took
up to 613 ms and busy pumps allocated about 850 KB each. Two causes:
- **Every file command saved every dirty scene.** A terrain stroke, a data-asset field, or a Keep containing one made
  `Kernel.Save()` rewrite the 3.7 MB Overworld, on the server and on every client.
  - Now `Kernel.SaveFiles()` writes only the file index. File commands write their own file as they apply.
  - The command log keeps only the non-file parts of a command (`WithoutFiles`), since the file parts are on disk
    already. So the scenes' unsaved edits stay recoverable after a file edit, and a kill can't replay a file edit
    twice.
  - Recovery skips a line that no longer applies, rather than failing.
  - This is the engine lane's Kernel.cs: a narrow change, named in the commit.
- **The first edit to a scene loaded it on the server.** Opening the Overworld and noting its start hash took
  0.56 s, mid-session.
  - Now `kettle serve` opens the project's listed scenes (up to 8) before anyone joins.
  - Joiners already opened and hashed every start scene in their welcome, so nothing changes for them.
- `kettle serve --stats` now names the slowest single message: `SessionServer.SlowestTicks`, `SlowestKind` and
  `SlowestLabel`, timed per message with no allocation.

bards-session, before and after:

| | Before | After |
|---|---|---|
| Busy pump, average | 6.4 ms | 1.4 ms |
| Busy pump, worst | 613 ms | 37 ms (a goodbye) |
| Allocated per busy pump | 855 KB | 13 KB |

Check `session-file-edit-cost` (fast): 21,000 objects (a 4.8 MB scene) with an unsaved edit, then a terrain file and
three raises from two people.
- The scene file isn't written on the server or either client.
- The busiest server pump took about 2 ms, and a client's about 1 ms (the check bounds both at 100 ms).
- A server opened after a kill recovers the scene edit, and has the raises once each.
- Save then writes the scene and empties the log.
- With the old save, the check fails: the scene was rewritten.

`live-sessions-host-killed` now recovers 3 edits (the oak's colour, the lamp, the well), not 1. The file edits between
them no longer empty the log.

## Windows log sharing and moves of dirty scenes (Dec 21)
- The command log and people.log are opened FileShare.ReadWrite|Delete and read through `CommandLog.SharedLines`: Windows refuses a
  reader (a check, a recovery) otherwise. Checks that reopen a project "after a kill" dispose the live kernel's log first, as a kill would.
- A file move of an open scene with unsaved edits (do, shared, undo, redo) writes the project first: the log names those edits by the
  old path, which recovery couldn't find. Other file commands still leave scenes unwritten. Inside an open group no save happens (the
  group's earlier parts aren't logged yet). A delete needs the scene closed, and close already writes it.
- session-file-edit-cost's pump bound is 500 ms (a loose guard; CI once took 200 ms): the scene's unchanged mtime is the proof.

## kettle mcp (goal 5, Dec 21)
- `hosts/Mcp/Kettle.Mcp` (mine): McpServer (JSON-RPC over stdio, our own: ModelContextProtocol on NuGet is
  Apache-2.0, not MIT, and brings Microsoft.Extensions.Hosting/AI) and AgentTools (the catalog over IAgentHost).
  Layer "kernel", depends on Core only.
- `hosts/Editor/McpVerb.cs` (editor's folder, told them): the adapter over Session + ScriptRunner. Each call is a
  fresh ScriptRunner over the call's lines (it keeps held input, `keepInput: true`, so a `hold` lasts across calls until `release`), then one
  frame. The game advances only when a call runs frames; between calls a joined copy pumps the session.
- `--attach` (goal 7): share writes .kettle/attach.json ({at, token (agent invite), pid}) when the server says
  "<owner> joined". Not before: a tool that came and went first would end the --until-empty session before the owner
  dialled (seen: the owner got "connection refused"). mcp mirrors the project into .kettle/agent with ShareVerb.Mirror
  (two kernels can't share a folder: the log and saves would collide). A dead pid means a stale file: refused with
  how to start a share.
- Screenshots leave the shell's overlay out (Renderer.Overlay = null for the read) unless ui=true.
- `kettle do --no-save` leaves its edits in the command log, so the next open recovers them (seen while testing
  refusals): maybe meant ("like a killed editor"), maybe not. Engine's/editor's call.

### Kernel answers that don't help an agent (sent to engine, Dec 21)
Refused without saying what would work:
1. `create Pine at (2, 0, 3)`: "The input string '(2,' was not in a correct format." (a raw .NET message; `at` is a
   child index). Say: "at takes a child index; to put it somewhere: with Transform localPosition=(x, y, z), or place".
2. `open nope.scene.json`: "error: Could not find file '/abs/path…'" (an exception, not a refusal). List the scenes.
3. `set Oak.Transform…` / `delete Nope` / `select Nope`: "no object "Oak" in scenes/…". Suggest the nearest paths
   ("World/Oak").
4. `set World/Oak.Transfrom.localPosition …`: "Oak has no Transfrom". List its components.
5. `place … at 4 0 1`: "unexpected "0" (expected in, at or as)". Say "at takes (x, y, z)".
6. `rename World/Oak`, `create` with no name: "expected a name or "text"". Give the usage line.
7. `step` with nothing running: "no game is running". Say "play first".
8. `frobnicate`: "unknown command". Suggest the nearest command and `help`.
9. `file move nope.txt …`, `place prefabs/nope…`: "no file …". Suggest near names or `files`.
Accepted though wrong (worse for an agent: nothing says so):
10. `set World/Oak.Transform.position (1, 0, 2)`: sets a field Transform doesn't have (it's localPosition).
11. `set World/Oak.Transform.localPosition 5` and `(1, 0)`: a number or a 2-vector into a 3-vector field.
12. `set World/Oak.Shape.color red`: a word into a colour.
13. `add World/Oak Nope`: an unknown component type; `count Nope` and `get World/Oak.Shape.colour` answer 0 and
    "(default)" for unknown names.

### Goal 7: context, latency, grouping (Dec 21)

- **Presence:** `select` used to send presence with no camera, which wiped it. `PresentSelection` now resends the
  last camera along with it.
- **Studio "All" panels** never call `People.Share`, so a headless Studio with the default layout shares no
  presence. Told editor. The check works around it with `panels focus`.
- **Latency:** `StreamWire.Arrived` (an AutoResetEvent) is set on each line enqueued and when the reader ends. The
  serve loop waits on it for up to 5 ms, instead of `Sleep(1)`, which takes about 15 ms on Windows. In
  `agent-latency`, frames lost come from the probe's timing, not the transport.
- **Squash design:**
  - The client sends `squash {from, label}`, with `from` = `NextEdit` taken at begin.
  - The server finds the burst's start by order: the person's first op with Id ≥ from, live or taken back. Redo
    and undo ops have Id -1, so numbering alone would miss them.
  - Everything in the person's undo stack from there on becomes one composite Op. Its forward is the parts in
    order and its inverse the parts' inverses reversed, as kernel Groups. It is labelled, it clears their redo,
    and a "grouped" broadcast tells everyone.
  - Refused when an undo, redo or earlier group is inside the burst. A single edit is only renamed.
  - Nothing is applied again, so everyone's order stays as it was.
- **Feed folding:** "grouped" carries the parts' session seqs. Each client folds the entries whose `sessionSeq` is
  among them into one entry (`ChangeFeed.Fold`), placed where the last part was; the server folds its own entries
  by Op.Entry. `ChangeFeed.Folded` lets a shell swap its lines; the Studio console doesn't use it yet (told editor).
- **`hold` across calls (Dec 21):** ScriptRunner's constructor used to clear Input, and MCP made one runner per
  call. The runner now takes `keepInput`, which McpVerb sets. mcp-meadow checks it: a Hero stands while nothing is
  held, walks on in a later call after `hold Vertical 1`, and stops after `release all`.

### Links cut at random: two ways edits were lost, fixed (Dec 21)

`live-sessions-chaos` (fast) covers three people over TLS, two of them through relays. It cuts and holds links at
seeded random points while everyone keeps making, moving and undoing their own objects, offline too. The model
checks that every object is there once, where its maker left it, and that every copy is the server's.
`KETTLE_CHAOS_SEED`/`KETTLE_CHAOS_STEPS` pick other runs. A sweep of 40 seeds × 400 steps, run five times, found
two real losses:
- **Edits sent before the welcome jumped the queue.** On a new link, `Run` sent a new edit at once, before the
  welcome. The server took that higher id first, then skipped the welcome's resends of the older offline edits as
  "already in" (`id <= LastId`). Their creates were lost, and later moves of those objects were refused. 1 in about
  40 runs. Fix: nothing goes out until the welcome (`SessionClient.Ready`); the welcome sends pending edits in
  order.
- **An undo sent into a link that had just died was lost.** Only edits were kept for resending. Fix: undo, redo,
  checkpoint, back, revert and squash are numbered with the edits (`SendControl`) and kept in pending until
  answered, by an op, a checkpoint or grouped message, or a refusal, all of which now carry the id. The server
  skips one it already took, as with edits, and records it in people.json (`Taken`). Undo and redo now wait while
  offline, in their place after the person's edits, instead of being refused. 1 in about 200 runs.

### agent-latency under load; errors that are errors (Dec 21)

- **agent-latency on loaded runners:** macOS CI saw 4–6 frames on many edits. Under `yes` loops on twice the cores
  here, the transport's 95th percentile went from 3 ms to 12–16 ms. A wake-latency baseline didn't see the load:
  Linux wakes sleepers at once. What moves is CPU for socket and TLS work. The check now runs a bare loopback TLS
  stream (no session code, a timestamped line every 4 ms) beside the edits. The budget grows by 4 × its 95th
  percentile minus the 2 ms that takes idle (four CPU hand-offs per edit), rounded to whole frames. Idle that is 0,
  as before. Loaded, it passed 6 of 6 runs (worst 2–3 frames). The probe also yields now instead of spinning a core.
- **Log.Error for real failures** (engine's A1 fails checks on errors): exceptions in game callbacks (RPCs,
  OnNetworkSpawn and Despawn, ownership hooks, NetworkManager and scene events), receive-loop exceptions (UDP,
  Steam), an RPC hash not found (different code on two machines), and spawning a missing prefab, a non-prefab, or a
  prefab without a NetworkObject. Misuse with a clear message (a client spawning, a non-owner writing) stays a
  warning.

### Goal 9: sibling order (Dec 21)

`Merge.Order3` replaces ours-plus-additions for scene children and roots. Components and JSON keys still use `Order`.
The landmark rule (anchor only on a predecessor ours didn't move) is what makes both merge directions agree. Without
it, a reorder on one side shifted the anchor the other side's move or addition hung on. Changed outside my folders:
kernel/Merge.cs and Changes.cs (assigned goal 9); told engine.

### Goal 9: a real remote (Dec 21)

`changes-remote` uses `git init --bare` as origin, ada's Meadow copy and bo's clone (the merge driver is per clone, so
bo runs `changes setup`; .gitattributes came with the clone). `Share` now turns a rejected push into "someone shared
first" and refuses while a merge or conflict is open (before, it pushed the unmerged local commit and git refused it
with its own text). Get latest after a session checkpoint needs no second save: the pull's merge commit is the
checkpoint.

### Goal 9: restore closed files (Dec 21)

`RestoreFile` no longer needs the scene open. Non-scene files are a `Group` of `DeleteFile` + `CreateFile` with the
same ID (so sessions carry the bytes and undo works); a deleted file's old ID comes from `kettle.assets.json` at that
checkpoint. `SourceControl.ShowBytes` uses `cat-file --filters`, then `git lfs smudge` when it still gets a pointer
(this container's global config smudges with `--skip`). `changes restore` takes a path that isn't there any more when
its extension is a known file type (an object address can look like a path).

### Voice tools: HTTP transport, launcher, instructions (Dec 21)

From docs/research/voice-tools.md, items 1–4. `McpServer.ServeHttp` + `McpHttp`: our own minimal HTTP/1.1 over a
loopback TcpListener (no HttpListener: on Windows it wants URL ACLs; no ASP.NET). One JSON-RPC message per POST, a
JSON reply or 202; GET is 405 (no server-sent stream: we never send requests or notifications). Requests go through
the same one-at-a-time queue as stdio, on the engine thread. Guarded by a bearer token (fixed-time compare), a
loopback Host (DNS rebinding) and no non-loopback Origin (web pages). Mcp-Session-Id is issued but not enforced: one
user's tools, nothing held per session (noted as the simpler choice). `kettle install-cli` writes a launcher, and on
Windows adds its folder to the user's PATH. It's in hosts/Editor (editor's folder; told editor). Checks:
mcp-protocol-http (fast, the protocol checks through HTTP plus the guards), mcp-http (slow, the real server and the
launcher).

### agent-latency on macOS (Dec 21)

The diagnostics showed the transport at 0.4–0.8 ms for edits counted 6–8 frames late, with the person's frame thread
pausing for 125 ms. After that pause it ran frames back to back, and the session's reader thread came back a moment
later. So lateness is now measured from when the probe had the edit to when the frame that showed it began, in 60 Hz
frames by the frame thread's own clock: at most 2 (one may take 4). The count from sending, and the longest frame gap,
are reported, not judged.
Second macOS run: measuring by the frame clock alone failed the other way. The frame thread's `Thread.Sleep` overran
by up to 130 ms, so the frame after arrival began late even though it was the very next frame. The wait is now the
smaller of frames counted and frame-time elapsed.

### Goal 6: one history with no seam (Dec 21)

`HistoryStore` appends a line per History change (push, record, mark) and a `saved` line with scene hashes per save,
keeping a copy of each scene as saved in `.kettle/history/`. On open, lines up to the last `saved` line rebuild the
History without applying anything; later lines are dropped, since the session.log recovery re-creates them as before
(recovered undos come back as plain edits, as they always did). An outside change is diffed from the saved copy with
the command log paused, so it isn't replayed. The file is opened per line, not held, so a killed kernel leaks
nothing. Kernel hooks are a few lines in History.cs, Kernel.cs and CommandLog.cs (engine's; told engine).

### Goal 6: automatic checkpoints (Dec 21)

`Changes.Auto(why)` saves and commits "auto (why): <Suggest()>" when the tree changed. It skips an open merge, and a
repository without the Kettle merge driver registered, so plain checkouts aren't committed to unasked. `Idle(utcNow)`
fires once per newest timeline entry after `IdleAfter` (60 s), at most every 10 s. `NeedClean` (get latest, switch,
merge) and `changes restore` checkpoint first instead of refusing. The editor's interactive loop calls Idle and, on
quit, Auto("closing"). Headless and session copies don't, since a session copy isn't the user's repository. Program.cs
is editor's; told editor.


### Goal 6: the kill test and power cuts (Dec 22)

`kill-editor` drives a real `kettle --headless --no-render` through a 240-line script generated per seed. Each line is
tried on a scratch kernel first, so every line is valid. After each answered line it runs one frame. The editor is
killed once a random line has answered; the project is reopened in-process and compared with a reference kernel. The
reference runs the same lines and may run a few lines further, since output lags the kill. Answered lines inside a
group the kill cut short don't count: the group is lost as a whole. The scene (IDs normalised), the terrain file and
the undo stack's labels must match.

First runs: data always matched, but the undo stack didn't. Recovery replayed `session.log`, so undos became plain
"recovered:" pushes, and terrain strokes (file commands, not in the log) lost their entries. Now:
- `HistoryStore.Load` stops at the last `saved` line and keeps the rest as a tail. `Recover` applies each tail line's
  data change: a push's forward; an undo applies the top entry's inverse, a redo the top redo's forward; a shared
  edit its forward; `apply` lines are timeline-less shared edits. Then it rebuilds the stacks exactly as before. File
  commands in the tail are skipped (they're on disk). The command log is only a fallback when there's no history yet.
  At open, a project with no history gets a baseline `saved` line for its files as they are.
- File commands are written ahead. `HistoryStore.Doing` copies each file a command will change to `.kettle/doing/`
  and writes a `doing` line; the entry's line resolves it. `RollBackUnfinished` runs at open, before the file index
  reads the disk, and puts back unresolved files. Found by the test: a paint layer inside a group the kill cut short
  stayed on disk while the group's scene parts were gone, and a stroke killed between the file write and its entry
  line had no undo.
- Saves: `saving` (with hashes, flushed) → atomic, fsynced scene writes → `saved` → log cleared. A scene whose file
  matches a pending `saving` hash was half-saved: it restarts from the last saved copy (copies are kept by content
  hash), and the tail replays on it. Any other mismatch is an outside change (a seam step, as before).
- `Durable`: a background thread fsyncs the log and history once lines stop for 250 ms (at most 5 s after the
  first); `KETTLE_FSYNC=every|off`.
  - It first flushed on a fixed 100 ms timer. On the Windows runner, `agent-latency` (four kernels in one process,
    eight files per edit) went from 0.5–3 ms to 8–9 ms at the 95th percentile. FlushFileBuffers holds up appends to
    the same file until the disk answers.
  - A 30 ms quiet gap made it worse (21 ms): the flushes landed between the burst's edits.
  - Flushing only after a real pause keeps bursts clear. The
  `fsync-cost` check measures it: Linux, overlay tmp: off 0.05 ms, batched 0.05 ms, every 0.34 ms an edit.
- Not covered: a directory entry's fsync after creating `session.log`/`history.jsonl` (.NET has no portable call).
  The first lines of a brand-new file can still be lost to a power cut, not to a kill.

`kill-session`: `kettle serve` plus a headless editor joined with a 90-line script, `sync` after each line. Rounds:
kill the editor (rejoin, carry on), kill the server (reopen from a copy of its folder, compare against what it
confirmed, restart, rejoin), again, then run to the end with `--until-empty`. It found that a rejoining client's edits
were dropped. The server kept the killed instance's `LastId` and treated the new program's ids 1, 2, … as resends. A
different instance now resets it.

### Goal 6: assets edited outside Kettle (Dec 22)

- `FileVersions` (kernel): content-addressed copies at `.kettle/history/files/<sha256>`, `files.json` maps each path
  to the hash Kettle last knew, a 2 GB budget pruned oldest first. `Watch()` starts a FileSystemWatcher whose events go
  on a queue; `Kernel.CheckOutside()` drains it once a frame (allocates nothing while empty) and reads the files only
  after 250 ms without a new report.
- `Outside(path)`: stat shortcut, then the full sha256 against the known one. With nothing known, git HEAD's bytes
  are the version before (if HEAD's equal the current, it was only touched). Then a `SetFileBytes` step (`file-bytes`
  op, path + hash) with a content delta; LiveBridge sends that to `Runtime.ChangedOnDisk`, which forgets the cached
  asset and raises `Runtime.FileChanged`.
- Kettle's own writes: `Kernel.AfterFiles` records the new hash of every non-scene file a command touched (apply,
  shared, undo, redo, cancel), so they're never taken for outside changes.
- At open, the file index's `Touched` list (size or time changed since the cache) is checked the same way.
- Choices: scenes aren't handled here (the seam step does). No step while a group is open. No outside steps in a
  shared session (the server's disk is the one that counts). The editor GUI loop watches; MCP and headless runs use
  the `outside` command.

### Goal 6: rewind to a time, keeping later unrelated edits (Dec 22)

- `rewind [objects | a file] to <when>` (CommandTextRewind.cs, KernelRewind.cs). When: "10 minutes ago" (digits or
  words, a/an, half an hour), "14:32" (today, or yesterday if still to come), `#12`, a checkpoint's name. The cut is
  the last timeline entry at or before that time.
- Scenes and objects: `TimeTravel.ViewAt` gives the scene as it was (every later entry's own reverse, for a moment),
  `SceneDiff.DoInto(…, only)` makes the chosen objects (and their children, then or now) equal to it inside one group.
  Exact per object. A first version took back whole entries (and every later entry that touched the same keys), but
  one big entry (a group, a rewind, a restore) then dragged unrelated edits along, so scenes moved to the diff.
- Files: whole entries with their reverses, newest first, plus later entries that built on one of them.
- `SceneDiff.Apply` now wraps `DoInto` (same behaviour); `TimeTravel.Reverses` accepts 0 (before the history starts).
- Not covered: rewinding an object deleted since then by name (it isn't in the scene to name; rewind the world, or
  restore). Rewind is refused past a later entry that changed files and the scene together (as restore is).

### Goal 9: pictures of what changed (Dec 22)

- `ChangesPictures.cs`: `ChangeView(Kind, Scene, Title, Before, After, Focus, Lines, BeforeName, AfterName)`.
  - `ChangePictures.Since`: HEAD's version of each open scene against the data now.
  - `ChangePictures.Incoming`: `git fetch`, then HEAD against `@{u}` for each scene changed between them. Nothing when
    the branch has no upstream.
  - `ChangePictures.Conflicts`: the scene as it is (the merged file keeps ours) against a copy with every conflict's
    theirs applied at the data level, as `changes resolve … theirs` would. Parent and order conflicts aren't drawn
    differently; the words say them.
- `SceneDiff.ChangedObjects` moved from `kettle pictures` into the kernel. It finds objects added, removed or changed;
  the parts of something changed as a whole are outlined with it.
- `IViews.ChangePictures(view, folder)` is a default interface method (returns null). The editor's Session implements
  it with `ScenePictures.Make` at 640×360, loading the two scenes into its runtime and unloading them after. During a
  shell's frame it's held until the frame is drawn, as `shot` is.
- `ScenePictures.Make` takes the two labels (MINE/THEIRS for conflicts) and has five more letters.
- For the editor lane: the panel can send `changes pictures since|incoming|conflicts` and show
  `build/changes/KIND/SCENE/compare.png` (or call `ChangePictures.*` and `IViews.ChangePictures` itself).


### mcp-meadow on Windows: session messages lost between calls (Dec 22)

- What the session says ("claude saved the shared project", someone joining) reached the agent only as log lines
  captured during a tool call. The MCP loop's `Idle()` pumps the session every 15 ms between calls; a message taken in
  there went to the log and was lost to the agent. On Linux the host's "saved" mostly came back inside the `run`
  call, on Windows mostly between calls, hence the Windows-only failure. Longer waits couldn't help.
- Now the host keeps what's heard while idle (`Session.Heard`, one subscription, a flag, no allocation while
  nothing comes) and puts it at the top of the next call's answer. `mcp-meadow` waits 1.5 s after the save, so the
  message always comes between calls; without the fix that fails on every OS.

### Goal 4: the clip standby (Dec 22)

- Capture pieces (engine's folder, taken for this with engine's agreement):
  - `ReplayBuffer.WriteSince(ref marks, StringBuilder)`, with lines `names …`, `in F name=axis[,down] …` and
    `steps FROM s sp …`. `ReplayBuffer.Run` counts resets.
  - `ClipFollower`: an `Input.IFeed` that takes those lines, `Advance(runtime, to, most)`, and `Matches(inputText, steps)`.
  - `RenderSettings.RanFrames`: OfflineRender runs on from a frame already run.
  - The sound's start is counted, not worked out from game time.
- Editor:
  - `ClipStandby` (a runtime system on the session's buffer) starts `kettle follow` and sends what the buffer gained
    every 120 frames, plus `to T`, where T is 150 s of game time before the end. On `TryClip` it sends `clip\tARGS` and
    lets go of the process.
  - `FollowVerb` advances to each T before reading on. It writes the clip's render.log itself, and on a mismatch runs
    `kettle render` from the start itself.
- Why not real snapshots: `LiveNow` snapshots saved fields only, so a re-run from one would diverge (scripts' private
  state, physics bodies, voices). A second process playing the same frames is exact by construction, and the checks
  compare bytes.
- Costs: one more process that runs the game undrawn at full speed, only after 4 minutes of play. It catches up
  (216,000 Meadow frames in a few seconds, about 2 ms a frame for a heavy game) and then idles, running 2 s of frames
  every 2 s. After a clip uses it, the next one starts from frame 0 and catches up in the background.
- Lag of 150 s: the cost of a clip is about the lag plus the clip. A 60 s lag would make 30 s clips about twice as quick,
  but the wide preset (140 s) would then render from the start. I picked the setting that covers every preset; it can be
  changed with `KETTLE_CLIP_STANDBY`.

### Goal 5: agent-readable errors (Dec 22)

- `checks/Kettle.Checks/McpErrorChecks.cs` holds the wrong calls as (tool, args, words the answer must have). To add
  one, add a line. Every answer is written to `answers.md` in the check's scratch folder; read it when wording changes.
- The survey found the open/crash/stdout bugs before any wording problem. The check would also catch stdout pollution
  (`Server.Send` now names a non-protocol line instead of failing to parse it).
- Kernel wording changed in CommandText(Help).cs, Changes*.cs, LiveBridge.cs (bookmarks), TerrainBrush.cs and
  Kernel.cs (end); I told engine. Core: `ChoicesAttribute` and `FieldBinding.Choices`. Render: `[Choices]` on
  Shape.mesh.
- `duplicate` isn't a command. The run tool's description listed it; it now lists add and remove instead.

### Goal 4: MP4 with the platform's own encoder (Dec 25)

- Files: `modules/Capture/Kettle.Capture/Mp4/`:
  - `Mp4Source`: reads the Y4M and WAV masters, a picture at a time, as NV12 and 16-bit PCM.
  - `Encoder`: the dispatch (platform first, then ffmpeg), plus `DecodeLuma` for the checks.
  - `MediaFoundation`: COM vtable slots are in the comments. IMFAttributes is 3–32 and IMFSample from 33.
  - `AppleMedia`: VideoToolbox, AudioToolbox, CoreMedia and CoreVideo.
  - `AndroidMedia`: libmediandk.
  - `Mp4Writer` and `Mp4File`: our own muxer and reader.
- Media Foundation's AAC encoder takes only 44.1 and 48 kHz, 16-bit. The mixer runs at 48 kHz.
- Apple's AAC encoder primes about 2112 samples. The writer cuts them with an edit list (`elst`), reading the count
  from `kAudioConverterPrimeInfo`.
- No frame reordering on Apple (`AllowFrameReordering` false), so the writer needs no `ctts` box and decode order is
  presentation order.
- `KETTLE_MP4=ffmpeg` forces ffmpeg over the platform encoder (for comparisons).
- macOS CI only runs when `engine-apple.yml` is dispatched on `net` (`gh api -X POST …/workflows/engine-apple.yml/dispatches -f ref=net`).

