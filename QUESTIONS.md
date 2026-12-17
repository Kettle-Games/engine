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
