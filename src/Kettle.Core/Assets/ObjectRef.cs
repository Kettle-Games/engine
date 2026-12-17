using System;
using Kettle.Serialization;

namespace Kettle.Assets
{
    /// <summary>A serialized object reference: <c>{fileID: X, guid: G, type: T}</c> (or just <c>{fileID: X}</c> for the same file).</summary>
    public readonly struct ObjectRef : IEquatable<ObjectRef>
    {
        public readonly long FileId;
        /// <summary>32 hex chars, or null for a reference into the same file.</summary>
        public readonly string Guid;
        /// <summary>0 built-in, 2 asset (native, e.g. .mat/.asset), 3 meta/imported asset (scripts, models, textures).</summary>
        public readonly int Type;

        public ObjectRef(long fileId, string guid = null, int type = 0)
        {
            FileId = fileId;
            Guid = string.IsNullOrEmpty(guid) ? null : guid;
            Type = type;
        }

        public bool IsNull => FileId == 0 && Guid == null;
        public bool IsLocal => Guid == null && FileId != 0;
        public bool IsBuiltin => Guid == BuiltinGuids.ExtraResources || Guid == BuiltinGuids.DefaultResources;

        /// <summary>Reads a <c>{fileID, guid, type}</c> flow mapping. False if the node isn't one.</summary>
        public static bool TryParse(YamlNode node, out ObjectRef r)
        {
            r = default;
            if (node == null || !node.IsMapping || !node.TryGet("fileID", out var id)) return false;
            r = new ObjectRef(id.ToLong(), node.GetString("guid"), node.GetInt("type"));
            return true;
        }

        public static ObjectRef Parse(YamlNode node) => TryParse(node, out var r) ? r : default;

        /// <summary>The YAML text Unity writes for this reference.</summary>
        public string ToYaml() => Guid == null
            ? $"{{fileID: {FileId}}}"
            : $"{{fileID: {FileId}, guid: {Guid}, type: {Type}}}";

        public bool Equals(ObjectRef o) => FileId == o.FileId && Type == o.Type && string.Equals(Guid, o.Guid, StringComparison.OrdinalIgnoreCase);
        public override bool Equals(object obj) => obj is ObjectRef o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(FileId, Guid == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Guid));
        public override string ToString() => ToYaml();
    }

    /// <summary>GUIDs Unity uses for resources built into the editor/player rather than files in the project.</summary>
    public static class BuiltinGuids
    {
        /// <summary>"unity_builtin_extra": primitive meshes, Default-Material, Sprites-Default…</summary>
        public const string ExtraResources = "0000000000000000e000000000000000";
        /// <summary>"unity default resources": built-in shaders, skybox, lightmap parameters…</summary>
        public const string DefaultResources = "0000000000000000f000000000000000";
    }

    /// <summary>
    /// File IDs of built-in resources. Those marked "Bards" are referenced by Bards' scenes, prefabs or
    /// materials (counts in parentheses, from a scan on 2026-12-17).
    /// </summary>
    public static class BuiltinFileIds
    {
        // ---- in BuiltinGuids.ExtraResources (type 0) ----
        /// <summary>Bards (31 MeshFilters, e.g. the rig's eyes). Not one of the six documented primitives; identity unconfirmed.</summary>
        public const long Mesh10200 = 10200;
        public const long CubeMesh = 10202;      // Bards (75)
        /// <summary>Bards (2 MeshFilters). Identity unconfirmed.</summary>
        public const long Mesh10205 = 10205;
        public const long CylinderMesh = 10206;  // Bards (11)
        public const long SphereMesh = 10207;    // Bards (18)
        public const long CapsuleMesh = 10208;   // Bards (1)
        public const long PlaneMesh = 10209;     // Bards (1)
        public const long QuadMesh = 10210;
        /// <summary>The default spot light cookie texture (Bards: every scene's RenderSettings.m_SpotCookie).</summary>
        public const long SoftSpotCookie = 10001;

        // ---- in BuiltinGuids.DefaultResources (type 0) ----
        public const long DefaultMaterial = 10303;
        /// <summary>Default-Skybox material (Bards: Menu and Sound Gym m_SkyboxMaterial).</summary>
        public const long DefaultSkyboxMaterial = 10304;
        /// <summary>Skybox/Procedural shader (Bards: World/Generated/Sky.mat).</summary>
        public const long ProceduralSkyboxShader = 106;
        /// <summary>Default lightmap parameters (Bards: 2 scenes' m_LightmapParameters).</summary>
        public const long DefaultLightmapParameters = 15203;
        /// <summary>Placeholder lighting data asset (Bards: every scene's m_LightingDataAsset).</summary>
        public const long DefaultLightingData = 20201;
        /// <summary>Sprites-Default material (Bards: GraphicsSettings m_SpritesDefaultMaterial). GraphicsSettings'
        /// always-included shaders use built-in shader IDs 7, 62, 64, 69, 74, 75, 102, 105, 10753, 10770, 10783, 15104-15106.</summary>
        public const long SpritesDefaultMaterial = 10754;

        /// <summary>The <c>Resources.GetBuiltinResource&lt;Mesh&gt;</c> name of a built-in mesh file ID, or null.</summary>
        public static string MeshName(long fileId) => fileId switch
        {
            CubeMesh => "Cube.fbx",
            CylinderMesh => "Cylinder.fbx",
            SphereMesh => "Sphere.fbx",
            CapsuleMesh => "Capsule.fbx",
            PlaneMesh => "Plane.fbx",
            QuadMesh => "Quad.fbx",
            _ => null,
        };
    }
}
