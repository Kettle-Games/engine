# Director — a phone-sized remote (goal 3 proof)

Built in one session from `docs/Shells.md` and `shells/Template` only, to test goal 3. For a phone held upright
(about 390 × 844 points): the world fills the screen; one finger orbits, two pinch and pan, `-` / `+` go back or closer, Top-down switches
the view; three camera spots (Keep, then a spot, keeps the view there); Record clip / Stop clip and Screenshot; the
latest changes with who made them; Play and Stop. No Save: Kettle has no Save step. 0 bytes a frame; no lines in
`past-the-kernel.txt`. Check: `shell-director`; it also runs in `scene-camera` and `editor-big-scene`.

![Director at 390 × 844](docs/director.png)

A pinch (`pinch 80 200 by 0 60`), before and after: ![pinch](../../docs/status/editor/director-pinch.png)

`kettle --headless --project games/Meadow --size 390x844 --script x.kcmd` with `shell director`, then `shot x.png`.

## Where the contract wasn't enough

- ~~**Capture isn't in the contract.**~~ Fixed: `shot` and `capture start|stop` are the host's lines
  (`CommandSender.Host`, row 8 of the contract); the editor runs them, so Record clip and Screenshot write to the
  project's `build/captures` (check `editor-shell-capture`, slow). The kernel still has no capture command.
- ~~**Touch.**~~ Fixed in the toolkit: `ShellInput.Fingers` / `Finger2`, and `SceneCamera.Style = Touch` orbits with
  one finger and pinches and pans with two; Director says `Form => ShellForm.Phone`, so `scene-camera` lays it out at
  390 × 844 and tries touch gestures, not desktop ones. The window reports fingers once the platform does.
- ~~**Who, by name.**~~ Fixed: the feed's lines ask `k.Session.MadeBy(entry)` on the frame after a change and show
  the person ("Mira · Oak · position …"); check `shell-director-names`. Asked inside `Feed.Changed` it's still null
  (the session names an entry after applying it); net is told.
