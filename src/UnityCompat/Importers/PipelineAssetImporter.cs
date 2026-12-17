using System;
using System.IO;
using Kettle.Compat.Loading;
using Kettle.Assets;
using Kettle.Serialization;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Kettle.Compat.Importers
{
    /// <summary>The project's URP asset: the active quality level's pipeline (else Graphics settings'), its quality values,
    /// and the renderer features of its default renderer, loaded as the game's own ScriptableRendererFeature objects.</summary>
    public static class PipelineAssetImporter
    {
        public static void Load(string projectRoot)
        {
            try
            {
                string ps = Path.Combine(projectRoot, "ProjectSettings");
                ObjectRef pipe = default;
                var quality = Body(UnityYamlFile.Load(Path.Combine(ps, "QualitySettings.asset")).First);
                var levels = quality?["m_QualitySettings"];
                int current = quality?.GetInt("m_CurrentQuality", 0) ?? 0;
                if (levels != null && current >= 0 && current < levels.Count) pipe = ObjectRef.Parse(levels[current]["customRenderPipeline"]);
                if (pipe.Guid == null)
                    pipe = ObjectRef.Parse(Body(UnityYamlFile.Load(Path.Combine(ps, "GraphicsSettings.asset")).First)?["m_CustomRenderPipeline"]);
                if (pipe.Guid == null) { Log.Info("Pipeline: no URP asset in the project settings"); return; }

                string path = AssetLoader.Db?.GetPath(pipe.Guid);
                if (path == null) return;
                var doc = Body(AssetLoader.Yaml(path).First);
                var asset = ScriptableObject.CreateInstance<UniversalRenderPipelineAsset>();
                asset.name = Path.GetFileNameWithoutExtension(path);
                asset.renderScale = doc.GetFloat("m_RenderScale", 1f);
                asset.msaaSampleCount = doc.GetInt("m_MSAA", 1);
                asset.supportsHDR = doc.GetInt("m_SupportsHDR", 1) != 0;
                asset.supportsCameraDepthTexture = doc.GetInt("m_RequireDepthTexture", 1) != 0;
                asset.supportsCameraOpaqueTexture = doc.GetInt("m_RequireOpaqueTexture", 1) != 0;
                asset.shadowDistance = doc.GetFloat("m_ShadowDistance", 50f);
                asset.shadowCascadeCount = doc.GetInt("m_ShadowCascadeCount", 4);
                asset.cascade2Split = doc.GetFloat("m_Cascade2Split", 0.25f);
                var c3 = doc["m_Cascade3Split"]; if (c3 != null) asset.cascade3Split = new Vector2(c3.GetFloat("x"), c3.GetFloat("y"));
                var c4 = doc["m_Cascade4Split"]; if (c4 != null) asset.cascade4Split = new Vector3(c4.GetFloat("x"), c4.GetFloat("y"), c4.GetFloat("z"));
                asset.cascadeBorder = doc.GetFloat("m_CascadeBorder", 0.2f);
                asset.shadowDepthBias = doc.GetFloat("m_ShadowDepthBias", 1f);
                asset.shadowNormalBias = doc.GetFloat("m_ShadowNormalBias", 1f);
                asset.supportsSoftShadows = doc.GetInt("m_SoftShadowsSupported", 1) != 0;
                asset.mainLightShadowmapResolution = doc.GetInt("m_MainLightShadowmapResolution", 2048);
                asset.additionalLightsShadowmapResolution = doc.GetInt("m_AdditionalLightsShadowmapResolution", 2048);
                asset.maxAdditionalLightsCount = doc.GetInt("m_AdditionalLightsPerObjectLimit", 4);
                asset.colorGradingLutSize = doc.GetInt("m_ColorGradingLutSize", 32);

                // the default renderer's features
                var list = doc["m_RendererDataList"];
                int index = doc.GetInt("m_DefaultRendererIndex", 0);
                int features = 0;
                if (list != null && index >= 0 && index < list.Count)
                {
                    var rd = ObjectRef.Parse(list[index]);
                    string rpath = rd.Guid != null ? AssetLoader.Db.GetPath(rd.Guid) : null;
                    var rdoc = rpath != null ? Body(AssetLoader.Yaml(rpath)[rd.FileId]) : null;
                    var refs = rdoc?["m_RendererFeatures"];
                    for (int i = 0; refs != null && i < refs.Count; i++)
                    {
                        var fr = ObjectRef.Parse(refs[i]);
                        if (fr.FileId == 0) continue;
                        var f = AssetLoader.Load(rd.Guid, fr.FileId, typeof(ScriptableRendererFeature)) as ScriptableRendererFeature;
                        if (f == null) { Log.NotYet($"renderer feature {fr.FileId} in {rpath} (script type not found)"); continue; }
                        var fdoc = Body(AssetLoader.Yaml(rpath)[fr.FileId]);
                        f.SetActive(fdoc == null || fdoc.GetInt("m_Active", 1) != 0);
                        asset.rendererFeatures.Add(f);
                        ScriptableRenderer.Main.Features.Add(f);
                        features++;
                    }
                }
                GraphicsSettings.defaultRenderPipeline = asset;
                Log.Info($"Pipeline: {asset.name} (render scale {asset.renderScale}, MSAA {asset.msaaSampleCount}x, shadows {asset.shadowDistance} m / {asset.shadowCascadeCount} cascades, {features} renderer features)");
            }
            catch (Exception e) { Log.Exception(e, "reading the URP asset"); }
        }

        static YamlNode Body(UnityYamlDocument d)
        {
            if (d == null) return null;
            var n = d.Body ?? d.Root;
            if (n != null && n.IsMapping && n.Count == 1 && n[0].IsMapping && (d.TypeName == null || n.KeyAt(0) == d.TypeName)) n = n[0];
            return n;
        }
    }
}
