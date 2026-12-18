using System;
using System.Collections.Generic;
using System.IO;
using Kettle.Assets;

namespace Kettle.Formats
{
    /// <summary>What a Kettle JSON file holds (its <c>"kettle"</c> field). See docs/Formats.md.</summary>
    public enum KettleKind { Scene, Prefab, Asset, Project, Assets }

    /// <summary>Hooks a reader or writer needs from the project around the file.</summary>
    public sealed class FormatContext
    {
        /// <summary>guid → asset path (to derive a reference's Unity <c>type</c>, which Kettle files leave out). Null: unknown.</summary>
        public Func<string, string> AssetPathOfGuid;
        /// <summary>Writer: stores a sidecar file next to the converted file (an atlas PNG). Null: blobs stay inline.</summary>
        public Action<string, byte[]> WriteSidecar;
        /// <summary>Reader: loads a sidecar file named in the converted file.</summary>
        public Func<string, byte[]> ReadSidecar;
        /// <summary>Writer: script guid → class name, for the informational <c>$script</c> field. Optional.</summary>
        public Func<string, string> ScriptName;
        /// <summary>Writer: base name for sidecar files (the converted file's name without extension).</summary>
        public string SidecarBase;
        /// <summary>Writer: sidecar names already used for this file.</summary>
        internal HashSet<string> SidecarNames;
        /// <summary>Writer: counters (optional).</summary>
        public WriteStats Stats;

        /// <summary>A reader context for a file on disk: sidecars next to it, guid lookups through <see cref="KettleFiles.AssetPathOfGuid"/>.</summary>
        public static FormatContext ForFile(string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            return new FormatContext
            {
                AssetPathOfGuid = KettleFiles.AssetPathOfGuid,
                ReadSidecar = name => File.ReadAllBytes(Path.Combine(dir, name)),
            };
        }
    }

    /// <summary>What the writer did (for the converter's report).</summary>
    public sealed class WriteStats
    {
        public int Documents, VerbatimDocuments, ModificationLists, ModificationFallbacks, Sidecars, InlineTextures;
        public void Add(WriteStats o)
        {
            Documents += o.Documents; VerbatimDocuments += o.VerbatimDocuments;
            ModificationLists += o.ModificationLists; ModificationFallbacks += o.ModificationFallbacks; Sidecars += o.Sidecars; InlineTextures += o.InlineTextures;
        }
    }

    public static class KettleFormat
    {
        public const int Version = 1;
        /// <summary>Project settings file at the project root.</summary>
        public const string ProjectFileName = "kettle.project.json";
        /// <summary>Asset ID index at the project root (stands in for the .meta files).</summary>
        public const string AssetIndexFileName = "kettle.assets.json";

        public static string KindName(KettleKind k) => k switch
        {
            KettleKind.Scene => "scene",
            KettleKind.Prefab => "prefab",
            KettleKind.Asset => "asset",
            KettleKind.Project => "project",
            _ => "assets",
        };

        public static bool TryParseKind(string s, out KettleKind k)
        {
            switch (s)
            {
                case "scene": k = KettleKind.Scene; return true;
                case "prefab": k = KettleKind.Prefab; return true;
                case "asset": k = KettleKind.Asset; return true;
                case "project": k = KettleKind.Project; return true;
                case "assets": k = KettleKind.Assets; return true;
            }
            k = default;
            return false;
        }

        /// <summary>The kind a Unity YAML file becomes, by its extension.</summary>
        public static KettleKind KindForPath(string path)
        {
            string ext = Path.GetExtension(path);
            if (ext.Equals(".unity", StringComparison.OrdinalIgnoreCase)) return KettleKind.Scene;
            if (ext.Equals(".prefab", StringComparison.OrdinalIgnoreCase)) return KettleKind.Prefab;
            return KettleKind.Asset;
        }

        // ------------------------------------------------------------------ reference types

        /// <summary>Extensions of Unity's native (serialized) assets: references to them carry <c>type: 2</c>.</summary>
        static readonly HashSet<string> NativeExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".asset", ".mat", ".physicmaterial", ".physicsmaterial", ".terrainlayer", ".controller", ".overridecontroller",
            ".anim", ".mask", ".mixer", ".flare", ".rendertexture", ".customrendertexture", ".cubemap", ".lighting", ".giparams",
            ".brush", ".spriteatlas", ".guiskin", ".fontsettings", ".signal", ".playable", ".preset", ".shadervariants",
        };

        /// <summary>True for the extensions of Unity's native serialized assets (.asset, .mat, .controller...).</summary>
        public static bool IsNativeExtension(string ext) => NativeExtensions.Contains(ext);

        /// <summary>
        /// The <c>type</c> Unity writes in a reference to <paramref name="guid"/>: 0 for built-in resources, 2 for native
        /// assets (.asset, .mat...), 3 for everything imported (scripts, textures, models, prefabs, scenes). -1 when the
        /// guid's file is unknown (the writer then keeps the type explicitly).
        /// </summary>
        public static int DefaultRefType(string guid, Func<string, string> assetPathOfGuid)
        {
            if (guid == BuiltinGuids.ExtraResources || guid == BuiltinGuids.DefaultResources) return 0;
            string path = assetPathOfGuid?.Invoke(guid);
            if (path == null) return -1;
            return NativeExtensions.Contains(Path.GetExtension(path)) ? 2 : 3;
        }

        // ------------------------------------------------------------------ class IDs

        /// <summary>
        /// Unity class IDs by YAML type name (from Unity's public "YAML class ID reference" and Bards' files). A Kettle
        /// file only writes <c>$class</c> when an object's ID differs from this table (or the name is missing), so
        /// correctness never depends on it: it just keeps common files tidy.
        /// </summary>
        public static readonly Dictionary<string, int> ClassIds = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "GameObject", 1 }, { "Component", 2 }, { "LevelGameManager", 3 }, { "Transform", 4 }, { "TimeManager", 5 },
            { "GlobalGameManager", 6 }, { "Behaviour", 8 }, { "GameManager", 9 }, { "AudioManager", 11 }, { "InputManager", 13 },
            { "Physics2DSettings", 19 }, { "Camera", 20 }, { "Material", 21 }, { "MeshRenderer", 23 }, { "Renderer", 25 },
            { "Texture", 27 }, { "Texture2D", 28 }, { "OcclusionCullingSettings", 29 }, { "GraphicsSettings", 30 },
            { "MeshFilter", 33 }, { "OcclusionPortal", 41 }, { "Mesh", 43 }, { "Skybox", 45 }, { "QualitySettings", 47 },
            { "Shader", 48 }, { "TextAsset", 49 }, { "Rigidbody2D", 50 }, { "Collider2D", 53 }, { "Rigidbody", 54 },
            { "PhysicsManager", 55 }, { "Collider", 56 }, { "Joint", 57 }, { "CircleCollider2D", 58 }, { "HingeJoint", 59 },
            { "PolygonCollider2D", 60 }, { "BoxCollider2D", 61 }, { "PhysicsMaterial2D", 62 }, { "MeshCollider", 64 },
            { "BoxCollider", 65 }, { "CompositeCollider2D", 66 }, { "EdgeCollider2D", 68 }, { "CapsuleCollider2D", 70 },
            { "ComputeShader", 72 }, { "AnimationClip", 74 }, { "ConstantForce", 75 }, { "TagManager", 78 },
            { "AudioListener", 81 }, { "AudioSource", 82 }, { "AudioClip", 83 }, { "RenderTexture", 84 },
            { "CustomRenderTexture", 86 }, { "Cubemap", 89 }, { "Avatar", 90 }, { "AnimatorController", 91 },
            { "RuntimeAnimatorController", 93 }, { "ScriptMapper", 94 }, { "Animator", 95 }, { "TrailRenderer", 96 },
            { "DelayedCallManager", 98 }, { "TextMesh", 102 }, { "RenderSettings", 104 }, { "Light", 108 },
            { "CGProgram", 109 }, { "BaseAnimationTrack", 110 }, { "Animation", 111 }, { "MonoBehaviour", 114 },
            { "MonoScript", 115 }, { "MonoManager", 116 }, { "Texture3D", 117 }, { "NewAnimationTrack", 118 },
            { "Projector", 119 }, { "LineRenderer", 120 }, { "Flare", 121 }, { "Halo", 122 }, { "LensFlare", 123 },
            { "FlareLayer", 124 }, { "HaloLayer", 125 }, { "NavMeshProjectSettings", 126 }, { "Font", 128 },
            { "PlayerSettings", 129 }, { "NamedObject", 130 }, { "PhysicMaterial", 134 }, { "SphereCollider", 135 },
            { "CapsuleCollider", 136 }, { "SkinnedMeshRenderer", 137 }, { "FixedJoint", 138 }, { "BuildSettings", 141 },
            { "AssetBundle", 142 }, { "CharacterController", 143 }, { "CharacterJoint", 144 }, { "SpringJoint", 145 },
            { "WheelCollider", 146 }, { "ResourceManager", 147 }, { "PreloadData", 150 }, { "MovieTexture", 152 },
            { "ConfigurableJoint", 153 }, { "TerrainCollider", 154 }, { "TerrainData", 156 }, { "LightmapSettings", 157 },
            { "WebCamTexture", 158 }, { "EditorSettings", 159 }, { "EditorUserSettings", 162 }, { "AudioReverbFilter", 164 },
            { "AudioHighPassFilter", 165 }, { "AudioChorusFilter", 166 }, { "AudioReverbZone", 167 }, { "AudioEchoFilter", 168 },
            { "AudioLowPassFilter", 169 }, { "AudioDistortionFilter", 170 }, { "SparseTexture", 171 }, { "AudioBehaviour", 180 },
            { "AudioFilter", 181 }, { "WindZone", 182 }, { "Cloth", 183 }, { "SubstanceArchive", 184 },
            { "ProceduralMaterial", 185 }, { "ProceduralTexture", 186 }, { "Texture2DArray", 187 }, { "CubemapArray", 188 },
            { "OffMeshLink", 191 }, { "OcclusionArea", 192 }, { "Tree", 193 }, { "NavMeshAgent", 195 },
            { "NavMeshSettings", 196 }, { "ParticleSystem", 198 }, { "ParticleSystemRenderer", 199 }, { "ShaderVariantCollection", 200 },
            { "LODGroup", 205 }, { "BlendTree", 206 }, { "Motion", 207 }, { "NavMeshObstacle", 208 }, { "SortingGroup", 210 },
            { "SpriteRenderer", 212 }, { "Sprite", 213 }, { "CachedSpriteAtlas", 214 }, { "ReflectionProbe", 215 },
            { "Terrain", 218 }, { "LightProbeGroup", 220 }, { "AnimatorOverrideController", 221 }, { "CanvasRenderer", 222 },
            { "Canvas", 223 }, { "RectTransform", 224 }, { "CanvasGroup", 225 }, { "BillboardAsset", 226 },
            { "BillboardRenderer", 227 }, { "SpeedTreeWindAsset", 228 }, { "AnchoredJoint2D", 229 }, { "Joint2D", 230 },
            { "SpringJoint2D", 231 }, { "DistanceJoint2D", 232 }, { "HingeJoint2D", 233 }, { "SliderJoint2D", 234 },
            { "WheelJoint2D", 235 }, { "ClusterInputManager", 236 }, { "BaseVideoTexture", 237 }, { "NavMeshData", 238 },
            { "AudioMixer", 240 }, { "AudioMixerController", 241 }, { "AudioMixerGroupController", 243 },
            { "AudioMixerEffectController", 244 }, { "AudioMixerSnapshotController", 245 }, { "PhysicsUpdateBehaviour2D", 246 },
            { "ConstantForce2D", 247 }, { "Effector2D", 248 }, { "AreaEffector2D", 249 }, { "PointEffector2D", 250 },
            { "PlatformEffector2D", 251 }, { "SurfaceEffector2D", 252 }, { "BuoyancyEffector2D", 253 }, { "RelativeJoint2D", 254 },
            { "FixedJoint2D", 255 }, { "FrictionJoint2D", 256 }, { "TargetJoint2D", 257 }, { "LightProbes", 258 },
            { "LightProbeProxyVolume", 259 }, { "SampleClip", 271 }, { "AudioMixerSnapshot", 272 }, { "AudioMixerGroup", 273 },
            { "AssetBundleManifest", 290 }, { "RuntimeInitializeOnLoadManager", 300 }, { "UnityConnectSettings", 310 },
            { "AvatarMask", 319 }, { "PlayableDirector", 320 }, { "VideoPlayer", 328 }, { "VideoClip", 329 },
            { "ParticleSystemForceField", 330 }, { "SpriteMask", 331 }, { "WorldAnchor", 362 }, { "OcclusionCullingData", 363 },
            { "PrefabInstance", 1001 }, { "EditorExtensionImpl", 1002 }, { "AssetImporter", 1003 },
            { "Mesh3DSImporter", 1005 }, { "TextureImporter", 1006 }, { "ShaderImporter", 1007 }, { "ComputeShaderImporter", 1008 },
            { "AudioImporter", 1020 }, { "HierarchyState", 1026 }, { "AssetMetaData", 1028 }, { "DefaultAsset", 1029 },
            { "DefaultImporter", 1030 }, { "TextScriptImporter", 1031 }, { "SceneAsset", 1032 }, { "NativeFormatImporter", 1034 },
            { "MonoImporter", 1035 }, { "LibraryAssetImporter", 1038 }, { "ModelImporter", 1040 }, { "FBXImporter", 1041 },
            { "TrueTypeFontImporter", 1042 }, { "EditorBuildSettings", 1045 }, { "InspectorExpandedState", 1048 },
            { "AnnotationManager", 1049 }, { "PluginImporter", 1050 }, { "EditorUserBuildSettings", 1051 },
            { "IHVImageFormatImporter", 1055 }, { "AnimatorStateTransition", 1101 }, { "AnimatorState", 1102 },
            { "HumanTemplate", 1105 }, { "AnimatorStateMachine", 1107 }, { "PreviewAnimationClip", 1108 },
            { "AnimatorTransition", 1109 }, { "SpeedTreeImporter", 1110 }, { "AnimatorTransitionBase", 1111 },
            { "SubstanceImporter", 1112 }, { "LightmapParameters", 1113 }, { "LightingDataAsset", 1120 },
            { "SketchUpImporter", 1124 }, { "BuildReport", 1125 }, { "PackedAssets", 1126 }, { "VideoClipImporter", 1127 },
            { "TerrainLayer", 1953259897 }, { "SpriteAtlas", 687078895 }, { "SceneRoots", 1660057539 },
            { "LightingSettings", 850595691 }, { "VFXManager", 937362698 }, { "MemorySettings", 387306366 },
            { "PresetManager", 1386491679 }, { "VersionControlSettings", 890905787 }, { "MultiplayerManager", 655991488 },
        };
    }
}
