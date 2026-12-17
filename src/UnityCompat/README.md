# UnityCompat — the Unity-shaped API over the Kettle engine

Only what Bards uses. One folder per area; each area is owned by one author at a time:

| Folder | Namespaces / types |
|---|---|
| `Core/`, `Engine/`, `SceneManagement/` | Object, GameObject, Component, Behaviour, MonoBehaviour, ScriptableObject, Transform, Time, Application, Debug, Gizmos, attributes, coroutines, LayerMask, scenes; `Kettle.Compat` internals (player loop, lifecycle, registries, Instantiate) |
| `Math/` | Vector*, Quaternion, Matrix4x4, Mathf, Color, Rect, Bounds, Plane, Random, AnimationCurve, Gradient |
| `Graphics/` | Mesh, Material, Shader, Texture*, Sprite, Renderer family, Camera, Light, Terrain, particles, Graphics, Screen, `UnityEngine.Rendering(.Universal)` |
| `UI/` | RectTransform, Canvas, CanvasGroup, `UnityEngine.UI`, `TMPro`, `UnityEngine.EventSystems`, Font, IMGUI stubs |
| `Physics/` | Collider family, Rigidbody, Physics, RaycastHit, PhysicsMaterial |
| `Audio/` | AudioSource, AudioClip, AudioListener, AudioSettings, filters, Microphone |
| `Input/` | `UnityEngine.InputSystem.*`, legacy `Input`, InputSystemUIInputModule |
| `Net/` | `Unity.Netcode`, `Unity.Collections`, `Unity.Services.*`, `Unity.Profiling` |
| `Shared/` | partial skeletons of types several areas reference |

Rules: types that several areas use are `partial`; add members to another area's type in your own
folder (`<Type>.<Area>.cs`). Unimplemented API logs once with `Kettle.Log.NotYet("Type.Member")`.
Built-in components react to being enabled/disabled through `OnEngineEnable` / `OnEngineDisable` /
`OnEngineDestroy` (internal virtuals on Component; `EngineEnabled` returns the component's own enabled
flag), and copy themselves for Instantiate via `CopyTo` (default: all fields, arrays cloned, references
inside the instantiated hierarchy remapped).
