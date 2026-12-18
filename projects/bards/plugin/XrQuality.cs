using System.Reflection;
using Kettle;
using Kettle.Compat;
using UnityEngine;

namespace Bards.Host
{
    /// <summary>
    /// Bards' half of the XR quality preset (PLAN M10; the engine turns DoF off and MSAA to 4×): while the headset
    /// renders, the ground fog marches half its steps (at most 12), the grass reaches 70% as far and thins sooner, and
    /// the god rays are off. Each is a copy of the tuning asset swapped in, so nothing the editor might save is touched;
    /// the originals go back when the session stops rendering.
    /// </summary>
    static class XrQuality
    {
        static readonly int GodRaysId = Shader.PropertyToID("_BardsGodRays");
        static readonly FieldInfo GrassTableField = typeof(GrassField).GetField("table", BindingFlags.NonPublic | BindingFlags.Instance);
        static GroundFog fog; static GroundFogProfile fogOriginal;
        static GrassField[] fields; static WorldGrassTable[] grassOriginal;

        public static void Install()
        {
            RenderBridge.XrQualityChanged += Changed;
            RenderBridge.XrBeforeRender += () => Shader.SetGlobalVector(GodRaysId, Vector4.zero);
        }

        static void Changed(bool on)
        {
            if (on) Apply(); else Restore();
        }

        static void Apply()
        {
            fog = GroundFog.Active;
            if (fog)
            {
                fogOriginal = fog.Profile;
                var p = Object.Instantiate(fogOriginal);
                p.steps = Mathf.Clamp(fogOriginal.steps / 2, 8, 12);
                fog.Profile = p;
            }
            fields = Object.FindObjectsByType<GrassField>(FindObjectsSortMode.None);
            grassOriginal = new WorldGrassTable[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                var t = GrassTableField?.GetValue(fields[i]) as WorldGrassTable;
                grassOriginal[i] = t;
                var src = t != null ? t : WorldGrassTable.Current;
                if (src == null || GrassTableField == null) continue;
                var c = Object.Instantiate(src);
                c.drawDistance = src.drawDistance * 0.7f;
                c.fadeFrom = src.fadeFrom * 0.7f;
                c.thinFrom = src.thinFrom * 0.7f;
                c.thinTo = src.thinTo * 0.7f;
                c.lodFrom = src.lodFrom * 0.7f;
                c.farDensity = src.farDensity * 0.7f;
                GrassTableField.SetValue(fields[i], c);
            }
            Log.Info($"XR quality (Bards): fog steps {fogOriginal?.steps} -> {(fog ? fog.Profile.steps : 0)}, grass reach x0.7 on {fields.Length} field(s), god rays off");
        }

        static void Restore()
        {
            if (fog && fogOriginal != null) fog.Profile = fogOriginal;
            if (fields != null && GrassTableField != null)
                for (int i = 0; i < fields.Length; i++)
                    if (fields[i]) GrassTableField.SetValue(fields[i], grassOriginal[i]);
            fog = null; fogOriginal = null; fields = null; grassOriginal = null;
            Log.Info("XR quality (Bards): fog, grass and god rays back as they were");
        }
    }
}
