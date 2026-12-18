using System;
using System.Globalization;
using System.Text.Json;
using Kettle.Compat;
using Kettle.Compat.Loading;
using UnityEngine;

namespace Kettle.Hosting
{
    /// <summary>
    /// A project's own defaults from kettle.project.json "settings", for projects in Kettle's formats (a Unity-compatible
    /// project keeps reading Unity's ProjectSettings and pipeline asset; these, when given, win over those):
    /// <code>
    /// "settings": {
    ///   "theme": "Frost",                                  // the editor's theme (--editor-theme wins)
    ///   "input": "Assets/Input/Controls.inputactions",      // the project-wide actions: InputSystem.actions, enabled
    ///   "fixedTimestep": 0.02,                             // FixedUpdate's step (s)
    ///   "quality": { "shadowDistance": 80, "shadowCascades": 4, "shadowResolution": 2048, "msaa": 4, "lodBias": 2 }
    /// }
    /// </code>
    /// </summary>
    public static class ProjectDefaults
    {
        /// <summary>Before the editor starts: its theme.</summary>
        public static void BeforeEditor(KettleProject p, EngineOptions o)
        {
            if (p.Setting("theme") is string theme && !o.Extra.ContainsKey("editor-theme")) o.Extra["editor-theme"] = theme;
        }

        /// <summary>After the engine is up, before plug-ins and the first scene: time step, quality, the input map.</summary>
        public static void Apply(KettleProject p, EngineOptions o)
        {
            try
            {
                if (!Kettle.Compat.Product.FromUnitySettings) { Kettle.Compat.Product.Name = p.Setting("title", p.Name); Kettle.Compat.Product.Version = p.Version; }
                if (p.Setting("company") is string company) Kettle.Compat.Product.Company = company;
                if (p.Setting("identifier") is string id) Kettle.Compat.Product.Identifier = id; Log.Info($"product: {Kettle.Compat.Product.Name} {Kettle.Compat.Product.Version} ({Kettle.Compat.Product.Id})");
                if (Num(p, "fixedTimestep") is float dt && dt > 0) Time.fixedDeltaTime = dt;
                if (p.Settings.TryGetValue("quality", out var q) && q.ValueKind == JsonValueKind.Object) Quality(q, o);
                if (p.Setting("input") is string input) Input(input);
            }
            catch (Exception e) { Log.Exception(e, "project settings"); }
        }

        static void Quality(JsonElement q, EngineOptions o)
        {
            var bridge = RenderBridge.Instance;
            if (Num(q, "shadowDistance") is float sd && sd > 0)
            {
                QualitySettings.shadowDistance = sd;
                if (bridge != null) bridge.ShadowDistance = sd;
            }
            if (Num(q, "shadowCascades") is float sc)
            {
                int n = Math.Clamp((int)sc, 1, 4);
                QualitySettings.shadowCascades = n;
                if (bridge != null) bridge.ShadowCascades = n;
            }
            if (Num(q, "shadowResolution") is float sr)
            {
                int px = Math.Clamp(1 << (int)MathF.Round(MathF.Log2(Math.Max(256, sr))), 256, 8192);
                QualitySettings.shadowResolution = px >= 4096 ? ShadowResolution.VeryHigh : px >= 2048 ? ShadowResolution.High : px >= 1024 ? ShadowResolution.Medium : ShadowResolution.Low;
                if (bridge != null) bridge.ShadowResolution = px;
            }
            if (Num(q, "msaa") is float ms)
            {
                int samples = ms >= 4 ? 4 : 1;
                QualitySettings.antiAliasing = samples;
                if (bridge != null && !o.Extra.ContainsKey("msaa")) bridge.MsaaOverride = samples;   // --msaa still wins
            }
            if (Num(q, "lodBias") is float lb && lb > 0) QualitySettings.lodBias = lb;
            Log.Info($"project quality: shadows {QualitySettings.shadowDistance} m, {QualitySettings.shadowCascades} cascade(s), {bridge?.ShadowResolution} px; msaa {QualitySettings.antiAliasing}");
        }

        static void Input(string assetPath)
        {
            var asset = AssetLoader.LoadMain(assetPath, typeof(UnityEngine.InputSystem.InputActionAsset)) as UnityEngine.InputSystem.InputActionAsset;
            if (asset == null) { Log.Warn($"project input: {assetPath} not found or not an input actions file"); return; }
            UnityEngine.InputSystem.InputSystem.actions = asset;
            asset.Enable();
            int n = 0; foreach (var m in asset.actionMaps) n += m.actions.Count;
            Log.Info($"project input: {assetPath} ({asset.actionMaps.Count} map(s), {n} action(s)) is InputSystem.actions");
        }

        static float? Num(KettleProject p, string key) => p.Settings.TryGetValue(key, out var v) ? Num(v) : null;
        static float? Num(JsonElement obj, string key) => obj.TryGetProperty(key, out var v) ? Num(v) : null;
        static float? Num(JsonElement v) =>
            v.ValueKind == JsonValueKind.Number ? v.GetSingle()
            : v.ValueKind == JsonValueKind.String && float.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : null;
    }
}
