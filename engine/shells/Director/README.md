# Director — a phone-sized remote (goal 3 proof)

Built in one session from `docs/Shells.md` and `shells/Template` only, to test goal 3. For a phone held upright
(about 390 × 844 points): the world fills the screen; one finger orbits, `-` / `+` go back or closer, Top-down switches
the view; three camera spots (Keep, then a spot, keeps the view there); Record clip / Stop clip and Screenshot; the
latest changes with who made them; Play and Stop. No Save: Kettle has no Save step. 0 bytes a frame; no lines in
`past-the-kernel.txt`. Check: `shell-director`; it also runs in `scene-camera` and `editor-big-scene`.

![Director at 390 × 844](docs/director.png)

`kettle --headless --project games/Meadow --size 390x844 --script x.kcmd` with `shell director`, then `shot x.png`.

## Where the contract wasn't enough

- **Capture isn't in the contract.** The kernel has no capture command: `capture start|stop` and `shot` are the host's
  script directives (and F9/F8 in the window), and `Kettle.Capture` is a module a shell may not use. Director sends the
  lines to `HostLine` (a hook the host may set) and otherwise to the kernel, which refuses them today ("unknown command
  capture"); the shell shows that. The editor host doesn't wire `HostLine` yet.
- **Touch.** `ShellInput` has one pointer: no pinch or two-finger pan, so zoom is `-` / `+` buttons and orbit is the
  left button with Alt put in by the shell.
- **Who, by name.** `Entry.Who` says Peer or Agent but not which person; `k.Session` / `People` aren't described in
  the doc well enough to match an entry to a name.
EOF
