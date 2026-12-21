# Godot rendering: what Kettle can learn

Source: Godot master at `scratchpad/src/godot` (MIT). Paths below are relative to it. Kettle state checked against `origin/next` (`engine/modules/Render/Kettle.Render/*`).

## 1. Architecture: RenderingServer, RIDs, the render thread

**How it works.** Scene nodes never touch the GPU. They call `RenderingServer` (`servers/rendering/rendering_server.h`, ~3.8k lines of API) with opaque `RID`s. `RenderingServerDefault` (`rendering_server_default.h`) wraps every call in `FUNCn` macros. If the caller is not the server thread, the call is pushed onto a `CommandQueueMT` and returns immediately. RID-creating calls allocate the RID on the caller side first, so they are asynchronous too (`FUNCRIDTEX*`, lines 138-210). RIDs come from `RID_Alloc` (`core/templates/rid_owner.h`): chunked pools with a validator word, so a stale RID is caught, not dereferenced. A frame is `_draw()` (`rendering_server_default.cpp:76`): scene update, canvas update, GPU particles, probes, viewports, end frame.

**Good.** A handle-based server with validated generational IDs is the right shape. It survives bad scripts and makes threading possible. Godot's profiler zones per stage (`GodotProfileZoneGrouped`) are cheap and useful.

**Weak (evidence).**
- The separate render thread is still not production-ready. `main/main.cpp:3572` prints *"The separate rendering thread feature is experimental… it can lead to project crashes or instability… set thread_model to 'Safe'."* The default is `RENDER_THREAD_SAFE` (`main.cpp:2791`), which means the "server" runs on the main thread.
- Any getter is a full sync. `MAIN_THREAD_SYNC_WARN` (`rendering_server_default.h:130`) exists because users hit it ("causing RenderingServer synchronizations on every frame"). The API is a huge flat command surface where reads are traps.
- Every feature is written twice: once as a server call, once as a node property that forwards to it.

**Kettle should.** Keep the direct C# object model (components own GPU handles). Don't build a command-queue server. The gain Godot hoped for (render thread) hasn't shipped stably in 4+ years. If Kettle wants parallelism, follow Godot's later, more successful direction: pure data extraction on the main thread into flat, pre-sized arrays (Godot's `PagedArray<InstanceBounds>` SoA in `renderer_scene_cull.h:202-360`), then record on a job. Use generation-checked handles (`struct Handle(int index, int gen)`) for GPU resources so a destroyed texture never crashes the draw.

## 2. RenderingDevice, render graph, backends

**How it works.** `RenderingDevice` (`rendering_device.cpp`, 10.5k lines) is Godot's own SDL_GPU equivalent over `RenderingDeviceDriver` implementations: Vulkan (`drivers/vulkan/rendering_device_driver_vulkan.cpp`, 7.6k), D3D12 (6.7k), and a native Metal driver (`drivers/metal/`, with Metal 3 and Metal 4 paths). Draw/compute lists are recorded into `RenderingDeviceGraph` (`rendering_device_graph.cpp`, 2.9k). At `end()` (line 2634) it topologically sorts commands by detected resource hazards and reorders them, grouping same-type work by level. It then emits only the barriers each level needs (`_group_barriers_for_render_commands`, line 1397).

**Good.** The renderer code writes "immediate-mode" calls and the graph adds the sync. Debug escape hatches are cheap and excellent: `GODOT_RG_REORDER=0` and `GODOT_RG_FULL_BARRIERS=1` env vars (`rendering_device.cpp:136-180`) turn a suspected sync bug into a yes/no test.

**Weak.** Large and fragile. Secondary command buffers are off because they cause *"strange issues with certain IHVs that have yet to be understood"* (`rendering_device.cpp:150`). Buffer barriers stay enabled only because of an unexplained driver issue (`rendering_device_graph.h` header comment). Three hand-written backends, each 6-8k lines, is a full-time team.

**Kettle should.** Let SDL3 GPU own barriers and backend translation. That is Kettle's biggest structural advantage: Godot spends ~25k lines on what SDL gives for free. Kettle's `RenderGraph.cs` is the right level: pass culling, transient allocation, per-pass GPU timing. Copy the *debug switches* idea:
- `--rg-no-cull` to run every pass.
- `--rg-serial`, a no-aliasing mode that gives each transient its own texture.
- A per-pass "dump inputs/outputs to PNG" switch for headless verification.
- An `--gpu-validation` flag that turns on SDL's debug mode plus the D3D12/Vulkan validation layers.

## 3. Shader compile stutter: Godot's best recent work

**How it works.**
1. **Ubershader fallback.** Each scene pipeline key has an `ubershader` bit. Specialization state (soft shadows, projectors, multimesh flags, fog mode, sample counts; `scene_shader_forward_clustered.h:101-137`) is packed into a struct. The ubershader reads it from push constants. The specialized pipeline uses Vulkan specialization constants. At draw time (`render_forward_clustered.cpp:506-545`) the renderer asks for the specialized pipeline first. If it's not compiled yet, it falls back to the ubershader with culling disabled and the cull mode passed as a constant. It never blocks.
2. **Background compilation at load.** `PipelineHashMapRD` (`renderer_rd/pipeline_hash_map_rd.h`) queues `WorkerThreadPool` tasks keyed by a hash. When a mesh surface gets a material, `_mesh_compile_pipelines_for_surface` (`render_forward_clustered.cpp:4818`) enumerates every pass (depth, colour, shadow, motion vectors, multiview…) and precompiles their ubershader pipelines.
3. **Stats.** Compilations are counted by source: `PIPELINE_SOURCE_CANVAS/MESH/SURFACE/DRAW/SPECIALIZATION` (`rendering_server_enums.h:91`). A "DRAW" count above zero means a hitch the user can see, and it's exposed as a performance monitor.
4. **Caches.** There is a driver pipeline cache in `user://vulkan/pipelines.*.cache`, saved incrementally in chunks on a worker (`rendering_device.cpp:8850-8920`). Compiled shader blobs are cached by SHA-256 of engine version + source + defines (`shader_rd.cpp:176-190`, `_save_to_cache`).
5. **Export-time shader baker** (`editor/export/shader_baker/`, per platform). It exists because runtime SPIR-V → DXIL via Mesa NIR (`drivers/d3d12/rendering_shader_container_d3d12.cpp:334-387`) and SPIR-V → MSL were too slow on first run.

**Weak.** The fix grew from years of user pain, and it added a parallel code path. Driver bugs force it off on Adreno (`disable_ubershaders`, `rendering_device_driver_vulkan.cpp:753`: *"ubershaders with a lot of constant literals crash the compiler"*). PowerVR needs a global mutex around shader and pipeline creation (`:762`).

**Kettle should.** SDL3 GPU has no specialization constants, and pipeline creation is a single blocking call. So the plan is:
- Keep the variant space tiny and enumerable. A pipeline key is (shader, vertex layout, pass kind, blend/cull/depth state, target formats). Kettle's `Pipeline = (alpha?2:0)+(doubleSided?1:0)` style is exactly right. Feature toggles that Godot specializes (fog mode, soft-shadow taps, light counts) should be uniform branches; they're coherent across a draw, so they're nearly free on modern GPUs.
- **Create every pipeline a material can need when the material/mesh loads, on a worker,** as Godot does in step 2. Never at draw. If one is missing at draw time, skip the draw for that frame (or use a flat "loading" pipeline) and increment a `pipelines compiled late` counter. Show that counter in the profiler overlay, and fail the headless check if it's non-zero after warm-up.
- Compile HLSL → SPIR-V/DXIL/MSL offline in the build (Kettle already ships `.spv`/`.key` files). That is Godot's shader baker, from day one.
- Check whether your SDL version exposes a pipeline-cache blob. If it doesn't, rely on driver disk caches, and record first-run load hitches as a known cost.
- Keep a per-vendor `DriverQuirks` struct filled at device creation, like Godot's `DriverWorkarounds` (`rendering_device_commons.h:1054`, `_check_driver_workarounds` at `rendering_device_driver_vulkan.cpp:701`). Log it at startup. Expect to need it.

## 4. Three renderers: why, and what it costs

Forward+ (`forward_clustered/`, 7.8k lines + shaders) targets desktop. Mobile (`forward_mobile/`, 5.9k) uses subpasses and per-object light lists instead of clusters (`render_forward_mobile.cpp:2527`, `shader_count_for(omni_light_count)`), with fallbacks when post-effects break the subpass chain (`:904-909`). Compatibility (`drivers/gles3/`, **40k lines**, a whole second renderer) targets GL ES 3 / WebGL2 / old hardware.

**Cost, from the source.** Features are fragmented, and the user sees it in node warnings:
- *"GeometryInstance3D transparency is only available when using the Forward+ renderer."* (`scene/3d/visual_instance_3d.cpp:550`)
- *"VoxelGI nodes are not supported when using the Compatibility renderer yet"* (`voxel_gi.cpp:548`)
- Projector textures, particle trails, sub-emitters, SSS, transmittance: `drivers/gles3/storage/material_storage.cpp:3178-3190` and `particles_storage.cpp:303-707`.

The same scene looks different per renderer. Bugs are triaged three times. A second shader backend (`shader_gles3.cpp` with GL program binaries) and a second set of driver workarounds (Adreno 3xx particles disabled, `gles3/storage/config.cpp:231`) come with it.

**Kettle should.** Keep one pipeline with quality *tiers* that add or drop passes (`Quality.cs` already does this). Make it a rule that no tier changes what a material means. Low turns off bloom and shadows-far, but a material's look and its alpha handling are identical everywhere. If web/old-GPU support is ever needed, solve it at the SDL GPU level (or skip the platform), never with a second renderer.

## 5. Shading language, materials, visual shaders

**How it works.** `shader_language.cpp` (12.3k lines) is a GLSL-like language with typed `shader_type spatial|canvas_item|particles|sky|fog`, `render_mode` flags, and entry points `vertex()`, `fragment()`, and **`light()`**. `shader_types.cpp` declares the built-ins per stage (`ALBEDO`, `ROUGHNESS`, `NORMAL_MAP`, `EXPOSURE`, `IN_SHADOW_PASS`…) and ~45 render modes (`blend_*`, `cull_*`, `unshaded`, `diffuse_toon`, `specular_toon`, `shadows_disabled`, `alpha_to_coverage`…). `shader_compiler.cpp` (1.7k) emits GLSL that is pasted into the engine's uber scene shader at `#MATERIAL_UNIFORMS`, `#GLOBALS`, `#CODE : VERTEX/FRAGMENT/LIGHT` (`shaders/forward_clustered/scene_forward_clustered.glsl:122,449,1316`). The compiler records `uses_*` flags (`scene_shader_forward_clustered.cpp:61-85`) so the engine knows whether a shader writes alpha, uses screen textures, needs tangents, and so on. There are also global uniforms, per-instance uniforms, `#include` via `.gdshaderinc` (`shader_preprocessor.cpp`), and real warnings (`shader_warnings.h`: unused uniform/varying, float comparison, device limit exceeded). `StandardMaterial3D` generates shader text from its flags, caching by `MaterialKey` (`scene/resources/material.h:359`), with an editor "Convert to ShaderMaterial" option. Visual shaders are a separate module of **~26k lines** (`modules/visual_shader/`).

**Good, worth copying.**
- The *surface-function contract*: users write only "what is the albedo, roughness, normal, emission, alpha", and the engine owns lighting, shadows, fog and passes. The shadow/depth/motion passes are generated automatically from the same source.
- A **custom `light()` hook** per material. This is what makes toon, ramp and rim lighting easy, which matters directly for stylised games.
- `uses_*` reflection that drives pass setup (needs depth prepass, needs screen copy).
- Shader warnings and per-instance uniforms (colour tint without a new material).

**Weak.** It's a whole language to maintain, it's not HLSL, and tools and LLMs know it poorly. The three renderers each need to support it. Visual shaders are a big parallel system that mostly duplicates the text one.

**Kettle should.** Keep HLSL with the ShaderLab-ish wrapper. Define a Godot-style surface contract in Kettle's includes: `void Surface(inout SurfaceInput i, inout SurfaceOutput o)` plus an optional `float3 Light(LightInput l, SurfaceOutput o)` override. Kettle then generates lit, shadow, depth and instanced/skinned variants from one file. Add `instance` properties (per-renderer overrides in the instance buffer) and global shader properties. Do the "uses_*" analysis by reflection on the compiled DXIL/SPIR-V bindings rather than parsing. Skip visual shaders. A small node *graph for materials* could come much later; a great live-edit text editor with inline errors and a material preview ball beats both engines' UX for far less work.

## 6. Lighting and shadows

- **Clustered lights** (`cluster_builder_rd.cpp`, `shaders/cluster_render.glsl`, `cluster_store.glsl`). Light, decal and probe proxy meshes are rasterised into a 32-px tile grid with depth-bit masks, and a compute pass stores the per-cluster bitfields. Max elements are set by project settings. Kettle's CPU clusters (16×9×24, `SceneRenderer.Lights.cs`) are fine up to a few hundred lights. The GPU rasteriser is only worth it for many spot lights and decals.
- **Shadow atlas** for omni/spot: 4 quadrants, each subdivided to a project-configurable count, LRU by tick (`storage_rd/light_storage.h:408-442,694-710`). Lights get bigger cells by screen size. The idea is worth copying; the settings UX isn't (users must tune quadrant subdivisions by hand). Kettle should pick cell sizes automatically by screen coverage with a budget.
- **Directional**: up to 4 PSSM splits, a "pancake" near-plane extension, texel-snapped stabilisation, and optional split blending (`renderer_scene_cull.cpp:2197-2381`). Copy all of this; it's standard and Kettle's cascades should already match it.
- Godot's soft shadows (PCSS) and sample counts are specialization constants (section 3). For Kettle, keep 1-2 filter modes as tier settings.

## 7. GI, environment, post

- **GI**: VoxelGI (baked voxel cone tracing), SDFGI (runtime cascaded SDF, `environment/gi.cpp`, 4.3k), LightmapGI (GPU path-traced baker, `modules/lightmapper_rd`, 2.5k + 2.2k node). Three GI systems with different bugs; SDFGI in particular has leaks and is expensive. For a stylised, one-pipeline engine, the right order is: sky-ambient (SH from the sky, done every frame) plus SSAO. Then, if a game needs it, lightmaps baked on the GPU, reusing the same GPU path-trace approach. Skip voxel and SDF GI.
- **Sky** (`environment/sky.cpp`): sky shaders plus a radiance cubemap with roughness mips. `SKY_MODE_AUTOMATIC/QUALITY/INCREMENTAL/REALTIME` (enum at `rendering_server_enums.h:626`) time-slices updates across frames. Copy *incremental* radiance updates for day/night cycles.
- **Fog**: depth/height fog plus a volumetric froxel fog with `fog` shader type (`environment/fog.cpp`). Kettle's ground fog is already specialised; a simple froxel fog is a later tier.
- **Tonemap**: Linear/Reinhard/Filmic/ACES/AgX (`rendering_server_enums.h:686-690`). Glow has 5 blend modes. Offer one good default (AgX-like), plus exposure and white point. Don't expose five tonemappers.
- **Post/AA** (`renderer_rd/effects/`): TAA, FSR1, FSR2, SMAA, MetalFX, SSAO/SSIL/SSR (`ss_effects.cpp`), DOF, luminance/auto-exposure, VRS. Kettle already has TAA, EASU/RCAS (FSR1), DOF and bloom. Add SMAA or FXAA as the non-temporal option for stylised looks; TAA smears outlines and flat shading.

## 8. Particles, MultiMesh, culling, LOD, 2D

- **GPU particles** (`storage_rd/particles_storage.*`, `shaders/particles.glsl`). The process step is a compute shader generated from a `particles` shader or the `ParticleProcessMaterial`. It has trails, sub-emitters, attractors, SDF/heightfield collision, sort buffer and frame history for interpolation. CPUParticles is a second whole system kept for compatibility. Kettle should have one GPU compute particle system with a fixed, data-driven module list (spawn, forces, colour/size over life, collide with depth buffer). Depth-buffer collision is cheaper and simpler than Godot's SDF/heightfield bakes.
- **MultiMesh**: a flat transform/colour/custom buffer per instance with a specialization bit. Copy it as Kettle's instancing API; it already exists in `SceneRenderer.Instancing.cs`.
- **Culling**: DynamicBVH indexers for queries, plus SoA AABB arrays culled in threaded chunks (`renderer_scene_cull.cpp:1222`, `.h:202-360`). Occlusion is CPU raycasting with Embree against *baked* `OccluderInstance3D`s into a CPU HZB (`modules/raycast/raycast_occlusion_cull.cpp`). Users must place and bake occluders. A GPU depth-pyramid test against last frame's depth would need no authoring and be better UX; that's a realistic small-team target.
- **LOD**: automatic mesh LODs generated at import with meshoptimizer (`scene/resources/3d/importer_mesh.cpp:571-776`) and picked by screen-space error (`mesh_surface_get_lod`, `render_forward_clustered.cpp:1133`). It's zero-authoring, and the best UX in Godot's renderer. **Copy exactly** (meshoptimizer is MIT). Visibility ranges (HLOD) with margins and fade modes (`renderer_scene_cull.h:459-463`) are also simple and worth copying.
- **2D** (`renderer_canvas_render_rd.cpp`): batched instance data per item, with SDF from light occluders, 2D lights and shadows. Kettle's UI renderer can be the sprite batcher later.

## 9. Device lost and robustness

Vulkan device loss is fatal: `CRASH_NOW_MSG("Vulkan device was lost…")` (`rendering_device_driver_vulkan.cpp:3357`). First it prints `VK_EXT_device_fault` info (`:7037`) and **breadcrumbs**: markers written by `vkCmdFillBuffer` into a host-visible ring, with `--accurate-breadcrumbs` adding full barriers (`:6974-7032`, `:7117-7161`). D3D12 has `// TODO: Implement via DRED.` (`rendering_device_driver_d3d12.cpp:5897`). Startup falls back between drivers: D3D12 ↔ Vulkan → OpenGL → ANGLE (`platform/windows/display_server_windows.cpp:8338-8554`).

**Kettle should.**
- Write a frame breadcrumb (frame number + pass index) before each graph pass, through a tiny copy into a mapped buffer, and log the last completed pass on device loss. The graph already knows pass names. Enable D3D12 DRED and Aftermath-style markers in debug builds.
- On device loss, attempt **recreate**: destroy and recreate the SDL GPU device, then re-upload from the asset database (Kettle has stable IDs and the source data). If that fails, save the editor state and show a clear dialog. Godot crashes; this is a cheap robustness win.
- At startup, try the preferred backend and fall back to the other (D3D12 ↔ Vulkan) when creation or the first frame fails. Persist the choice, and allow `--gpu=vulkan|d3d12`.

## 10. What a small team can realistically match, and where to beat them

**Match:**
- Clustered forward (have).
- 4-cascade stabilised shadows plus an auto-sized local-shadow atlas.
- Sky ambient + SSAO.
- TAA/FSR1 (have) + SMAA.
- GPU particles with depth collision.
- Instancing.
- Import-time auto-LOD + visibility ranges.
- A GPU HZB occlusion test.
- Offline-compiled shaders.
- Load-time pipeline creation with a "late compile" counter.

**Beat on UX:**
- One renderer: no "not supported in this renderer" warnings, ever.
- A live material/shader editor with HLSL errors inline and hot reload.
- Profiler panels using the per-pass GPU ms Kettle's `RenderGraph` already measures.
- A one-click "why is this slow" frame view (pass list, draw counts, late pipelines).
- Automatic shadow budgets instead of atlas quadrant settings.
- Authoring-free occlusion.
- A recoverable device-lost path.

**Skip:**
- A render-thread command-queue server.
- Hand-written backends and a barrier graph (SDL does both).
- A second compatibility renderer.
- Visual shaders.
- VoxelGI/SDFGI.
- Five tonemappers.
