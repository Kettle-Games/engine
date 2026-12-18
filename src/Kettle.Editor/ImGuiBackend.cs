using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Kettle.Input;
using Kettle.Render;
using SDL;
using static SDL.SDL3;

namespace Kettle.Editor
{
    /// <summary>Dear ImGui on Kettle: input from the InputHub (so replays drive it too), drawing with SDL GPU straight onto
    /// the backbuffer after the game's frame. Buffers grow and are reused; nothing is allocated per frame here.</summary>
    public sealed unsafe class ImGuiBackend : IDisposable
    {
        const string Shader = @"
cbuffer U : register(b0, space1) { float4x4 proj; };
struct VIn { float2 pos : TEXCOORD0; float2 uv : TEXCOORD1; float4 col : TEXCOORD2; };
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; float4 col : TEXCOORD1; };
float3 ToLinear(float3 c) { return select(c <= 0.04045, c / 12.92, pow((c + 0.055) / 1.055, 2.4)); }
VOut vs(VIn i) { VOut o; o.pos = mul(proj, float4(i.pos, 0, 1)); o.uv = i.uv; o.col = float4(ToLinear(i.col.rgb), i.col.a); return o; }
Texture2D tex : register(t0, space2); SamplerState smp : register(s0, space2);
cbuffer P : register(b0, space3) { float4 texMode; };   // x: 1 = the texture is already linear (the frost backdrop); y: saturation
float4 ps(VOut i) : SV_Target {
    float4 t = tex.Sample(smp, i.uv);
    float3 c = texMode.x > 0.5 ? t.rgb : ToLinear(t.rgb);
    if (texMode.x > 0.5) { float l = dot(c, float3(0.2126, 0.7152, 0.0722)); c = max(l + (c - l) * texMode.y, 0); }
    return float4(c, t.a) * i.col;
}";

        readonly GpuDevice gpu;
        readonly GpuPipeline pipeline;
        readonly GpuShader vs, ps;
        readonly SDL_GPUSampler* sampler;
        GpuTexture fontTexture;
        GpuBuffer vb, ib;
        readonly UploadRing uploads;
        readonly Dictionary<IntPtr, GpuTexture> textures = new Dictionary<IntPtr, GpuTexture>();
        public readonly IntPtr Context;
        public float Scale = 1f;

        // scancode → ImGuiKey (the keys the editor's widgets use)
        static readonly (int sc, ImGuiKey key)[] KeyMap = BuildKeyMap();
        readonly bool[] keyState = new bool[512];

        public ImGuiBackend(GpuDevice gpu, UploadRing uploads, float scale)
        {
            this.gpu = gpu; this.uploads = uploads; Scale = scale;
            Context = ImGui.CreateContext();
            ImGui.SetCurrentContext(Context);
            var io = ImGui.GetIO();
            io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
            io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
            io.NativePtr->IniFilename = null;   // layout isn't saved next to the game
            LoadFonts(io, scale);
            Theme.Current.ApplyStyle(scale);

            vs = new GpuShader(gpu, BuiltinShaders.Compile(Shader, "vs", false, "imgui"), false, "vs", 0, 1);
            ps = new GpuShader(gpu, BuiltinShaders.Compile(Shader, "ps", true, "imgui"), true, "ps", 1, 1);
            var layout = new VertexLayout
            {
                Attributes = new[]
                {
                    new SDL_GPUVertexAttribute { location = 0, buffer_slot = 0, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2, offset = 0 },
                    new SDL_GPUVertexAttribute { location = 1, buffer_slot = 0, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2, offset = 8 },
                    new SDL_GPUVertexAttribute { location = 2, buffer_slot = 0, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_UBYTE4_NORM, offset = 16 },
                },
                Buffers = new[] { new SDL_GPUVertexBufferDescription { slot = 0, pitch = (uint)sizeof(ImDrawVert), input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX } },
            };
            var state = new RenderState
            {
                Cull = CullMode.Off, ZTest = CompareFunc.Disabled, ColorMask = 15, Blend = true,
                SrcColor = BlendFactor.SrcAlpha, DstColor = BlendFactor.OneMinusSrcAlpha, SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.OneMinusSrcAlpha,
            };
            var targets = new TargetFormats { Color0 = GpuDevice.BackbufferFormat, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            pipeline = new GpuPipeline(gpu, vs, ps, layout, state, targets);
            var sci = new SDL_GPUSamplerCreateInfo
            {
                min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
                address_mode_u = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_v = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_w = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
            };
            sampler = SDL_CreateGPUSampler(gpu.Handle, &sci);
            BuildFontTexture(io);
        }

        /// <summary>The editor's faces (from the theme): UI text, bold for titles, mono for numbers and paths, and an icon
        /// face (Segoe Fluent Icons / MDL2 on Windows; codepoints in <see cref="Icons"/>). Missing faces fall back to the UI one.</summary>
        public static ImFontPtr UiFont, BoldFont, MonoFont, IconFont, BigFont;
        public static bool HasIcons;
        static GCHandle iconRanges, textRanges;

        internal static string FindFont(string[] names)
        {
            if (names == null) return null;
            string[] dirs = { Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "/System/Library/Fonts", "/usr/share/fonts/truetype/dejavu" };
            foreach (var n in names)
            {
                if (Path.IsPathRooted(n) && File.Exists(n)) return n;
                foreach (var d in dirs) { if (string.IsNullOrEmpty(d)) continue; var p = Path.Combine(d, n); if (File.Exists(p)) return p; }
            }
            return null;
        }

        static void LoadFonts(ImGuiIOPtr io, float scale)
        {
            var t = Theme.Current;
            io.Fonts.Clear();
            ImFontPtr Add(string[] names, float px, ushort* ranges = null)
            {
                var f = FindFont(names);
                if (f == null) return default;
                return ranges != null ? io.Fonts.AddFontFromFileTTF(f, MathF.Round(px * scale), null, (IntPtr)ranges) : io.Fonts.AddFontFromFileTTF(f, MathF.Round(px * scale));
            }
            // Latin, Latin Extended-A, punctuation (… · – —), arrows, maths, shapes
            if (!textRanges.IsAllocated) textRanges = GCHandle.Alloc(new ushort[] { 0x20, 0xFF, 0x100, 0x17F, 0x2000, 0x206F, 0x2190, 0x21FF, 0x2200, 0x22FF, 0x25A0, 0x25FF, 0 }, GCHandleType.Pinned);
            var tr = (ushort*)textRanges.AddrOfPinnedObject();
            UiFont = Add(t.UiFonts, t.FontSize, tr);
            if (UiFont.NativePtr == null)
            {
                var cfg = ImGuiNative.ImFontConfig_ImFontConfig();
                cfg->SizePixels = MathF.Round(13 * scale);
                UiFont = io.Fonts.AddFontDefault(cfg);
                ImGuiNative.ImFontConfig_destroy(cfg);
            }
            BoldFont = Add(t.BoldFonts, t.FontSize, tr); if (BoldFont.NativePtr == null) BoldFont = UiFont;
            BigFont = Add(t.BoldFonts, t.FontSize * 1.3f, tr); if (BigFont.NativePtr == null) BigFont = BoldFont;
            MonoFont = Add(t.MonoFonts, t.MonoSize, tr); if (MonoFont.NativePtr == null) MonoFont = UiFont;
            if (!iconRanges.IsAllocated) iconRanges = GCHandle.Alloc(new ushort[] { 0xE700, 0xF8FF, 0 }, GCHandleType.Pinned);
            IconFont = Add(t.IconFonts, t.FontSize * 1.15f, (ushort*)iconRanges.AddrOfPinnedObject());
            HasIcons = IconFont.NativePtr != null;
            if (!HasIcons) IconFont = UiFont;
        }

        /// <summary>Rebuilds the font atlas for the current theme (its faces or sizes changed). Between frames only.</summary>
        public void RebuildFonts()
        {
            ImGui.SetCurrentContext(Context);
            var io = ImGui.GetIO();
            gpu.WaitIdle();
            fontTexture?.Dispose(); fontTexture = null;
            LoadFonts(io, Scale);
            BuildFontTexture(io);
        }

        /// <summary>Marks a registered texture as linear (sampled as it is, not decoded from sRGB) with a saturation boost:
        /// the frost backdrop.</summary>
        public void SetLinear(IntPtr id, float saturate) { linearIds[id] = saturate; }
        readonly Dictionary<IntPtr, float> linearIds = new Dictionary<IntPtr, float>();

        /// <summary>Points a registered id at another texture (the frost backdrop is recreated on resize).</summary>
        public void Update(IntPtr id, GpuTexture t) { textures[id] = t; }

        void BuildFontTexture(ImGuiIOPtr io)
        {
            io.Fonts.GetTexDataAsRGBA32(out byte* pixels, out int w, out int h, out int bpp);
            fontTexture = GpuTexture.Create(gpu, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, w, h, 1, 1, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            fontTexture.Upload(new ReadOnlySpan<byte>(pixels, w * h * bpp));
            var id = (IntPtr)1;
            textures[id] = fontTexture;
            io.Fonts.SetTexID(id);
            io.Fonts.ClearTexData();
        }

        /// <summary>A texture ImGui.Image can show.</summary>
        public IntPtr Register(GpuTexture t)
        {
            var id = (IntPtr)(textures.Count + 1);
            textures[id] = t;
            return id;
        }

        // ------------------------------------------------------------------ input

        /// <summary>Feeds this frame's input (from the hub) and starts an ImGui frame.</summary>
        /// <summary>When set, ImGui lays out for this size instead of the window's (a VR screen).</summary>
        public Vector2? DisplayOverride;
        /// <summary>When true, the mouse comes from <see cref="VrPointerOn"/>/<see cref="VrPointer"/>/<see cref="VrDown"/> (a
        /// controller ray on a VR screen) instead of the hub; the keyboard still comes from the hub.</summary>
        public bool UseVrPointer, VrPointerOn, VrDown;
        public Vector2 VrPointer;
        public float VrScroll;
        bool vrWasDown;

        /// <summary>A frame begun and not yet rendered (Play/Edit can flip between the two halves of a frame).</summary>
        public bool FrameOpen { get; private set; }

        public void NewFrame(float dt, bool acceptInput)
        {
            ImGui.SetCurrentContext(Context);
            if (FrameOpen) ImGui.EndFrame();   // the last one was never drawn: close it rather than nest frames
            FrameOpen = true;
            var io = ImGui.GetIO();
            io.DisplaySize = DisplayOverride ?? new Vector2(gpu.Width, gpu.Height);
            io.DisplayFramebufferScale = Vector2.One;
            io.DeltaTime = dt > 0 ? dt : 1f / 60f;
            if (acceptInput)
            {
                if (UseVrPointer)
                {
                    if (VrPointerOn) io.AddMousePosEvent(VrPointer.X, VrPointer.Y); else io.AddMousePosEvent(-float.MaxValue, -float.MaxValue);
                    bool vrDown = VrPointerOn && VrDown;
                    if (vrDown != vrWasDown) { vrWasDown = vrDown; io.AddMouseButtonEvent(0, vrDown); }
                    if (VrScroll != 0) io.AddMouseWheelEvent(0, VrScroll);
                }
                else
                {
                    if (vrWasDown) { vrWasDown = false; io.AddMouseButtonEvent(0, false); }
                    // a Kettle.UI layer over the panels (the editor's menus) takes the pointer where it is
                    if (PointerTaken != null && PointerTaken(InputHub.MouseX, InputHub.MouseY)) io.AddMousePosEvent(-float.MaxValue, -float.MaxValue);
                    else io.AddMousePosEvent(InputHub.MouseX, InputHub.MouseY);
                    var mb = InputHub.MouseButtons;
                    for (int b = 0; b < 3; b++) if (mb.Pressed[b] || mb.Released[b] || mb.Down[b] != io.MouseDown[b]) io.AddMouseButtonEvent(b, mb.Down[b]);
                    if (InputHub.ScrollX != 0 || InputHub.ScrollY != 0) io.AddMouseWheelEvent(InputHub.ScrollX, InputHub.ScrollY);
                }
                var down = InputHub.Keys.Down;
                foreach (var (sc, key) in KeyMap)
                    if (down[sc] != keyState[sc]) { keyState[sc] = down[sc]; io.AddKeyEvent(key, down[sc]); }
                io.AddKeyEvent(ImGuiKey.ModCtrl, down[224] || down[228]);
                io.AddKeyEvent(ImGuiKey.ModShift, down[225] || down[229]);
                io.AddKeyEvent(ImGuiKey.ModAlt, down[226] || down[230]);
                io.AddKeyEvent(ImGuiKey.ModSuper, down[227] || down[231]);
                for (int i = 0; i < InputHub.TextLength; i++)
                {
                    char ch = InputHub.Text[i];
                    if (ch >= 32) io.AddInputCharacterUTF16(ch);
                }
            }
            else io.AddMousePosEvent(-float.MaxValue, -float.MaxValue);
            ImGui.NewFrame();
        }

        static (int, ImGuiKey)[] BuildKeyMap()
        {
            var l = new List<(int, ImGuiKey)>();
            for (int i = 0; i < 26; i++) l.Add((4 + i, ImGuiKey.A + i));
            for (int i = 0; i < 9; i++) l.Add((30 + i, ImGuiKey._1 + i));
            l.Add((39, ImGuiKey._0));
            for (int i = 0; i < 12; i++) l.Add((58 + i, ImGuiKey.F1 + i));
            l.Add((40, ImGuiKey.Enter)); l.Add((41, ImGuiKey.Escape)); l.Add((42, ImGuiKey.Backspace)); l.Add((43, ImGuiKey.Tab));
            l.Add((44, ImGuiKey.Space)); l.Add((45, ImGuiKey.Minus)); l.Add((46, ImGuiKey.Equal)); l.Add((54, ImGuiKey.Comma)); l.Add((55, ImGuiKey.Period));
            l.Add((73, ImGuiKey.Insert)); l.Add((74, ImGuiKey.Home)); l.Add((75, ImGuiKey.PageUp)); l.Add((76, ImGuiKey.Delete));
            l.Add((77, ImGuiKey.End)); l.Add((78, ImGuiKey.PageDown)); l.Add((79, ImGuiKey.RightArrow)); l.Add((80, ImGuiKey.LeftArrow));
            l.Add((81, ImGuiKey.DownArrow)); l.Add((82, ImGuiKey.UpArrow)); l.Add((88, ImGuiKey.KeypadEnter));
            l.Add((224, ImGuiKey.LeftCtrl)); l.Add((225, ImGuiKey.LeftShift)); l.Add((226, ImGuiKey.LeftAlt)); l.Add((227, ImGuiKey.LeftSuper));
            l.Add((228, ImGuiKey.RightCtrl)); l.Add((229, ImGuiKey.RightShift)); l.Add((230, ImGuiKey.RightAlt)); l.Add((231, ImGuiKey.RightSuper));
            return l.ToArray();
        }

        // ------------------------------------------------------------------ draw

        /// <summary>Whether a display-pixel point belongs to something drawn over ImGui (it then sees no mouse there).</summary>
        public static Func<float, float, bool> PointerTaken;

        /// <summary>Ends the ImGui frame and draws it onto the backbuffer (call between the game's frame and present).</summary>
        public void Render() { if (Prepare()) Draw(gpu.Backbuffer, false); }

        /// <summary>Ends the ImGui frame and uploads its geometry; then <see cref="Draw"/> it into one or more targets.</summary>
        public bool Prepare()
        {
            ImGui.SetCurrentContext(Context);
            ImGui.Render();
            FrameOpen = false;
            var dd = ImGui.GetDrawData();
            if (dd.CmdListsCount == 0 || dd.TotalVtxCount == 0) return false;
            int vbytes = dd.TotalVtxCount * sizeof(ImDrawVert), ibytes = dd.TotalIdxCount * sizeof(ushort);
            if (vb == null || vb.Size < vbytes) { vb?.Dispose(); vb = new GpuBuffer(gpu, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, Math.Max(vbytes * 3 / 2, 1 << 16)); }
            if (ib == null || ib.Size < ibytes) { ib?.Dispose(); ib = new GpuBuffer(gpu, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_INDEX, Math.Max(ibytes * 3 / 2, 1 << 15)); }
            int vo = 0, io = 0;
            for (int n = 0; n < dd.CmdListsCount; n++)
            {
                var cl = dd.CmdLists[n];
                uploads.Upload(vb, new ReadOnlySpan<ImDrawVert>((void*)cl.VtxBuffer.Data, cl.VtxBuffer.Size), vo);
                uploads.Upload(ib, new ReadOnlySpan<ushort>((void*)cl.IdxBuffer.Data, cl.IdxBuffer.Size), io);
                vo += cl.VtxBuffer.Size * sizeof(ImDrawVert); io += cl.IdxBuffer.Size * sizeof(ushort);
            }
            uploads.Flush(gpu.Cmd);
            return true;
        }

        /// <summary>Draws the prepared frame into an sRGB RGBA8 target (the backbuffer, or a VR screen with <paramref name="clear"/>).</summary>
        public void Draw(GpuTexture target, bool clear, bool transparent = false)
        {
            var dd = ImGui.GetDrawData();
            var cmd = gpu.Cmd;
            var ct = new SDL_GPUColorTargetInfo { texture = target.Handle, load_op = clear ? SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR : SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
                clear_color = transparent ? default : new SDL_FColor { r = 0.035f, g = 0.04f, b = 0.05f, a = 1f } };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, pipeline.Handle);
            var vp = new SDL_GPUViewport { x = 0, y = 0, w = dd.DisplaySize.X, h = dd.DisplaySize.Y, min_depth = 0, max_depth = 1 };
            SDL_SetGPUViewport(pass, &vp);
            float L = dd.DisplayPos.X, R = L + dd.DisplaySize.X, T = dd.DisplayPos.Y, B = T + dd.DisplaySize.Y;
            var proj = new Matrix4x4(
                2f / (R - L), 0, 0, 0,
                0, 2f / (T - B), 0, 0,
                0, 0, 0.5f, 0,
                (R + L) / (L - R), (T + B) / (B - T), 0.5f, 1f);
            SDL_PushGPUVertexUniformData(cmd, 0, (nint)(&proj), (uint)sizeof(Matrix4x4));
            var vbind = new SDL_GPUBufferBinding { buffer = vb.Handle, offset = 0 };
            SDL_BindGPUVertexBuffers(pass, 0, &vbind, 1);
            var ibind = new SDL_GPUBufferBinding { buffer = ib.Handle, offset = 0 };
            SDL_BindGPUIndexBuffer(pass, &ibind, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_16BIT);
            IntPtr bound = IntPtr.Zero;
            int gv = 0, gi = 0;
            for (int n = 0; n < dd.CmdListsCount; n++)
            {
                var cl = dd.CmdLists[n];
                for (int c = 0; c < cl.CmdBuffer.Size; c++)
                {
                    var pc = cl.CmdBuffer[c];
                    if (pc.UserCallback != IntPtr.Zero) continue;
                    float x0 = Math.Max(0, pc.ClipRect.X - L), y0 = Math.Max(0, pc.ClipRect.Y - T);
                    float x1 = Math.Min(target.Width, pc.ClipRect.Z - L), y1 = Math.Min(target.Height, pc.ClipRect.W - T);
                    if (x1 <= x0 || y1 <= y0) continue;
                    var sr = new SDL_Rect { x = (int)x0, y = (int)y0, w = (int)(x1 - x0), h = (int)(y1 - y0) };
                    SDL_SetGPUScissor(pass, &sr);
                    if (pc.TextureId != bound && textures.TryGetValue(pc.TextureId, out var tex))
                    {
                        bound = pc.TextureId;
                        var tsb = new SDL_GPUTextureSamplerBinding { texture = tex.Handle, sampler = sampler };
                        SDL_BindGPUFragmentSamplers(pass, 0, &tsb, 1);
                        var mode = linearIds.TryGetValue(bound, out var sat) ? new Vector4(1, sat, 0, 0) : Vector4.Zero;
                        SDL_PushGPUFragmentUniformData(cmd, 0, (nint)(&mode), (uint)sizeof(Vector4));
                    }
                    SDL_DrawGPUIndexedPrimitives(pass, pc.ElemCount, 1, (uint)(gi + (int)pc.IdxOffset), gv + (int)pc.VtxOffset, 0);
                }
                gv += cl.VtxBuffer.Size; gi += cl.IdxBuffer.Size;
            }
            SDL_EndGPURenderPass(pass);
        }

        public void Dispose()
        {
            vb?.Dispose(); ib?.Dispose(); fontTexture?.Dispose();
            if (sampler != null) SDL_ReleaseGPUSampler(gpu.Handle, sampler);
            pipeline.Dispose(); vs.Dispose(); ps.Dispose();
            ImGui.DestroyContext(Context);
        }
    }
}
