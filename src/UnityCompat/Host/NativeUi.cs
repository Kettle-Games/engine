using System;
using Kettle.Input;
using Kettle.Render;
using Kettle.UI;

namespace Kettle.Compat
{
    /// <summary>
    /// The native UI layer (docs/UI.md) over the running game: screens subscribe to <see cref="Draw"/> and declare their
    /// UI each frame; it is laid out and drawn onto the backbuffer after the game's own (uGUI/TMP) overlay and before the
    /// in-game editor. Input comes from the input hub, and is cut off while the editor holds the mouse. Nothing is
    /// created until the first screen subscribes.
    /// </summary>
    public static class NativeUi
    {
        public static event Action<Ui> Draw;
        public static UiSystem System { get; private set; }
        /// <summary>UI units per window pixel: 1 at 1080p, scaled with the window's height (min 0.75).</summary>
        public static float Scale(GpuDevice gpu) => Math.Max(0.75f, gpu.Height / 1080f);

        internal static void Install() => HostSystems.Overlay += Overlay;

        static unsafe void Overlay(GpuDevice gpu)
        {
            if (Draw == null) return;
            if (System == null)
            {
                try { System = new UiSystem(gpu, Renderer.Uploads); System.Ui.DebugName = "Screen overlay"; System.Ui.OnScreen = true; }
                catch (Exception e) { Log.Exception(e, "native UI"); Draw = null; return; }
                Log.Info("UI: native UI layer started");
            }
            System.InputBlocked = InputHub.GameMouseBlocked;
            var ui = System.Begin(gpu.Width, gpu.Height, Math.Max(1e-4f, UnityEngine.Time.unscaledDeltaTime), Scale(gpu));
            try { Draw(ui); }
            catch (Exception e) { Log.Exception(e, "native UI screen"); }
            System.End(gpu.Cmd, gpu.Backbuffer);
        }

        static SceneRenderer Renderer => RenderBridge.Instance?.Renderer;
    }
}
