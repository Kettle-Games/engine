// Skeletons of types several compat areas reference. Each type is `partial`: the owning area
// (see src/UnityCompat/README.md) adds the real members in its own folder; another area that
// needs an extra member adds it in a file named <Type>.<Area>.cs inside its own folder.
namespace UnityEngine
{
    public sealed partial class Mesh : Object { }                       // Graphics
    public partial class Material : Object { }                          // Graphics
    public sealed partial class Shader : Object { }                     // Graphics
    public partial class Texture : Object { }                           // Graphics
    public sealed partial class Texture2D : Texture { }                 // Graphics
    public partial class RenderTexture : Texture { }                    // Graphics
    public sealed partial class Sprite : Object { }                     // Graphics
    public partial class Renderer : Component { }                       // Graphics
    public sealed partial class Camera : Behaviour { }                  // Graphics
    public sealed partial class TerrainData : Object { }                // Graphics (TerrainCollider reads heights)
    public sealed partial class Terrain : Behaviour { }                 // Graphics
    public partial class RectTransform : Transform { }                  // UI
    public sealed partial class Canvas : Behaviour { }                  // UI
    public sealed partial class Font : Object { }                       // UI
    public partial class Collider : Component { }                       // Physics
    public sealed partial class AudioClip : Object { }                  // Audio
}

namespace UnityEngine.EventSystems
{
    public abstract partial class UIBehaviour : MonoBehaviour { }       // UI
    public abstract partial class BaseInputModule : UIBehaviour { }     // UI (InputSystemUIInputModule: Input area)
}
