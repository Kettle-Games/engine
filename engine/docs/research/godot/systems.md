# Godot runtime systems: what Kettle should copy, avoid and beat

Source: Godot master at `scratchpad/src/godot` (MIT). Every path below is relative to that tree. Kettle comparisons use `origin/next` (`src/Kettle.Physics`, `Kettle.Audio`, `Kettle.Input`, `Kettle.Animation`, `docs/Core.md`).

---

## 1. Physics (modules/jolt_physics, CharacterBody3D, interpolation)

### How it works
- **Server shape.** `jolt_physics_server_3d.cpp` implements Godot's RID-based `PhysicsServer3D` on top of Jolt. Each `JoltSpace3D` (`spaces/jolt_space_3d.cpp`) owns one `JPH::PhysicsSystem`. `step()` runs `_pre_step` (flush pending bodies, then call `pre_step` on active bodies), calls `physics_system->Update(step, 1, temp_allocator, job_system)` once with **one collision step**, then runs `_post_step` (contact listener flush, area events).
- **Layers and masks (the clever part).** `spaces/jolt_layers.cpp` interns each distinct `(collision_layer:uint32, collision_mask:uint32)` pair into a 13-bit Jolt `ObjectLayer`. The top 3 bits hold a broad-phase layer: `BODY_STATIC`, `BODY_STATIC_BIG`, `BODY_DYNAMIC`, `AREA_DETECTABLE`, `AREA_UNDETECTABLE`. `ShouldCollide` decodes both, then tests `(a.layer & b.mask) || (b.layer & a.mask)`. A hard-coded 8x8 broad-phase matrix stops static-vs-static and area-vs-static-only pairs before narrow phase. This gives users 32 arbitrary layers with independent masks per object while keeping Jolt's fast table filters. `BODY_STATIC_BIG` keeps huge static bodies (world boundary, terrain) out of the static tree so they don't bloat it.
- **Deferred body add.** Bodies queue into `pending_objects_awake` and `pending_objects_sleeping`. `flush_pending_objects()` calls `AddBodiesPrepare` and `AddBodiesFinalize` in batch, under a mutex because queries can trigger it. Shape changes also batch: `_enqueue_shapes_changed` in `objects/jolt_shaped_object_3d.cpp` rebuilds a body's compound at most once per step, using `StaticCompoundShape` or `MutableCompoundShape` depending on the body.
- **Areas = sensors + contact listener.** `spaces/jolt_contact_listener_3d.cpp` records overlaps on Jolt's worker threads, then `_flush_area_body_events` dispatches them on the main thread after the step. Exits go out before enters (comment at line 457). It also has a "shape shifted" fix for when SubShapeIDs get reused after a compound rebuild (lines 375, 393). Area gravity, damping overrides and wind are applied in `pre_step`.
- **Kinematic bodies** use `MoveKinematic(target, rot, step)` (`jolt_body_3d.cpp:184`), so they push dynamics with correct velocity.
- **Threading.** `spaces/jolt_job_system.cpp` adapts Jolt's job system onto Godot's `WorkerThreadPool`, with a fixed free list of jobs and a 32 MiB temp allocator (`jolt_temp_allocator.cpp`).
- **Tuning** is exposed in project settings (`jolt_project_settings.cpp`): 10 velocity and 2 position iterations, 0.02 m penetration slop, 0.02 m speculative distance, enhanced internal-edge removal on by default for simulation and motion queries, max_bodies 10240.

### CharacterBody3D (`scene/3d/physics/character_body_3d.cpp`, 968 lines)
`move_and_slide` is built on the server's `body_test_motion`. Jolt implements that in `spaces/jolt_physics_direct_space_state_3d.cpp:871` as depenetration ("recover": 4 iterations, 40% per iteration), then a cast, then collide. The rules on top are good and battle-tested. Floor, wall and ceiling are classified against `up_direction` and `floor_max_angle`. It handles floor snap, `floor_stop_on_slope`, `floor_constant_speed`, `floor_block_on_wall`, moving-platform velocity inheritance (with an ObjectDB lifetime check for freed platforms), wall-normal averaging ("wall normals cancel out to floor support", line 594), and `max_collisions = 6`.

### Weak or painful
1. **No step climbing.** `grep stair|step_height` in `character_body_3d.*` finds nothing. Every Godot 3D game writes its own stair stepper. Jolt's `CharacterVirtual` is compiled (`SCsub:55`) and has `WalkStairs` and `StickToFloor`, but it is not exposed.
2. **Shape cast is a binary search** (`_cast_motion_impl`, lines 59 to 173): 4 to 16 bisection steps of full `CollideShape` per candidate body, done to match Godot Physics' "safe/unsafe fraction" semantics. Jolt's native `CastShape` would be one call. This is pure compatibility cost.
3. **Compatibility shims everywhere.** Damping order is emulated (`jolt_body_3d.cpp:154`). Locking all axes is unsupported (`:218`). Center of mass and inertia can't be read outside a space (`:712-732`). Custom solver bias is ignored (`jolt_shape_3d.cpp:90`). Godot keeps two physics engines behind one API, and the abstraction drags Jolt down to the common denominator.
4. `move_and_slide` itself starts with "Hack in order to work with calling from _process as well as from _physics_process" (line 44). It guesses which delta to use.
5. One collision step per update, no substepping knob for fast or stacked bodies.

### Physics interpolation
`scene/main/scene_tree_fti.cpp` (811 lines) plus `core/math/transform_interpolator.cpp`. The scene tree tracks only Node3Ds whose transform changed during a tick, and interpolates between previous and current at render time. Users must call `reset_physics_interpolation()` after a teleport, or the object visibly sweeps across the map. It is opt-in per project (`physics_interpolation_mode` per node). It came late (4.4), and camera/2D quirks mean many users leave it off and get jitter on high-refresh monitors.

### Kettle should
- **Copy** the (layer, mask) interning in `jolt_layers.cpp`. Kettle's current scheme (`Layers.Make`: 5 bits of Unity layer + trigger/moving/no-collide flags, 256 object layers, 2 broad-phase layers) can't express per-object masks. Godot's encoding is cheap and general. Add a `STATIC_BIG` broad-phase layer for terrain.
- **Copy** batched body add and once-per-step compound rebuild. **Copy** the buffered sensor events dispatched on the main thread after the step, with exits before enters. Kettle has no trigger callbacks today. When they arrive, do it this way.
- **Beat them:** ship a first-class `CharacterController` on Jolt `CharacterVirtual`, with stairs, stick-to-floor, slope limit and platform riding out of the box. Keep Godot's well-tested floor/wall/ceiling *state API* names (`IsOnFloor`, `FloorNormal`, `PlatformVelocity`, `RealVelocity`) because they are a good UX.
- **Don't** abstract over multiple physics engines. Expose Jolt's native shape cast, and add substeps as a per-world setting.
- **Interpolation on by default** for rendered transforms of dynamic bodies and character controllers. Auto-reset when a transform is *set* rather than simulated (a teleport is detected, not demanded). This removes a whole class of Godot forum posts.

### godot_physics_2d (brief)
A SAT solver with a BVH broad phase (`godot_collision_solver_2d_sat.cpp`, `godot_broad_phase_2d_bvh.cpp`). It is stable for 2D and has zero TODOs, but the community largely recommends Box2D or Rapier extensions for heavy stacking. If Kettle ever does 2D, use Box2D v3 (MIT) rather than writing a solver, as `Core.md` already plans.

---

## 2. Audio (servers/audio/audio_server.cpp, scene/audio, modules/interactive_music)

### How it works
- **Pull model.** The driver thread calls `AudioServer::_driver_process`, which calls `_mix_step()` per `buffer_size` block (`audio_server.cpp:131`). Per playback it mixes into a temp buffer with a **64-frame lookahead** (`LOOKAHEAD_BUFFER_SIZE`, `audio_server_constants.h`). If a stream ends or stops abruptly, it applies a 0.94^n exponential fade to the lookahead samples (lines 206 to 223), so there are no clicks.
- **Lock-free playback list.** `AudioStreamPlaybackListNode` (`audio_server.h:126-160`) is a clear, documented state machine: PLAYING, then FADE_OUT_TO_PAUSE or FADE_OUT_TO_DELETION, then AWAITING_DELETION. The state is atomic. Per-bus volumes live in an `AudioStreamPlaybackBusDetails` struct that the main thread swaps **by atomic pointer replacement**. Old structs go to a graveyard and are freed on the main thread ("allocation and deallocation are not realtime-safe"). Volume changes are lerped across the block from `prev_bus_details` to the new values, so they don't zipper.
- **Buses.** Named buses with send, solo, mute, bypass and an effect chain per channel. A playback can feed up to 6 buses × 4 channel pairs (`MAX_BUSES_PER_PLAYBACK`, `MAX_CHANNELS_PER_BUS`). Effects are `AudioEffectInstance::process(src, dst, frames)`.
- **Players.** `AudioStreamPlayerInternal` handles `max_polyphony` by stopping the oldest playback (`audio_stream_player_internal.cpp:93`). `AudioStreamPlayer3D` (981 lines) computes per-listener attenuation (inverse, inverse-square, log), `max_distance`, emission-angle cone with a filter, area reverb sends, a distance high-shelf "air absorption" filter, and doppler from tracked velocity (`:537`, clamped to 1/8 to 8×). It skips volume updates when out of range (`:580`).
- **Interactive music** (`modules/interactive_music/audio_stream_interactive.h`): clips plus a transition table keyed by (from, to). Each entry has from-time (IMMEDIATE, NEXT_BEAT, NEXT_BAR, END), to-time (SAME_POSITION, START, PREVIOUS_POSITION), fade mode (in, out, cross, auto), fade length in beats, an optional filler clip, and auto-advance. Plus `AudioStreamSynchronized` (layered stems) and `AudioStreamPlaylist`. This is a good, small model, similar to Wwise's music switch.

### Weak or painful
- **Main-thread edits take the driver mutex.** `AudioServer::lock()` is `AudioDriver::lock()` (`:1501`). Bus layout changes, effect add/remove and so on block the audio thread, which risks priority inversion and dropouts.
- **3D-specific DSP is hard-coded into the mixer.** `_mix_step_for_channel` has a highshelf filter and the comment "TODO: ... replace all of these hardcoded effects with something a bit cleaner" (`:458`). Two TODOs say the lerp speed isn't buffer-size invariant (`:478`, `:489`). There is a legacy 3.x `mix_callback_list` for video (`:167`). `Spcap` is rebuilt every update (`audio_stream_player_3d.cpp:129` TODO), and there is a "FIXME: Not sure what math should be done here" (`:208`).
- **Latency** is per-driver and opaque. Godot uses SDL only for joypads (`drivers/sdl/joypad_sdl.cpp`); audio goes through bespoke WASAPI, CoreAudio, Pulse and ALSA drivers, each with its own mutex.
- **No sample-accurate scheduling API.** You can't say "play at DSP time T". Beat-synced gameplay has to poll `get_playback_position()` plus `get_time_since_last_mix()` and correct for latency by hand.
- Voice stealing is only per-player and oldest-first. There is no global voice budget or priority/virtual-voice system.

### Kettle should
- **Copy** the lookahead de-click fade, the documented atomic playback state machine, and "swap control struct by pointer, free on main thread". These fit Kettle's no-per-frame-allocation rule.
- Kettle's mixer currently latches control blocks "under a short lock" (`AudioMixer.Commit`). That is fine at 1024-frame blocks, but move to a double- or triple-buffered snapshot swap via `Interlocked.Exchange` so the audio thread never waits. Never let bus or effect topology edits take an audio-thread lock: build the new graph off-thread and swap it in.
- **Beat them:** sample-accurate `PlayScheduled(dspTime)` (Kettle already exposes `DspTime`). Add a global voice budget with priority and distance-based virtualization (voices keep their position but don't render). Ship a transition-table music system modeled on `AudioStreamInteractive`, but with the bar/beat clock *driving the game clock* ("one shared clock", per `Core.md`). Make filters generic per-voice inserts, not mixer special cases.

---

## 3. Input (core/input, drivers/sdl/joypad_sdl.cpp)

### How it works
- `InputMap` holds actions, each with a list of `InputEvent` bindings and one per-action `deadzone` (`input_map.cpp:118`). Matching is `InputEvent::action_match(event, exact, deadzone, &pressed, &strength, &raw)`.
- `Input::_parse_input_event_impl` (`input.cpp:883`) **loops over the entire action map for every event** (`:1088`), calls `event_get_index` for each, then updates per-device state (`ActionState::DeviceState`, up to `MAX_EVENT` bindings) and a cached aggregate.
- Just-pressed and just-released are frame stamps. A press sets `pressed_physics_frame = physics_frames + 1` and `pressed_process_frame = process_frames` (`:1116-1124`). `is_action_just_pressed` compares against whichever frame type is current (`:449`), so a tap is seen once in `_process` and once in the next `_physics_process`. This is a real UX win. `legacy_just_pressed_behavior` is kept for compatibility.
- `get_vector()` (`:586`) applies a **circular deadzone** with inverse-lerp rescaling (good), and takes the deadzone as the average of four actions' deadzones (odd).
- **Accumulated input** (`:1655`) merges consecutive mouse-motion events (`InputEvent::accumulate`). "Agile flushing" flushes mid-frame on some platforms.
- **Joypads.** SDL3 Gamepad API (`joypad_sdl.cpp`), plus Godot's own SDL-format mapping DB (`core/input/gamecontrollerdb.txt`, `godotcontrollerdb.txt`) used only when SDL doesn't handle the device (`mapping_handled`, `:173`). Rumble, motion sensors and the Steam handle come straight from SDL.

### Weak or painful
- **No runtime rebinding persistence or UI.** InputMap is project settings. Every game hand-writes a remap menu, saving, conflict detection and glyph display. That is the most common input complaint.
- **No player/device ownership.** All devices merge into one action state. Local multiplayer means duplicating actions per device (`p1_jump`, `p2_jump`).
- **No interactions or processors.** There is no hold, double-tap, chord, or per-binding invert/scale/curve (Unity's Input System has these). There are no action maps or contexts to enable and disable (menu vs gameplay).
- **String-keyed everything.** `StringName` hash lookups per query, `ERR_FAIL_COND_V_MSG(!has_action(...))` with a `suggest_actions` typo helper (nice, but you only find out at runtime). Every event is a heap `Ref<InputEvent>`, and parsing is O(actions × bindings) per event.
- Deadzone is per action, not per binding or per stick. Stick deadzone shape (radial vs axial) isn't configurable per device.

### Kettle should
- **Copy** the dual frame stamps (process vs physics just-pressed), the circular deadzone with rescale, mouse-motion accumulation, and the SDL3 Gamepad path. Kettle's `ButtonSet` already handles a tap inside one frame via `pendingRelease`, which is better than Godot's.
- **Beat them:** typed action handles (source-generated, so `Actions.Jump.Pressed` is checked at compile time). A reverse index from physical control to the actions bound to it, so each event is O(bindings of that control). Action *maps* you can enable and disable as a stack. Per-player device assignment. Hold, double-tap and chord interactions, and per-binding processors. **Built-in rebinding** with a save file, conflict detection, and the glyph per device family (`PadKind` exists already). That's an editor plus runtime UX win neither Godot nor Unity gives you out of the box without assembly.

---

## 4. Animation (scene/animation, scene/resources/animation.h, scene/3d/*ik*, skeleton_modifier_3d)

### How it works
- **One mixer core.** `AnimationMixer` (2637 lines) is the shared base of `AnimationPlayer` and `AnimationTree`. `_update_caches` builds a track cache keyed by NodePath. `_blend_process` accumulates weighted values per track, and `_blend_apply` writes them out once. Root motion is extracted from a chosen `root_motion_track` into position, rotation and scale accumulators (`animation_mixer.h:332-339`). `RootMotionView` draws it in the editor.
- **Track types** (`animation.h:50`): value, position, rotation, scale (compressible), blend shape, method, bezier, audio, and sub-animation. Interpolation types: nearest, linear, cubic, linear_angle, cubic_angle, makima. Method tracks give animation events. Audio tracks place sounds on the timeline.
- **AnimationTree.** A node graph of blend trees (`animation_blend_tree.cpp`: Add, Blend2/3, OneShot, TimeScale, Seek, Transition, Sub2 and so on), 1D/2D blend spaces (2D uses Delaunay triangulation), and state machines (`animation_node_state_machine.cpp`). Transitions have switch mode (immediate, sync, at-end), advance mode (disabled, enabled, auto), a string **advance_expression**, `xfade_time` plus a `xfade_curve`, `break_loop_at_end` and `reset`. State machine types are ROOT, NESTED and GROUPED.
- **SkeletonModifier3D pipeline** (`skeleton_3d.cpp:352-380`). After animation, the Skeleton backs up poses, runs child modifiers in tree order, and restores the backup next frame, so modifiers never accumulate. There is now a rich modifier set: TwoBoneIK3D, FABRIK3D, CCDIK3D, JacobianIK3D, SplineIK3D, LookAtModifier3D, AimModifier3D, CopyTransform, BoneConstraint, SpringBoneSimulator3D with collision shapes, BoneTwistDisperser, LimitAngularVelocity, RetargetModifier3D. Each has `influence` and `active`. The old `SkeletonIK3D` is deprecated (`skeleton_ik_3d.h:134`).
- **Retargeting** via `BoneMap` plus `SkeletonProfileHumanoid` at import time, and `RetargetModifier3D` at runtime.
- **Tween** (`tween.cpp`, 1006 lines): a fluent, fire-and-forget sequence of tweeners (property, method, callback, interval, subtween, await signal), with parallel/chain, loops, speed scale, time-scale ignore, `bind_node` lifetime, and 12 transition types × 4 ease types.

### Weak or painful
- **Stringly-typed parameters.** `tree.set("parameters/StateMachine/conditions/is_running", true)` and `get("parameters/playback")`. Typos fail silently. Transition `advance_expression` is a string of GDScript-ish code evaluated at runtime.
- **Silent failure.** `animation_tree.cpp:133` has a TODO noting that a tree that becomes invalid at runtime gives the user no way to know.
- **No inertialization.** `grep -i inertiali scene/` finds nothing. Cross-fades only, so blending a pose into a new state costs a full overlapping evaluation.
- **Compatibility baggage.** 3.x library shims (`animation_mixer.cpp:62`). The MAKIMA enum is out of order "until Godot 5" (`animation.h:62`). "TODO: Can we avoid this nonsense by iterating in reverse?" (`:186`). `animation_tree.cpp:1011` still uses AnimationPlayer "for compatibility".
- Values route through `Variant` and NodePath property paths. That is flexible but slow, and makes deterministic and threaded evaluation hard.
- Modifier order equals scene-tree child order, which is implicit and easy to break by dragging a node.

### Kettle should
- **Copy:** the single mixer core under both "player" and "graph"; method/event tracks and audio tracks; transition settings (switch mode, xfade curve, break-loop-at-end, sync); the backup-and-restore modifier pipeline with per-modifier `influence`; the Tween API shape (sequence/parallel, subtweens, await, node-bound lifetime). Kettle's `Tweens.cs` should match this feature list. Spring bones with collision shapes are cheap and very visible; add them early.
- **Beat them:** typed parameters (`anim.Params.Speed = x`, generated from the graph asset) and transition conditions as C# lambdas or typed predicates, not strings. A **live debugger overlay**: current state, transition progress, per-node weights, and errors surfaced in the inspector the moment a graph goes invalid. **Inertialization** as the default transition. An explicit, orderable modifier stack on the skeleton component instead of tree order. Evaluate poses in structs over bone indices (Kettle's `Pose.cs`/`BoneTransform.cs` direction), with no Variant boxing, so jobs can run in parallel.

---

## 5. Navigation (modules/navigation_3d, brief)

- Bakes with Recast (`3d/nav_mesh_generator_3d.cpp`), async on `WorkerThreadPool` (`bake_from_source_geometry_data_async`). Queries run on **Godot's own polygon graph** (`nav_mesh_queries_3d.cpp`), not Detour. Regions merge by rasterizing edges at a map `cell_size`. Avoidance uses RVO2 (`thirdparty/rvo2`, `nav_map_3d.cpp:478`). Links (off-mesh), obstacles and agents are separate objects. Map updates sync once per physics frame through "map iterations".
- **Pain:** the edge-merge rasterization produces long user-facing warnings about cell size mismatch and "more than 2 edges tried to occupy the same map rasterization space" (`nav_map_builder_3d.cpp:149`, `nav_region_3d.cpp:110`). A query before the first sync fails (`nav_map_3d.cpp:52`). Static obstacles ignore vertex Y (`:523`). Users must keep navmesh `cell_size` equal to the map's.
- **Kettle:** when navigation is added, use Recast *and* Detour (zlib licence) with tile-based navmeshes and Detour's tile stitching instead of a custom edge rasterizer. Derive the cell size from one agent profile so there is nothing to mismatch. Make queries valid synchronously after load.

---

## Cross-cutting lessons

1. **Godot's biggest structural cost is its server abstraction plus compatibility.** It shows in the Jolt binary-search cast, damping emulation, legacy just-pressed, 3.x animation libraries and enum ordering. Kettle has one physics engine and no legacy users. Expose Jolt natively and don't promise behavioural parity with an engine we don't have.
2. **Defer and batch, then dispatch on the main thread** is the recurring good pattern: pending bodies, shape rebuilds, sensor events, audio graveyards, navmesh bake tasks. Kettle's "nothing allocates per frame" rule matches it.
3. **Godot's UX gaps are all "every game writes this":** stair stepping, input rebinding with glyphs, typed animation parameters, runtime graph error reporting, teleport-aware interpolation, sample-accurate audio scheduling. These are where Kettle can concretely beat both Godot and Unity for common games.
4. **Copy good names and behaviours, not code paths.** The `CharacterBody3D` state API, the `AudioStreamInteractive` transition table and the `Tween` builder are well-designed surfaces. Their implementations carry baggage. Godot is MIT, so borrowing code is legal with attribution in `THIRD_PARTY.md`. The layer encoding and the de-click fade are worth porting nearly verbatim.
