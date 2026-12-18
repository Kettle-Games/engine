# Questions for the user

Decisions made while the user was away, each with the choice taken. Newest at the bottom.

- **XR and SDL3 GPU** (2026-12-17): SDL3 GPU (3.4+) creates OpenXR-capable devices itself
  (`SDL_PROP_GPU_DEVICE_CREATE_XR_*` device properties, `SDL_openxr.h`: SDL makes the XrInstance /
  session and XR swapchains for its D3D12/Vulkan device). The ppy.SDL3-CS binding exposes the
  device-creation properties; the session/swapchain functions may need a small P/Invoke of our own.
  So: **stay on SDL3 GPU**, no backend switch. Revisit at M10 if that path falls short.

- **World edit layer** (2026-12-17): the VR/editor world edits will be stored as a detail-edit layer
  (`Assets/World/Overworld.edits.json`: sculpt strokes, paint, placements) on top of the plan
  (`Overworld.json`). For Unity to show the same world, Bards' own `WorldCompiler` must later read and
  re-apply that layer — a Bards change for you to approve. Nothing is written into Bards today; the
  format and a sample live in the engine repo.

## Input: main-asset fileID of `.inputactions` (unverified)
Unity's fileID for an `.inputactions` file's main asset couldn't be confirmed (11400000 or a hash of `"<root>"`);
Bards' scenes reference only the per-action sub-assets, which are verified. Kettle returns the asset for any fileID
it doesn't recognise. Check if something ever references the whole asset.

## Networking
- **Online play without Unity Gaming Services** (2026-12-17): Bards' Create Room / Join Room go through
  Unity Services (sign-in, Multiplayer sessions over Relay). Kettle has no Unity backend, so the
  `Unity.Services.*` stand-ins host a **direct LAN/IP game** instead: Create Room starts the host on UDP 7777
  (or the next free port) and the room code packs this machine's LAN address (e.g. `0001PR` for
  192.168.1.182:7777; 6–10 characters, shown by Bards as usual). Join Room decodes it; typing `ip` or
  `ip:port` also works. Over the internet this needs port forwarding — no relay. Play Offline is untouched.
  Alternative later: a small relay of our own, or Steam's (Bards' Steam code is compiled out).

## Built-in mesh IDs 10200 / 10205 (2026-12-17)
Bards' prefabs reference built-in meshes `{fileID: 10200}` (31×: heads, eyes, bellies) and `{fileID: 10205}` (2×: the
torso) besides the usual primitives (10202 Cube … 10209 Plane). From how CharacterRig builds them they are the meshes
`Resources.GetBuiltinResource<Mesh>("Sphere.fbx")` and `("Capsule.fbx")` return, so Kettle maps them to its sphere and
capsule. Correct me if those IDs mean something else.

## MSAA 4× (2026-12-17)
Bards' PC_RPAsset asks for MSAA 4×. SDL3 GPU can resolve multisampled colour but not depth, and it does not sample
multisampled textures, so `_CameraDepthTexture` (water, god rays, SSAO, depth of field, ground fog) would need a separate
non-MSAA depth prepass of every opaque — roughly 400 more draws a frame. Kettle renders without MSAA for now (the asset's
value is read and ignored). Options later: the depth prepass (costs CPU), or a post-process edge AA in the final pass.
**Update (second run):** done with the depth prepass — MSAA 4× is on as the asset says (~570 more draws, 2–4 ms on this
laptop); `--msaa 1` turns it off. Transparents draw at one sample over the resolved colour.

## M10 — XR (second run)
- **No headset here.** Everything was checked against Kettle's own mock runtime. The first real-headset run should be
  yours: Quest over Link with Meta's runtime (installed on this laptop) or SteamVR, `--xr`, Release build.
- **SDL bug worked around:** `SDL_DestroyGPUXRSwapchain` (SDL main, Dec 2026) treats its texture containers as textures
  and crashes; Kettle doesn't call it (destroying the session frees the swapchains). Worth reporting upstream.
- **90 Hz needs instanced stereo.** Two eyes cost ~21 ms (Release) because every object is drawn once per eye. SDL GPU
  has no multiview, so the plan is a two-layer render target with SV_RenderTargetArrayIndex from the vertex shader and
  per-eye matrices in the shader includes (Bards' shaders already go through Kettle's stand-in includes). Decided:
  build it after the UI and terrain milestones unless you want VR first.
- **Debug vs Release:** headless timings in STATUS are Debug unless they say Release; Release is 2–4× faster on the CPU.
