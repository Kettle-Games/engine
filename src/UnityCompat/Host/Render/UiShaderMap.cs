using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>What a project's own uGUI or overlay-line shader means to Kettle.UI, so it is drawn natively.</summary>
    public enum UiShaderKind : byte
    {
        /// <summary>A soft circular clip for what the batch draws. Its centre (canvas units), radius and softness are
        /// read from the global vector <see cref="UiShaderMap.CircleClipGlobal"/> (x, y, radius, softness; radius 0 = none).</summary>
        CircleClip,
        /// <summary>A frosted glass pane per quad. uv1 = (width, height, own alpha, corner radius or 0). The look is
        /// read from the globals <see cref="UiShaderMap.GlassLookGlobal"/> (saturation, brightness, grain, opacity),
        /// <see cref="UiShaderMap.GlassShapeGlobal"/> (corner radius, rim width, refraction, refraction width) and
        /// <see cref="UiShaderMap.GlassReadyGlobal"/> (1 once they are set).</summary>
        Glass,
        /// <summary>A flat LineRenderer on an overlay camera (arc, ring sector or line), colour = vertex colour × _Color.</summary>
        OverlayLine,
        /// <summary>A frosted glass arc: the material vector <see cref="UiShaderMap.GlassArcProperty"/> gives the arc; the look comes from the glass globals.</summary>
        GlassLine,
    }

    /// <summary>
    /// The engine draws uGUI, TMP and its own shapes through Kettle.UI. A project's custom UI shaders are drawn the legacy
    /// way unless it maps them here to one of Kettle.UI's native kinds (a plugin does this at install).
    /// </summary>
    public static class UiShaderMap
    {
        static readonly Dictionary<string, UiShaderKind> shaders = new Dictionary<string, UiShaderKind>(StringComparer.Ordinal);

        /// <summary>Global/material property names the native kinds read; a project may rename them.</summary>
        public static string CircleClipGlobal = "_KettleCircleClip", GlassReadyGlobal = "_KettleGlassReady",
            GlassLookGlobal = "_KettleGlassLook", GlassShapeGlobal = "_KettleGlassShape", GlassArcProperty = "_GlassArc";

        public static void Map(string shaderName, UiShaderKind kind) => shaders[shaderName] = kind;
        public static bool TryGet(string shaderName, out UiShaderKind kind) => shaders.TryGetValue(shaderName ?? "", out kind);

        internal static int Id(string name) => Shader.PropertyToID(name);
    }
}
