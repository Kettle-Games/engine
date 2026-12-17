# Questions for the user

Decisions made while the user was away, each with the choice taken. Newest at the bottom.

- **XR and SDL3 GPU** (2026-12-17): SDL3 GPU (3.4+) creates OpenXR-capable devices itself
  (`SDL_PROP_GPU_DEVICE_CREATE_XR_*` device properties, `SDL_openxr.h`: SDL makes the XrInstance /
  session and XR swapchains for its D3D12/Vulkan device). The ppy.SDL3-CS binding exposes the
  device-creation properties; the session/swapchain functions may need a small P/Invoke of our own.
  So: **stay on SDL3 GPU**, no backend switch. Revisit at M10 if that path falls short.
