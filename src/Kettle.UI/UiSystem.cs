using System;
using Kettle.Input;
using Kettle.Render;
using SDL;

namespace Kettle.UI
{
    /// <summary>Everything a host needs for one UI layer: fonts and text, the renderer, the tree, and input read from
    /// Kettle.Input's hub. Per frame (after the hub's EndFrame and after the scene and post-processing have been drawn
    /// to the target):
    /// <code>
    /// var ui = uiSystem.Begin(gpu.Width, gpu.Height, dt);   // reads InputHub, matches input to last frame's layout
    /// game.DrawUi(ui);                                       // ui.Begin / ui.Label / ui.Button / ui.End ...
    /// uiSystem.End(gpu.Cmd, gpu.Backbuffer);                 // layout, draw, render (outside any pass)
    /// </code>
    /// The target must be sampleable if any glass is used (the backbuffer is). A second UiSystem (or a second canvas
    /// on the same renderer) can draw a world-space panel into its own texture.</summary>
    public sealed unsafe class UiSystem : IDisposable
    {
        public readonly UiTextEngine Text;
        public readonly UiRenderer Renderer;
        public readonly Ui Ui;
        public readonly UiInput Input = new UiInput();
        /// <summary>Set false to feed <see cref="Input"/> yourself (replays, VR pointers, tests).</summary>
        public bool ReadInputHub = true;
        /// <summary>Input is ignored (e.g. while the in-game editor has the mouse and keyboard).</summary>
        public bool InputBlocked;

        public UiSystem(GpuDevice gpu, UploadRing uploads, UiFontFamily font = null, UiFontFamily bold = null)
        {
            Text = new UiTextEngine(font ?? UiFontFamily.SystemSans());
            if (bold != null) Text.Add(bold);
            else { try { Text.Add(UiFontFamily.SystemSans(bold: true)); } catch (Exception e) { Log.Warn("UI: no bold system font: " + e.Message); } }
            Renderer = new UiRenderer(gpu, uploads, Text);
            Ui = new Ui(Text);
            UseSystemClipboard();
        }

        /// <summary>Text fields copy and paste through SDL's clipboard (the system's).</summary>
        public static void UseSystemClipboard()
        {
            UiInput.GetClipboard = () => { try { return SDL3.SDL_HasClipboardText() ? SDL3.SDL_GetClipboardText() ?? "" : ""; } catch { return ""; } };
            UiInput.SetClipboard = s => { try { SDL3.SDL_SetClipboardText(s ?? ""); } catch { } };
        }

        /// <summary>Starts the frame for a target of the given pixel size; scale = target pixels per UI unit (UI scale,
        /// high-DPI), so the UI is laid out in a (pixelWidth / scale) x (pixelHeight / scale) space.</summary>
        public Ui Begin(float pixelWidth, float pixelHeight, float dt, float scale = 1f)
        {
            if (scale <= 0) scale = 1;
            float w = pixelWidth / scale, h = pixelHeight / scale;
            if (ReadInputHub)
            {
                if (InputBlocked) { Input.ClearPointers(); Input.ClearButtons(); }
                else UiInputFromHub.Read(Input, w / Math.Max(1, InputHub.WindowWidth));
            }
            Ui.Scale = scale;
            Ui.BeginFrame(w, h, dt, Input);
            return Ui;
        }

        public void End(SDL_GPUCommandBuffer* cmd, GpuTexture target)
        {
            Ui.EndFrame();
            Renderer.Render(cmd, target, Ui.Canvas);
        }

        public void Dispose()
        {
            Renderer.Dispose();
            Text.Dispose();
        }
    }
}
