using System;
using Kettle.Assets;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using UnityEngine.Rendering;

namespace Kettle.Compat.Importers
{
    /// <summary>A scene's RenderSettings document (class 104): fog, ambient, skybox material, sun. Applied when the scene
    /// loads (<see cref="Boot.SceneSettings"/>), like Unity does for the active scene.</summary>
    public static class SceneSettingsImporter
    {
        internal static void Register()
        {
            var previous = Boot.SceneSettings;
            Boot.SceneSettings = file => { previous?.Invoke(file); Apply(file); };
        }

        /// <summary>Applies the RenderSettings of a loaded scene file. The sun is looked up among the scene's loaded objects.</summary>
        public static void Apply(UnityYamlFile file)
        {
            var doc = file.Documents.Find(d => d.ClassId == 104);
            if (doc?.Root == null) return;
            var b = doc.Root;
            string assetPath = AssetPathOf(file);
            AssetLoader.Db.TryGetGuid(assetPath ?? "", out var guid);

            RenderSettings.fog = b.GetInt("m_Fog", 0) != 0;
            RenderSettings.fogColor = Col(b["m_FogColor"], RenderSettings.fogColor);
            RenderSettings.fogMode = (FogMode)b.GetInt("m_FogMode", 3);
            RenderSettings.fogDensity = b.GetFloat("m_FogDensity", 0.01f);
            RenderSettings.fogStartDistance = b.GetFloat("m_LinearFogStart", 0);
            RenderSettings.fogEndDistance = b.GetFloat("m_LinearFogEnd", 300);
            RenderSettings.ambientMode = (AmbientMode)b.GetInt("m_AmbientMode", 0);
            RenderSettings.ambientSkyColor = Col(b["m_AmbientSkyColor"], RenderSettings.ambientSkyColor);
            RenderSettings.ambientEquatorColor = Col(b["m_AmbientEquatorColor"], RenderSettings.ambientEquatorColor);
            RenderSettings.ambientGroundColor = Col(b["m_AmbientGroundColor"], RenderSettings.ambientGroundColor);
            RenderSettings.ambientIntensity = b.GetFloat("m_AmbientIntensity", 1);
            RenderSettings.subtractiveShadowColor = Col(b["m_SubtractiveShadowColor"], RenderSettings.subtractiveShadowColor);
            RenderSettings.haloStrength = b.GetFloat("m_HaloStrength", 0.5f);
            RenderSettings.flareStrength = b.GetFloat("m_FlareStrength", 1);
            RenderSettings.flareFadeSpeed = b.GetFloat("m_FlareFadeSpeed", 3);
            RenderSettings.defaultReflectionMode = (DefaultReflectionMode)b.GetInt("m_DefaultReflectionMode", 0);
            RenderSettings.defaultReflectionResolution = b.GetInt("m_DefaultReflectionResolution", 128);
            RenderSettings.reflectionBounces = b.GetInt("m_ReflectionBounces", 1);
            RenderSettings.reflectionIntensity = b.GetFloat("m_ReflectionIntensity", 1);

            var sky = ObjectRef.Parse(b["m_SkyboxMaterial"]);
            RenderSettings.skybox = sky.IsNull ? null
                : (sky.IsLocal ? (guid != null ? AssetLoader.Load(guid, sky.FileId, typeof(Material)) : null) : AssetLoader.Load(sky, typeof(Material))) as Material;

            var sun = ObjectRef.Parse(b["m_Sun"]);
            RenderSettings.sun = sun.IsNull ? null : FindSceneObject(file, sun.FileId) as Light;
        }

        static string AssetPathOf(UnityYamlFile file)
        {
            var root = AssetLoader.ProjectRoot;
            if (file.Path == null || root == null) return null;
            var full = System.IO.Path.GetFullPath(file.Path).Replace('\\', '/');
            var r = System.IO.Path.GetFullPath(root).Replace('\\', '/').TrimEnd('/') + "/";
            return full.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? full.Substring(r.Length) : null;
        }

        /// <summary>The live object for a fileID of a scene being (or already) loaded from this file.</summary>
        static UnityEngine.Object FindSceneObject(UnityYamlFile file, long fileId)
        {
            FileLoader Match(SceneRegistry.SceneData s) => s?.Source is FileLoader l && ReferenceEquals(l.File, file) ? l : null;
            var loader = Match(SceneRegistry.LoadingScene) ?? Match(SceneRegistry.Active);
            if (loader == null) foreach (var s in SceneRegistry.Loaded) if ((loader = Match(s)) != null) break;
            if (loader == null) return null;
            return loader.Objects.TryGetValue(fileId, out var o) ? o : null;
        }

        static Color Col(YamlNode n, Color d) => n == null ? d : new Color(n.GetFloat("r", d.r), n.GetFloat("g", d.g), n.GetFloat("b", d.b), n.GetFloat("a", d.a));
    }
}
