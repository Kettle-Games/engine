# Kettle.Physics

Jolt Physics (through JoltPhysicsSharp) behind a small engine-side API, `PhysicsWorld`. The Unity-facing
layer (`Collider`, `Rigidbody`, `Physics`, `PhysicsSystems`) is in `src/UnityCompat/Physics`.

- `PhysicsWorld` creates bodies, sets the layer collision matrix, steps, and runs queries (ray, shape cast,
  shape overlap) into a reusable `Hits` buffer. Queries filter through an `IHitFilter` and do not allocate.
- `Shapes` builds the Jolt shapes (box, sphere, capsule, convex hull, triangle mesh, height field, compound);
  `QueryShapes` caches the query shapes by size.
- Object layers: bits 0-4 are the Unity layer, then 32 = trigger, 64 = moving, 128 = no collision.
  Two broad-phase layers, static and moving.

`projects/bards/tools/PhysicsCheck` builds small scenes through the compat layer and checks the results against Unity's
documented behaviour (`dotnet run --project projects/bards/tools/PhysicsCheck`).

## Deliberate differences from Unity (PhysX)

Bards does not depend on any of these. Each is the simpler option.

- **No trigger or collision callbacks.** `OnTriggerEnter/Stay/Exit` and `OnCollisionEnter/Stay/Exit` are not
  sent (Bards defines none). Triggers are query-only bodies: they are found by queries but never collide.
- **A trigger under a Rigidbody gets its own body.** It is a static sensor that follows its transform when it
  moves (at the next step or `Physics.SyncTransforms`), not a sub-shape of the rigidbody's compound shape.
- **`Physics.IgnoreCollision` works per body pair.** Ignoring two colliders makes every collider of their two
  bodies ignore each other. In Bards each body has a single collider, so this is the same thing.
- **Friction and bounce combine the Jolt way.** Friction is the geometric mean of the two materials and bounce
  is the larger value. `PhysicsMaterial.frictionCombine` and `bounceCombine` are stored but not used. A
  frictionless material (like Bards' `Player.physicMaterial`) still gives zero friction, the same as Unity's
  Minimum.
- **Contact offset.** Jolt uses one speculative contact distance (0.01, Unity's default `defaultContactOffset`)
  and a penetration slop of 0.005. Bodies settle about 5 mm into what they rest on. `Collider.contactOffset`
  is stored and not used.
- **Queries see transforms as of the last step.** This is Unity's behaviour with `autoSyncTransforms` off
  (Bards' setting): a collider moved through its Transform reaches the physics world at the next fixed step or
  `Physics.SyncTransforms()`. New, changed, enabled or disabled colliders are seen at once. Turning on
  `Physics.autoSyncTransforms` syncs before every query.
- **Layer changes.** Queries check each collider's GameObject layer when they run. The simulation uses the layer
  the body had when it was created, so a layer change is not seen by the simulation until the collider is
  rebuilt (by changing a setting, or disabling and re-enabling it).
- **Mesh colliders read their mesh when `sharedMesh` is set** (and when they are enabled or rebuilt). Later edits
  to the same Mesh are not picked up. A convex MeshCollider whose mesh can't be made into a hull falls back to
  its bounding box.
- **Sweep normals.** On convex shapes, a sweep reports the contact normal. On meshes and terrain it reports the
  face normal at the hit point, as PhysX does. A sweep that starts inside a collider reports distance 0, point
  zero and normal `-direction` in the All/NonAlloc variants, and is skipped by the single-hit variants.
- **"Infinite" distances are 20,000 units.** Hit fractions stay precise; Bards' world is far smaller.
- **`RigidbodyInterpolation.Extrapolate` interpolates.**
- **One hit per collider.** RaycastAll/NonAlloc and the sweep All/NonAlloc variants return the nearest hit on
  each collider (a ray through a mesh crosses several triangles). Results are not sorted, as in Unity.
- **Not implemented:** joints, CharacterController, cloth, `TerrainCollider.ClosestPoint`, setting
  `Rigidbody.centerOfMass` and `inertiaTensor`, `RaycastHit.textureCoord` (these members log a `not yet:` line).
  `RaycastHit.triangleIndex` is always -1.
