using Kettle;
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Kettle.Compat
{
    /// <summary>One vertex of a UI draw list: position in the draw's local space (see <see cref="UICanvasDraw.localToWorld"/>),
    /// colour (gamma-space bytes, CanvasGroup/CanvasRenderer alpha already applied), uv0 (xy = texture uv; TMP: w = SDF scale,
    /// negative = bold), uv1 (Image/GlassPanel data; TMP: face-texture uv).</summary>
    public struct UIDrawVertex
    {
        public Vector3 position;
        public Color32 color;
        public Vector4 uv0;
        public Vector4 uv1;
    }

    public enum UIStencilCompare : byte { Disabled = 0, Always, Equal }
    public enum UIStencilOp : byte { Keep = 0, Replace, Zero }

    /// <summary>Stencil state of a batch (uGUI Mask). Disabled = no stencil test or write.</summary>
    public struct UIStencil : IEquatable<UIStencil>
    {
        public UIStencilCompare compare;
        public UIStencilOp pass;
        public byte reference, readMask, writeMask;
        public bool Equals(UIStencil o) => compare == o.compare && pass == o.pass && reference == o.reference && readMask == o.readMask && writeMask == o.writeMask;
        public override bool Equals(object o) => o is UIStencil s && Equals(s);
        public override int GetHashCode() => HashCode.Combine(compare, pass, reference, readMask, writeMask);
        public override string ToString() => compare == UIStencilCompare.Disabled ? "none" : $"{compare} {pass} ref={reference} r={readMask} w={writeMask}";
    }

    /// <summary>The shape a uGUI Mask cuts: what its graphic covers, when that is a plain shape a clip can stand for.</summary>
    public enum UIMaskShape : byte { Unknown = 0, Rect, Circle }

    /// <summary>A Mask in a draw: its shape, its graphic's rect in the draw's local space, the mask it sits inside.</summary>
    public struct UIMask
    {
        public UIMaskShape shape;
        public Rect rect;
        public int parent;   // index in UICanvasDraw.masks, -1 = none
        public override string ToString() => $"{shape} {rect} parent={parent}";
    }

    /// <summary>A run of triangles with one material/texture/clip/stencil state, drawn in list order.</summary>
    public sealed class UIBatch
    {
        public int indexStart, indexCount;
        /// <summary>null = the built-in UI/Default material. TMP text: the font material (TMPro/Distance Field…).</summary>
        public Material material;
        /// <summary>_MainTex; null = white. TMP: the font atlas.</summary>
        public Texture texture;
        public bool isText;
        /// <summary>RectMask2D: clip in the draw's local space (UI shaders' _ClipRect = (xMin, yMin, xMax, yMax)), softness in the same units.</summary>
        public bool clip;
        public Rect clipRect;
        public Vector2 clipSoftness;
        public UIStencil stencil;
        /// <summary>False for a Mask's stencil writes when showMaskGraphic is off, and for every un-mask pass.</summary>
        public bool colorWrite = true;
        /// <summary>Discard fragments with alpha below ~0 (UNITY_UI_ALPHACLIP): masks writing stencil.</summary>
        public bool alphaClip;
        /// <summary>The Mask this batch is drawn inside (index in <see cref="UICanvasDraw.masks"/>, -1 = none); for a mask's
        /// own write or pop (<see cref="maskOp"/> 1 / 2), the mask written or popped.</summary>
        public int mask = -1;
        /// <summary>0 = graphics, 1 = a Mask writing its stencil (its graphic), 2 = a Mask's stencil cleared.</summary>
        public byte maskOp;
        public override string ToString() => $"[{indexStart}+{indexCount}] mat={(material != null ? material.name : "default")} tex={(texture != null ? texture.name : "white")} clip={(clip ? clipRect.ToString() : "-")} stencil={stencil} cw={colorWrite} mask={mask}/{maskOp}";
    }

    /// <summary>
    /// What the renderer draws for one canvas (or one world-space TextMeshPro). Vertices/indices are valid until
    /// the next <see cref="UIWorld.Prepare"/>; <see cref="version"/> changes whenever their contents changed
    /// (re-upload only then). Draw <see cref="batches"/> in order with alpha blending (SrcAlpha, OneMinusSrcAlpha),
    /// no depth write; overlay draws: ortho(0, screenWidth, 0, screenHeight) × localToWorld.
    /// </summary>
    public class UICanvasDraw
    {
        /// <summary>The canvas (null for a world-space TextMeshPro).</summary>
        public Canvas canvas;
        public RenderMode renderMode;
        /// <summary>ScreenSpaceCamera: its camera. WorldSpace: null (every camera that sees its layer draws it).</summary>
        public Camera camera;
        public int sortingOrder, sortingLayerID;
        /// <summary>Draw-local → world (overlay: → screen pixels, origin bottom-left).</summary>
        public Matrix4x4 localToWorld = Matrix4x4.identity;
        public UIDrawVertex[] vertices = new UIDrawVertex[256];
        public int vertexCount;
        public int[] indices = new int[384];
        public int indexCount;
        public readonly List<UIBatch> batches = new List<UIBatch>();
        /// <summary>The Masks of this draw (rebuilt every Prepare; indices match <see cref="UIBatch.mask"/>).</summary>
        public readonly List<UIMask> masks = new List<UIMask>();
        public int version;
        /// <summary>The GameObject's layer (world-space draws: for camera culling masks).</summary>
        public int layer;
        public override string ToString() => $"{(canvas != null ? canvas.name : "text")} {renderMode} order={sortingOrder} v={vertexCount} i={indexCount} batches={batches.Count}";
    }

    /// <summary>
    /// The uGUI/TMP frame: CanvasScaler + root canvas sizing → layout rebuild → graphic rebuild →
    /// Canvas.willRenderCanvases → draw lists. Runs once per frame from Application.onBeforeRender (after
    /// LateUpdate); the renderer may also call <see cref="Prepare"/> itself (idempotent per frame).
    /// Output: <see cref="Overlay"/> (screen-space overlay canvases, back to front) and <see cref="InWorld"/>
    /// (screen-space-camera and world-space canvases, world-space TextMeshPro).
    /// </summary>
    public static class UIWorld
    {
        internal static int hierarchyVersion = 1;
        static bool hooked;
        static int preparedFrame = -1;

        static readonly List<Canvas> canvases = new List<Canvas>();
        static readonly List<TMP_Text> worldTexts = new List<TMP_Text>();
        static readonly Dictionary<Canvas, DrawBuilder> builders = new Dictionary<Canvas, DrawBuilder>();
        static readonly Dictionary<TMP_Text, UICanvasDraw> textDraws = new Dictionary<TMP_Text, UICanvasDraw>();
        static readonly List<UICanvasDraw> overlay = new List<UICanvasDraw>();
        static readonly List<UICanvasDraw> inWorld = new List<UICanvasDraw>();
        static readonly List<Canvas> drawRoots = new List<Canvas>();
        static readonly List<DrawBuilder> builderScratch = new List<DrawBuilder>();

        /// <summary>Screen-space overlay draws, back to front (sortingOrder, then creation order).</summary>
        public static IReadOnlyList<UICanvasDraw> Overlay => overlay;
        /// <summary>Screen-space-camera and world-space canvases and world-space TextMeshPro: drawn by cameras with transparents.</summary>
        public static IReadOnlyList<UICanvasDraw> InWorld => inWorld;
        /// <summary>Bumped every Prepare that changed any draw.</summary>
        public static int Version { get; private set; }

        static void Hook()
        {
            if (hooked) return;
            hooked = true;
            Application.onBeforeRender += PrepareFromLoop;
        }
        static void PrepareFromLoop() => Prepare();

        // ------------------------------------------------------------ registration
        internal static void AddCanvas(Canvas c) { Hook(); if (!canvases.Contains(c)) canvases.Add(c); BumpHierarchy(); }
        internal static void RemoveCanvas(Canvas c)
        {
            canvases.Remove(c);
            if (builders.TryGetValue(c, out var b)) { b.ClearDepths(); builders.Remove(c); }
            BumpHierarchy();
        }
        internal static void Register(Graphic g)
        {
            Hook();
            g.registered = true;
            if (g is TMP_Text t && t.IsWorldText && !worldTexts.Contains(t)) worldTexts.Add(t);
        }
        internal static void Unregister(Graphic g)
        {
            g.registered = false;
            if (g is TMP_Text t) { worldTexts.Remove(t); textDraws.Remove(t); }
        }
        internal static void MarkDirty(Graphic g) { }
        internal static void MarkHierarchyDirty() { }
        internal static void BumpHierarchy() => hierarchyVersion++;
        internal static void OnHierarchyChanged(RectTransform rt) => BumpHierarchy();

        // ------------------------------------------------------------ tweens (Graphic.CrossFadeColor)
        struct Tween { public CanvasRenderer cr; public Color from, to; public float duration, elapsed; public bool unscaled; }
        static readonly List<Tween> tweens = new List<Tween>();
        internal static void StartTween(CanvasRenderer cr, Color to, float duration, bool unscaled)
        {
            CancelTween(cr);
            if (duration <= 0f) { cr.SetColor(to); return; }
            tweens.Add(new Tween { cr = cr, from = cr.GetColor(), to = to, duration = duration, unscaled = unscaled });
        }
        internal static void CancelTween(CanvasRenderer cr)
        {
            for (int i = tweens.Count - 1; i >= 0; i--) if (ReferenceEquals(tweens[i].cr, cr)) tweens.RemoveAt(i);
        }
        static void UpdateTweens()
        {
            for (int i = tweens.Count - 1; i >= 0; i--)
            {
                var t = tweens[i];
                if (t.cr == null) { tweens.RemoveAt(i); continue; }
                t.elapsed += t.unscaled ? Time.unscaledDeltaTime : Time.deltaTime;
                float k = Mathf.Clamp01(t.elapsed / t.duration);
                t.cr.SetColor(Color.Lerp(t.from, t.to, k));
                if (k >= 1f) tweens.RemoveAt(i); else tweens[i] = t;
            }
        }

        // ------------------------------------------------------------ the frame
        /// <summary>Layout + graphics + willRenderCanvases, without building draws (Canvas.ForceUpdateCanvases).</summary>
        public static void ForceUpdateCanvases()
        {
            DriveRoots();
            CanvasUpdateRegistry.PerformUpdate();
            Canvas.RaiseWillRenderUser();
            CanvasUpdateRegistry.PerformUpdate();
        }

        /// <summary>Runs the UI part of the frame once (later calls in the same frame do nothing).</summary>
        public static void Prepare()
        {
            if (preparedFrame == Time.frameCount) return;
            preparedFrame = Time.frameCount;
            RectTransform.PlacePending();
            UpdateTweens();
            Canvas.RaiseWillRender();
            DriveRoots();
            CanvasUpdateRegistry.PerformUpdate();
            Canvas.RaiseWillRenderUser();
            CanvasUpdateRegistry.PerformUpdate();
            BuildDraws();
        }

        static void DriveRoots()
        {
            for (int i = 0; i < canvases.Count; i++)
            {
                var c = canvases[i];
                if (c == null || !c.live || !c.isRootCanvas) continue;
                var scaler = c.GetComponent<CanvasScaler>();
                if (scaler != null && scaler.isActiveAndEnabled) scaler.HandleNow();
                c.DriveRoot();
            }
        }

        static void BuildDraws()
        {
            overlay.Clear(); inWorld.Clear(); drawRoots.Clear();
            for (int i = 0; i < canvases.Count; i++)
            {
                var c = canvases[i];
                if (c == null || !c.live || !c.go.activeInHierarchy) continue;
                if (c.isRootCanvas || c.overrideSorting) drawRoots.Add(c);
            }
            // stale builders (canvas no longer a draw root)
            builderScratch.Clear();
            foreach (var kv in builders) if (!drawRoots.Contains(kv.Key)) builderScratch.Add(kv.Value);
            for (int i = 0; i < builderScratch.Count; i++) { builderScratch[i].ClearDepths(); builders.Remove(builderScratch[i].canvas); }

            bool changed = false;
            for (int i = 0; i < drawRoots.Count; i++)
            {
                var c = drawRoots[i];
                if (!builders.TryGetValue(c, out var b)) { b = new DrawBuilder(c); builders[c] = b; }
                c.renderOrderValue = i;
                changed |= b.Build();
                if (c.DrawsAsOverlay) overlay.Add(b); else inWorld.Add(b);
            }
            overlay.Sort(CompareOverlay);

            for (int i = 0; i < worldTexts.Count; i++)
            {
                var t = worldTexts[i];
                if (t == null || !t.isActiveAndEnabled) continue;
                if (!textDraws.TryGetValue(t, out var d)) { d = new TextDraw { renderMode = RenderMode.WorldSpace }; textDraws[t] = d; }
                changed |= BuildText(t, d);
                inWorld.Add(d);
            }
            if (changed) Version++;
        }

        static int CompareOverlay(UICanvasDraw a, UICanvasDraw b)
        {
            if (a.sortingOrder != b.sortingOrder) return a.sortingOrder.CompareTo(b.sortingOrder);
            return (a.canvas?.renderOrderValue ?? 0).CompareTo(b.canvas?.renderOrderValue ?? 0);
        }

        sealed class TextDraw : UICanvasDraw { public long sig = long.MinValue; }

        static bool BuildText(TMP_Text t, UICanvasDraw draw)
        {
            var d = (TextDraw)draw;
            d.localToWorld = t.transform.localToWorldMatrix;
            d.layer = t.gameObject.layer;
            d.sortingOrder = t.WorldSortingOrder;
            var mat = t.EngineMaterial; var tex = t.mainTexture;
            long sig = Sig(Sig(t.meshVersion, t.color.GetHashCode()), (mat?.GetInstanceID() ?? 0) * 31L + (tex?.GetInstanceID() ?? 0));
            if (sig == d.sig) return false;
            d.sig = sig;
            d.vertexCount = 0; d.indexCount = 0;
            Append(d, t, Matrix4x4.identity, Color.white, false);
            d.batches.Clear();
            d.batches.Add(new UIBatch { indexStart = 0, indexCount = d.indexCount, material = mat, texture = tex, isText = true });
            d.version++;
            return true;
        }

        internal static long Sig(long h, long v) => (h ^ v) * 1099511628211L + unchecked((long)0x9E3779B97F4A7C15UL);
        static long F(float f) => BitConverter.SingleToInt32Bits(f);

        /// <summary>Appends a graphic's cached mesh to a draw, transformed by m, colours multiplied by tint.</summary>
        static void Append(UICanvasDraw d, Graphic g, in Matrix4x4 m, Color tint, bool _)
        {
            int nv = g.meshVertCount, ni = g.meshIndexCount;
            if (nv == 0 || ni == 0) return;
            int baseV = d.vertexCount;
            if (d.vertices.Length < baseV + nv) Array.Resize(ref d.vertices, Math.Max(baseV + nv, d.vertices.Length * 2));
            if (d.indices.Length < d.indexCount + ni) Array.Resize(ref d.indices, Math.Max(d.indexCount + ni, d.indices.Length * 2));
            var src = g.meshVerts;
            bool white = tint.r == 1f && tint.g == 1f && tint.b == 1f && tint.a == 1f;
            for (int i = 0; i < nv; i++)
            {
                ref var v = ref src[i];
                ref var o = ref d.vertices[baseV + i];
                o.position = m.MultiplyPoint3x4(v.position);
                if (white) o.color = v.color;
                else
                {
                    var c = v.color;
                    o.color = new Color32((byte)(c.r * tint.r + 0.5f), (byte)(c.g * tint.g + 0.5f), (byte)(c.b * tint.b + 0.5f), (byte)(c.a * tint.a + 0.5f));
                }
                o.uv0 = v.uv0;
                o.uv1 = v.uv1;
            }
            var si = g.meshIndices;
            int io = d.indexCount;
            for (int i = 0; i < ni; i++) d.indices[io + i] = si[i] + baseV;
            d.vertexCount += nv;
            d.indexCount += ni;
        }

        // ------------------------------------------------------------ canvas draw builder
        internal sealed class DrawBuilder : UICanvasDraw
        {
            enum OpKind : byte { Draw, MaskWrite, MaskPop }
            struct Op
            {
                public OpKind kind;
                public Graphic g;
                public Matrix4x4 m;
                public Color tint;
                public int clip;          // index into clips, -1 = none
                public UIStencil stencil;
                public bool colorWrite, alphaClip;
                public int mask;          // index into masks, -1 = none
            }
            struct Clip { public Rect rect; public Vector2 softness; }

            Op[] ops = new Op[64]; int opCount;
            readonly List<Graphic> prevGraphics = new List<Graphic>();
            readonly List<Graphic> curGraphics = new List<Graphic>();
            readonly List<Clip> clips = new List<Clip>();
            readonly List<Component> scratch = new List<Component>();
            readonly Vector3[] corners = new Vector3[4];
            int batchCount;
            long lastSig = long.MinValue;
            int depthCounter, stamp;
            static int stampCounter;

            public DrawBuilder(Canvas c) { canvas = c; }

            /// <summary>Graphics drawn last build, in draw order (GraphicRaycaster walks these).</summary>
            internal List<Graphic> Graphics => curGraphics;

            internal void ClearDepths()
            {
                for (int i = 0; i < curGraphics.Count; i++) if (curGraphics[i] != null) curGraphics[i].depthValue = -1;
                curGraphics.Clear();
            }

            public bool Build()
            {
                var c = canvas;
                var root = c.transform;
                renderMode = c.DrawsAsOverlay ? RenderMode.ScreenSpaceOverlay : c.renderMode;
                camera = c.EffectiveCamera;
                sortingOrder = c.sortingOrder;
                sortingLayerID = c.sortingLayerID;
                layer = c.gameObject.layer;
                localToWorld = root.localToWorldMatrix;

                // collect
                prevGraphics.Clear(); prevGraphics.AddRange(curGraphics);
                curGraphics.Clear();
                opCount = 0; clips.Clear(); masks.Clear(); depthCounter = 0; stamp = ++stampCounter;
                float startAlpha = CanvasGroup.InheritedAlpha(root.parentRef);
                Collect(root, root, startAlpha, -1, 0, true, -1);
                for (int i = 0; i < prevGraphics.Count; i++)
                {
                    var g = prevGraphics[i];
                    if (g != null && g.drawStamp != stamp) g.depthValue = -1;
                }

                // signature
                long sig = Sig(opCount, clips.Count);
                for (int i = 0; i < opCount; i++)
                {
                    ref var op = ref ops[i];
                    var g = op.g;
                    sig = Sig(sig, (long)op.kind << 32 | (uint)g.GetInstanceID());
                    sig = Sig(sig, g.meshVersion);
                    sig = Sig(sig, F(op.m.m00) ^ F(op.m.m03) << 7 ^ F(op.m.m13) << 13 ^ F(op.m.m11) << 3 ^ F(op.m.m01) << 17 ^ F(op.m.m23) << 21);
                    sig = Sig(sig, F(op.tint.r) ^ F(op.tint.g) << 5 ^ F(op.tint.b) << 11 ^ F(op.tint.a) << 19);
                    sig = Sig(sig, op.clip * 131 + op.stencil.GetHashCode() + (op.colorWrite ? 7 : 0) + (op.alphaClip ? 3 : 0) + op.mask * 7907);
                    var mat = g.EngineMaterial; var tex = g.mainTexture;
                    sig = Sig(sig, (mat?.GetInstanceID() ?? 0) * 7919L + (tex?.GetInstanceID() ?? 0));
                }
                for (int i = 0; i < clips.Count; i++) sig = Sig(sig, F(clips[i].rect.x) ^ F(clips[i].rect.y) << 3 ^ F(clips[i].rect.width) << 9 ^ F(clips[i].rect.height) << 15 ^ F(clips[i].softness.x) << 20);
                if (sig == lastSig) return false;
                lastSig = sig;

                // fill
                vertexCount = 0; indexCount = 0; batchCount = 0;
                UIBatch cur = null;
                for (int i = 0; i < opCount; i++)
                {
                    ref var op = ref ops[i];
                    var g = op.g;
                    if (g.meshIndexCount == 0) continue;
                    var mat = g.EngineMaterial;
                    var tex = g.mainTexture;
                    bool hasClip = op.clip >= 0;
                    var clip = hasClip ? clips[op.clip] : default;
                    bool isText = g is TMP_Text;
                    if (cur == null || cur.material != mat || cur.texture != tex || cur.clip != hasClip || (hasClip && (cur.clipRect != clip.rect || cur.clipSoftness != clip.softness))
                        || !cur.stencil.Equals(op.stencil) || cur.colorWrite != op.colorWrite || cur.alphaClip != op.alphaClip || cur.isText != isText
                        || cur.mask != op.mask || cur.maskOp != (byte)op.kind)
                    {
                        if (batchCount == batches.Count) batches.Add(new UIBatch());
                        cur = batches[batchCount++];
                        cur.indexStart = indexCount; cur.indexCount = 0;
                        cur.material = mat; cur.texture = tex; cur.isText = isText;
                        cur.clip = hasClip; cur.clipRect = clip.rect; cur.clipSoftness = clip.softness;
                        cur.stencil = op.stencil; cur.colorWrite = op.colorWrite; cur.alphaClip = op.alphaClip;
                        cur.mask = op.mask; cur.maskOp = (byte)op.kind;
                    }
                    int before = indexCount;
                    Append(this, g, op.m, op.tint, false);
                    cur.indexCount += indexCount - before;
                }
                if (batches.Count > batchCount) batches.RemoveRange(batchCount, batches.Count - batchCount);
                version++;
                return true;
            }

            void AddOp(OpKind kind, Graphic g, in Matrix4x4 m, Color tint, int clip, UIStencil st, bool colorWrite, bool alphaClip, int mask)
            {
                if (opCount == ops.Length) Array.Resize(ref ops, ops.Length * 2);
                ops[opCount++] = new Op { kind = kind, g = g, m = m, tint = tint, clip = clip, stencil = st, colorWrite = colorWrite, alphaClip = alphaClip, mask = mask };
            }

            static UIStencil MaskWriteState(int depth)
            {
                if (depth == 0) return new UIStencil { compare = UIStencilCompare.Always, pass = UIStencilOp.Replace, reference = 1, readMask = 255, writeMask = 255 };
                int bit = 1 << depth;
                return new UIStencil { compare = UIStencilCompare.Equal, pass = UIStencilOp.Replace, reference = (byte)(bit | (bit - 1)), readMask = (byte)(bit - 1), writeMask = (byte)(bit | (bit - 1)) };
            }
            static UIStencil MaskPopState(int depth)
            {
                if (depth == 0) return new UIStencil { compare = UIStencilCompare.Always, pass = UIStencilOp.Zero, reference = 1, readMask = 255, writeMask = 255 };
                int bit = 1 << depth;
                return new UIStencil { compare = UIStencilCompare.Equal, pass = UIStencilOp.Replace, reference = (byte)(bit - 1), readMask = (byte)(bit - 1), writeMask = (byte)(bit | (bit - 1)) };
            }
            static UIStencil MaskTestState(int maskDepth)
            {
                if (maskDepth <= 0) return default;
                int v = (1 << maskDepth) - 1;
                return new UIStencil { compare = UIStencilCompare.Equal, pass = UIStencilOp.Keep, reference = (byte)v, readMask = (byte)v, writeMask = 0 };
            }

            void Collect(Transform t, Transform root, float alpha, int clip, int maskDepth, bool isRoot, int maskIndex)
            {
                var go = t.go;
                if (go == null || !go.activeInHierarchy) return;
                var comps = go.components;
                Graphic graphic = null; Mask mask = null; RectMask2D rectMask = null;
                for (int i = 0; i < comps.Count; i++)
                {
                    var c = comps[i];
                    if (c is Canvas cv && !isRoot && cv.live)
                    {
                        if (cv.overrideSorting) return;     // its own draw
                    }
                    else if (c is CanvasGroup cg && cg.live) alpha = cg.m_IgnoreParentGroups ? cg.m_Alpha : alpha * cg.m_Alpha;
                    else if (c is Graphic g) { if (graphic == null && g.enabledCalled && !(g is TMP_Text wt && wt.IsWorldText)) graphic = g; }
                    else if (c is Mask mk) { if (mask == null && mk.enabledCalled) mask = mk; }
                    else if (c is RectMask2D rm) { if (rectMask == null && rm.enabledCalled) rectMask = rm; }
                }
                if (mask != null && (graphic == null || !mask.MaskEnabled())) mask = null;

                int childClip = clip;
                if (rectMask != null && t is RectTransform mrt)
                {
                    var r = CanvasRect(mrt, root);
                    var pad = rectMask.padding;
                    r = Rect.MinMaxRect(r.xMin + pad.x, r.yMin + pad.y, r.xMax - pad.z, r.yMax - pad.w);
                    if (clip >= 0)
                    {
                        var pr = clips[clip].rect;
                        r = Rect.MinMaxRect(Mathf.Max(r.xMin, pr.xMin), Mathf.Max(r.yMin, pr.yMin), Mathf.Min(r.xMax, pr.xMax), Mathf.Min(r.yMax, pr.yMax));
                        if (r.width < 0) r.width = 0;
                        if (r.height < 0) r.height = 0;
                    }
                    clips.Add(new Clip { rect = r, softness = new Vector2(rectMask.softness.x, rectMask.softness.y) });
                    childClip = clips.Count - 1;
                    rectMask.canvasRectValue = r;
                }

                int childMaskDepth = maskDepth, childMask = maskIndex;
                Matrix4x4 m = default;
                if (graphic != null)
                {
                    m = isRoot ? Matrix4x4.identity : ((RectTransform)t).LocalToAncestor(root);
                    var cr = graphic.canvasRenderer;
                    var crc = cr != null ? cr.m_Color : Color.white;
                    var tint = new Color(crc.r, crc.g, crc.b, crc.a * alpha);
                    bool maskable = graphic is MaskableGraphic mg && mg.maskable;
                    int gClip = maskable ? childClip : -1;
                    bool culled = false;
                    if (gClip >= 0)
                    {
                        var gr = CanvasRect(graphic.rectTransform, root);
                        var cr2 = clips[gClip].rect;
                        culled = cr2.width <= 0 || cr2.height <= 0 || !gr.Overlaps(cr2, true);
                    }
                    if (graphic is MaskableGraphic mgc) mgc.UpdateCull(culled);
                    if (mask != null)
                    {
                        masks.Add(new UIMask { shape = UIMaskShapes.Of(graphic, m, tint.a), rect = CanvasRect(graphic.rectTransform, root), parent = maskIndex });
                        childMask = masks.Count - 1;
                        AddOp(OpKind.MaskWrite, graphic, m, tint, gClip, MaskWriteState(maskDepth), mask.showMaskGraphic, true, childMask);
                        childMaskDepth = maskDepth + 1;
                        graphic.depthValue = depthCounter++;
                        graphic.drawStamp = stamp;
                        curGraphics.Add(graphic);
                    }
                    else if (!culled)
                    {
                        AddOp(OpKind.Draw, graphic, m, tint, gClip, maskable ? MaskTestState(maskDepth) : default, true, false, maskable ? maskIndex : -1);
                        graphic.depthValue = depthCounter++;
                        graphic.drawStamp = stamp;
                        curGraphics.Add(graphic);
                    }
                    else graphic.depthValue = -1;
                }

                var ch = t.children;
                for (int i = 0; i < ch.Count; i++) Collect(ch[i], root, alpha, childClip, childMaskDepth, false, childMask);

                if (mask != null && childMaskDepth > maskDepth)
                    AddOp(OpKind.MaskPop, graphic, m, Color.white, -1, MaskPopState(maskDepth), false, true, childMask);
            }

            Rect CanvasRect(RectTransform rt, Transform root)
            {
                rt.GetLocalCorners(corners);
                var m = ReferenceEquals(rt, root) ? Matrix4x4.identity : rt.LocalToAncestor(root);
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                for (int i = 0; i < 4; i++)
                {
                    var p = m.MultiplyPoint3x4(corners[i]);
                    if (p.x < x0) x0 = p.x; if (p.x > x1) x1 = p.x;
                    if (p.y < y0) y0 = p.y; if (p.y > y1) y1 = p.y;
                }
                return Rect.MinMaxRect(x0, y0, x1, y1);
            }
        }

        /// <summary>The draw a canvas' graphics are collected into (its own, or its nearest draw-root ancestor's).</summary>
        internal static List<Graphic> GraphicsDrawnFor(Canvas c)
        {
            for (var x = c; x != null; x = Canvas.FindParentCanvas(x.transform.parentRef))
                if (builders.TryGetValue(x, out var b)) return b.Graphics;
            return null;
        }

        /// <summary>Debug dump of the current draws (for logs/tests).</summary>
        public static string Describe()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var d in overlay) { sb.Append("overlay ").AppendLine(d.ToString()); foreach (var b in d.batches) sb.Append("  ").AppendLine(b.ToString()); }
            foreach (var d in inWorld) { sb.Append("world ").AppendLine(d.ToString()); foreach (var b in d.batches) sb.Append("  ").AppendLine(b.ToString()); }
            return sb.ToString();
        }
    }
}
