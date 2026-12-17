using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;
using UnityEngine.Events;
using UnityEngine.EventSystems;

namespace UnityEngine
{
    public interface ICanvasRaycastFilter { bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera); }

    public struct UIVertex
    {
        public Vector3 position;
        public Vector3 normal;
        public Vector4 tangent;
        public Color32 color;
        public Vector4 uv0, uv1, uv2, uv3;

        static readonly Color32 s_DefaultColor = new Color32(255, 255, 255, 255);
        static readonly Vector4 s_DefaultTangent = new Vector4(1f, 0f, 0f, -1f);
        public static UIVertex simpleVert = new UIVertex
        {
            position = Vector3.zero, normal = Vector3.back, tangent = s_DefaultTangent, color = s_DefaultColor,
            uv0 = Vector4.zero, uv1 = Vector4.zero, uv2 = Vector4.zero, uv3 = Vector4.zero,
        };
    }
}

namespace UnityEngine.UI
{
    public enum CanvasUpdate { Prelayout = 0, Layout = 1, PostLayout = 2, PreRender = 3, LatePreRender = 4, MaxUpdateValue = 5 }

    public interface ICanvasElement
    {
        void Rebuild(CanvasUpdate executing);
        Transform transform { get; }
        void LayoutComplete();
        void GraphicUpdateComplete();
        bool IsDestroyed();
    }

    public interface IMeshModifier
    {
        [Obsolete("use IMeshModifier.ModifyMesh (VertexHelper verts) instead", false)] void ModifyMesh(Mesh mesh);
        void ModifyMesh(VertexHelper verts);
    }
    public interface IMaterialModifier { Material GetModifiedMaterial(Material baseMaterial); }
    public interface IMaskable { void RecalculateMasking(); }
    public interface IClippable
    {
        GameObject gameObject { get; }
        void RecalculateClipping();
        RectTransform rectTransform { get; }
        void Cull(Rect clipRect, bool validRect);
        void SetClipRect(Rect value, bool validRect);
        void SetClipSoftness(Vector2 clipSoftness);
    }
    public interface IClipper { void PerformClipping(); }

    /// <summary>Unity's mesh builder for UI graphics; streams are reused (no allocation once warm).</summary>
    public class VertexHelper : IDisposable
    {
        internal readonly List<Vector3> m_Positions = new List<Vector3>();
        internal readonly List<Color32> m_Colors = new List<Color32>();
        internal readonly List<Vector4> m_Uv0S = new List<Vector4>();
        internal readonly List<Vector4> m_Uv1S = new List<Vector4>();
        internal readonly List<Vector4> m_Uv2S = new List<Vector4>();
        internal readonly List<Vector4> m_Uv3S = new List<Vector4>();
        internal readonly List<Vector3> m_Normals = new List<Vector3>();
        internal readonly List<Vector4> m_Tangents = new List<Vector4>();
        internal readonly List<int> m_Indices = new List<int>();

        static readonly Vector4 s_DefaultTangent = new Vector4(1.0f, 0.0f, 0.0f, -1.0f);
        static readonly Vector3 s_DefaultNormal = Vector3.back;

        public VertexHelper() { }
        public VertexHelper(Mesh m) { Log.NotYet("VertexHelper(Mesh)"); }

        public void Clear()
        {
            m_Positions.Clear(); m_Colors.Clear(); m_Uv0S.Clear(); m_Uv1S.Clear(); m_Uv2S.Clear(); m_Uv3S.Clear();
            m_Normals.Clear(); m_Tangents.Clear(); m_Indices.Clear();
        }

        public int currentVertCount => m_Positions.Count;
        public int currentIndexCount => m_Indices.Count;

        public void PopulateUIVertex(ref UIVertex vertex, int i)
        {
            vertex.position = m_Positions[i]; vertex.color = m_Colors[i];
            vertex.uv0 = m_Uv0S[i]; vertex.uv1 = m_Uv1S[i]; vertex.uv2 = m_Uv2S[i]; vertex.uv3 = m_Uv3S[i];
            vertex.normal = m_Normals[i]; vertex.tangent = m_Tangents[i];
        }

        public void SetUIVertex(UIVertex vertex, int i)
        {
            m_Positions[i] = vertex.position; m_Colors[i] = vertex.color;
            m_Uv0S[i] = vertex.uv0; m_Uv1S[i] = vertex.uv1; m_Uv2S[i] = vertex.uv2; m_Uv3S[i] = vertex.uv3;
            m_Normals[i] = vertex.normal; m_Tangents[i] = vertex.tangent;
        }

        public void FillMesh(Mesh mesh) => Log.NotYet("VertexHelper.FillMesh(Mesh)");
        public void Dispose() { }

        public void AddVert(Vector3 position, Color32 color, Vector4 uv0, Vector4 uv1, Vector4 uv2, Vector4 uv3, Vector3 normal, Vector4 tangent)
        {
            m_Positions.Add(position); m_Colors.Add(color);
            m_Uv0S.Add(uv0); m_Uv1S.Add(uv1); m_Uv2S.Add(uv2); m_Uv3S.Add(uv3);
            m_Normals.Add(normal); m_Tangents.Add(tangent);
        }
        public void AddVert(Vector3 position, Color32 color, Vector4 uv0, Vector4 uv1, Vector3 normal, Vector4 tangent) => AddVert(position, color, uv0, uv1, Vector4.zero, Vector4.zero, normal, tangent);
        public void AddVert(Vector3 position, Color32 color, Vector4 uv0) => AddVert(position, color, uv0, Vector4.zero, s_DefaultNormal, s_DefaultTangent);
        public void AddVert(Vector3 position, Color32 color, Vector2 uv0) => AddVert(position, color, new Vector4(uv0.x, uv0.y, 0, 0), Vector4.zero, s_DefaultNormal, s_DefaultTangent);
        public void AddVert(Vector3 position, Color32 color, Vector4 uv0, Vector4 uv1) => AddVert(position, color, uv0, uv1, s_DefaultNormal, s_DefaultTangent);
        public void AddVert(UIVertex v) => AddVert(v.position, v.color, v.uv0, v.uv1, v.uv2, v.uv3, v.normal, v.tangent);

        public void AddTriangle(int idx0, int idx1, int idx2) { m_Indices.Add(idx0); m_Indices.Add(idx1); m_Indices.Add(idx2); }

        public void AddUIVertexQuad(UIVertex[] verts)
        {
            int start = currentVertCount;
            for (int i = 0; i < 4; i++) AddVert(verts[i]);
            AddTriangle(start, start + 1, start + 2);
            AddTriangle(start + 2, start + 3, start);
        }

        public void AddUIVertexStream(List<UIVertex> verts, List<int> indices)
        {
            if (verts != null) for (int i = 0; i < verts.Count; i++) AddVert(verts[i]);
            if (indices != null) m_Indices.AddRange(indices);
        }

        public void AddUIVertexTriangleStream(List<UIVertex> verts)
        {
            if (verts == null) return;
            int start = currentVertCount;
            for (int i = 0; i < verts.Count; i++) { AddVert(verts[i]); m_Indices.Add(start + i); }
        }

        public void GetUIVertexStream(List<UIVertex> stream)
        {
            if (stream == null) return;
            stream.Clear();
            var v = new UIVertex();
            for (int i = 0; i < m_Indices.Count; i++) { PopulateUIVertex(ref v, m_Indices[i]); stream.Add(v); }
        }
    }

    /// <summary>
    /// Base of everything drawn by a Canvas. Geometry is built (OnPopulateMesh + IMeshModifier) into a cached
    /// mesh in the graphic's local space when dirty; <see cref="UIWorld"/> transforms it into canvas space and
    /// batches it.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    [RequireComponent(typeof(CanvasRenderer))]
    public abstract partial class Graphic : UIBehaviour, ICanvasElement
    {
        static Material s_DefaultUI;
        static readonly VertexHelper s_VertexHelper = new VertexHelper();
        static readonly List<Component> s_Modifiers = new List<Component>();

        [SerializeField] protected Material m_Material;
        [SerializeField] Color m_Color = Color.white;
        [SerializeField] bool m_RaycastTarget = true;
        [SerializeField] Vector4 m_RaycastPadding;

        [NonSerialized] protected bool m_SkipLayoutUpdate, m_SkipMaterialUpdate;
        [NonSerialized] RectTransform m_RectTransform;
        [NonSerialized] CanvasRenderer m_CanvasRenderer;
        [NonSerialized] Canvas m_Canvas;
        [NonSerialized] int m_CanvasVersion = -1;
        [NonSerialized] bool m_VertsDirty, m_MaterialDirty;
        [NonSerialized] protected UnityAction m_OnDirtyLayoutCallback, m_OnDirtyVertsCallback, m_OnDirtyMaterialCallback;

        // ---- engine state (UIWorld)
        [NonSerialized] internal UIVertex[] meshVerts = Array.Empty<UIVertex>();
        [NonSerialized] internal int meshVertCount;
        [NonSerialized] internal int[] meshIndices = Array.Empty<int>();
        [NonSerialized] internal int meshIndexCount;
        [NonSerialized] internal int meshVersion;
        [NonSerialized] internal int depthValue = -1;
        [NonSerialized] internal int drawStamp;
        [NonSerialized] internal bool registered;

        public static Material defaultGraphicMaterial => s_DefaultUI ??= Canvas.GetDefaultCanvasMaterial();

        public virtual Color color { get => m_Color; set { if (m_Color == value) return; m_Color = value; SetVerticesDirty(); } }
        public virtual bool raycastTarget { get => m_RaycastTarget; set { m_RaycastTarget = value; } }
        public Vector4 raycastPadding { get => m_RaycastPadding; set => m_RaycastPadding = value; }
        protected bool useLegacyMeshGeneration { get; set; }
        public int depth => depthValue;

        public RectTransform rectTransform
        {
            get
            {
                if (ReferenceEquals(m_RectTransform, null) || m_RectTransform.destroyed) m_RectTransform = go?.transform as RectTransform;
                return m_RectTransform;
            }
        }

        public Canvas canvas
        {
            get
            {
                if (m_CanvasVersion != UIWorld.hierarchyVersion) { m_Canvas = Canvas.FindFor(transform); m_CanvasVersion = UIWorld.hierarchyVersion; }
                return m_Canvas;
            }
        }

        public CanvasRenderer canvasRenderer
        {
            get
            {
                if (ReferenceEquals(m_CanvasRenderer, null) || m_CanvasRenderer.destroyed)
                {
                    m_CanvasRenderer = GetComponent<CanvasRenderer>();
                    if (m_CanvasRenderer == null && go != null) m_CanvasRenderer = go.AddComponent<CanvasRenderer>();
                }
                return m_CanvasRenderer;
            }
        }

        public virtual Material defaultMaterial => defaultGraphicMaterial;
        public virtual Material material
        {
            get => m_Material != null ? m_Material : defaultMaterial;
            set { if (m_Material == value) return; m_Material = value; SetMaterialDirty(); }
        }
        public virtual Material materialForRendering
        {
            get
            {
                var mat = material;
                var list = s_ModifierScratch;
                GetComponents(list);
                for (int i = 0; i < list.Count; i++) if (list[i] is IMaterialModifier mm) mat = mm.GetModifiedMaterial(mat);
                list.Clear();
                return mat;
            }
        }
        static readonly List<Component> s_ModifierScratch = new List<Component>();
        /// <summary>The material the renderer should use, null = the built-in UI/Default.</summary>
        internal virtual Material EngineMaterial => m_Material;
        public virtual Texture mainTexture => null;   // null = white

        // ---------------------------------------------------------------- dirtying
        public virtual void SetAllDirty()
        {
            if (m_SkipLayoutUpdate) m_SkipLayoutUpdate = false; else SetLayoutDirty();
            if (m_SkipMaterialUpdate) m_SkipMaterialUpdate = false; else SetMaterialDirty();
            SetVerticesDirty();
            SetRaycastDirty();
        }
        public virtual void SetLayoutDirty()
        {
            if (!IsActive()) return;
            LayoutRebuilder.MarkLayoutForRebuild(rectTransform);
            m_OnDirtyLayoutCallback?.Invoke();
        }
        public virtual void SetVerticesDirty()
        {
            if (!IsActive()) return;
            m_VertsDirty = true;
            CanvasUpdateRegistry.RegisterCanvasElementForGraphicRebuild(this);
            m_OnDirtyVertsCallback?.Invoke();
        }
        public virtual void SetMaterialDirty()
        {
            if (!IsActive()) return;
            m_MaterialDirty = true;
            CanvasUpdateRegistry.RegisterCanvasElementForGraphicRebuild(this);
            m_OnDirtyMaterialCallback?.Invoke();
        }
        public void SetRaycastDirty() { }

        public void RegisterDirtyLayoutCallback(UnityAction action) => m_OnDirtyLayoutCallback += action;
        public void UnregisterDirtyLayoutCallback(UnityAction action) => m_OnDirtyLayoutCallback -= action;
        public void RegisterDirtyVerticesCallback(UnityAction action) => m_OnDirtyVertsCallback += action;
        public void UnregisterDirtyVerticesCallback(UnityAction action) => m_OnDirtyVertsCallback -= action;
        public void RegisterDirtyMaterialCallback(UnityAction action) => m_OnDirtyMaterialCallback += action;
        public void UnregisterDirtyMaterialCallback(UnityAction action) => m_OnDirtyMaterialCallback -= action;

        protected override void OnRectTransformDimensionsChange()
        {
            if (!go.activeInHierarchy) return;
            if (CanvasUpdateRegistry.IsRebuildingLayout()) SetVerticesDirty();
            else { SetVerticesDirty(); SetLayoutDirty(); }
        }
        protected override void OnBeforeTransformParentChanged() { LayoutRebuilder.MarkLayoutForRebuild(rectTransform); }
        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            m_CanvasVersion = -1;
            if (!IsActive()) return;
            SetAllDirty();
        }
        protected override void OnCanvasHierarchyChanged() { m_CanvasVersion = -1; }
        public virtual void OnCullingChanged() { if (!canvasRenderer.cull && (m_VertsDirty || m_MaterialDirty)) CanvasUpdateRegistry.RegisterCanvasElementForGraphicRebuild(this); }

        // ---------------------------------------------------------------- rebuild
        public virtual void Rebuild(CanvasUpdate update)
        {
            if (canvasRenderer == null) return;
            if (update != CanvasUpdate.PreRender) return;
            if (m_VertsDirty) { UpdateGeometry(); m_VertsDirty = false; }
            if (m_MaterialDirty) { UpdateMaterial(); m_MaterialDirty = false; }
        }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }

        protected virtual void UpdateMaterial() { UIWorld.MarkDirty(this); }

        protected virtual void UpdateGeometry()
        {
            var vh = s_VertexHelper;
            vh.Clear();
            var rt = rectTransform;
            if (rt != null)
            {
                var r = rt.rect;
                if (r.width >= 0 && r.height >= 0) OnPopulateMesh(vh);
            }
            s_Modifiers.Clear();
            GetComponents(s_Modifiers);
            for (int i = 0; i < s_Modifiers.Count; i++)
                if (s_Modifiers[i] is IMeshModifier mm)
                {
                    try { mm.ModifyMesh(vh); }
                    catch (Exception e) { Log.Exception(e, s_Modifiers[i].GetType().Name + ".ModifyMesh"); }
                }
            s_Modifiers.Clear();
            StoreMesh(vh);
        }

        internal void StoreMesh(VertexHelper vh)
        {
            int n = vh.currentVertCount;
            if (meshVerts.Length < n) meshVerts = new UIVertex[Math.Max(n, meshVerts.Length * 2)];
            var v = new UIVertex();
            for (int i = 0; i < n; i++) { vh.PopulateUIVertex(ref v, i); meshVerts[i] = v; }
            meshVertCount = n;
            int ni = vh.currentIndexCount;
            if (meshIndices.Length < ni) meshIndices = new int[Math.Max(ni, meshIndices.Length * 2)];
            vh.m_Indices.CopyTo(meshIndices);
            meshIndexCount = ni;
            meshVersion++;
            UIWorld.MarkDirty(this);
        }

        protected virtual void OnPopulateMesh(VertexHelper vh)
        {
            var r = GetPixelAdjustedRect();
            var v = new Vector4(r.x, r.y, r.x + r.width, r.y + r.height);
            Color32 color32 = color;
            vh.Clear();
            vh.AddVert(new Vector3(v.x, v.y), color32, new Vector2(0f, 0f));
            vh.AddVert(new Vector3(v.x, v.w), color32, new Vector2(0f, 1f));
            vh.AddVert(new Vector3(v.z, v.w), color32, new Vector2(1f, 1f));
            vh.AddVert(new Vector3(v.z, v.y), color32, new Vector2(1f, 0f));
            vh.AddTriangle(0, 1, 2);
            vh.AddTriangle(2, 3, 0);
        }
        [Obsolete("Use OnPopulateMesh(VertexHelper vh) instead.", false)]
        protected virtual void OnPopulateMesh(Mesh m) => Log.NotYet("Graphic.OnPopulateMesh(Mesh)");

        protected override void OnDidApplyAnimationProperties() { SetAllDirty(); }
        public virtual void SetNativeSize() { }

        // ---------------------------------------------------------------- lifecycle
        protected override void OnEnable()
        {
            base.OnEnable();
            m_CanvasVersion = -1;
            UIWorld.Register(this);
            SetAllDirty();
        }
        protected override void OnDisable()
        {
            UIWorld.Unregister(this);
            depthValue = -1;
            LayoutRebuilder.MarkLayoutForRebuild(rectTransform);
            base.OnDisable();
        }
        protected override void OnDestroy()
        {
            CanvasUpdateRegistry.UnRegisterCanvasElementForRebuild(this);
            base.OnDestroy();
        }

        // ---------------------------------------------------------------- raycast
        static readonly List<Component> s_RaycastComponents = new List<Component>();
        public virtual bool Raycast(Vector2 sp, Camera eventCamera)
        {
            if (!isActiveAndEnabled) return false;
            var t = transform;
            bool ignoreParentGroups = false, continueTraversal = true;
            int start = s_RaycastComponents.Count;
            try
            {
                while (t != null)
                {
                    s_RaycastComponents.RemoveRange(start, s_RaycastComponents.Count - start);
                    var comps = t.go.components;
                    for (int i = 0; i < comps.Count; i++) s_RaycastComponents.Add(comps[i]);
                    for (int i = start; i < s_RaycastComponents.Count; i++)
                    {
                        var c = s_RaycastComponents[i];
                        if (c is Canvas cv && cv.overrideSorting) continueTraversal = false;
                        if (!(c is ICanvasRaycastFilter filter)) continue;
                        bool valid = true;
                        if (c is CanvasGroup group)
                        {
                            if (!group.enabled) continue;
                            if (!ignoreParentGroups && group.ignoreParentGroups) { ignoreParentGroups = true; valid = filter.IsRaycastLocationValid(sp, eventCamera); }
                            else if (!ignoreParentGroups) valid = filter.IsRaycastLocationValid(sp, eventCamera);
                        }
                        else if (c is Behaviour b && !b.isActiveAndEnabled) continue;
                        else valid = filter.IsRaycastLocationValid(sp, eventCamera);
                        if (!valid) return false;
                    }
                    t = continueTraversal ? t.parentRef : null;
                }
                return true;
            }
            finally { s_RaycastComponents.RemoveRange(start, s_RaycastComponents.Count - start); }
        }

        public Vector2 PixelAdjustPoint(Vector2 point)
        {
            var c = canvas;
            if (c == null || c.renderMode == RenderMode.WorldSpace || c.scaleFactor == 0.0f || !c.pixelPerfect) return point;
            return RectTransformUtility.PixelAdjustPoint(point, transform, c);
        }
        public Rect GetPixelAdjustedRect()
        {
            var c = canvas;
            if (c == null || c.renderMode == RenderMode.WorldSpace || c.scaleFactor == 0.0f || !c.pixelPerfect) return rectTransform.rect;
            return RectTransformUtility.PixelAdjustRect(rectTransform, c);
        }

        // ---------------------------------------------------------------- tweens (CanvasRenderer colour)
        public virtual void CrossFadeColor(Color targetColor, float duration, bool ignoreTimeScale, bool useAlpha) => CrossFadeColor(targetColor, duration, ignoreTimeScale, useAlpha, true);
        public virtual void CrossFadeColor(Color targetColor, float duration, bool ignoreTimeScale, bool useAlpha, bool useRGB)
        {
            var cr = canvasRenderer;
            if (cr == null || (!useRGB && !useAlpha)) return;
            var current = cr.GetColor();
            if (current.Equals(targetColor)) { UIWorld.CancelTween(cr); return; }
            if (!useRGB) targetColor = new Color(current.r, current.g, current.b, targetColor.a);
            else if (!useAlpha) targetColor = new Color(targetColor.r, targetColor.g, targetColor.b, current.a);
            UIWorld.StartTween(cr, targetColor, duration, ignoreTimeScale);
        }
        public virtual void CrossFadeAlpha(float alpha, float duration, bool ignoreTimeScale)
            => CrossFadeColor(new Color(1, 1, 1, alpha), duration, ignoreTimeScale, true, false);

        internal override void CopyTo(Component target, Cloner.Map map)
        {
            base.CopyTo(target, map);
        }
    }

    public abstract partial class MaskableGraphic : Graphic, IClippable, IMaskable, IMaterialModifier
    {
        [Serializable] public class CullStateChangedEvent : UnityEvent<bool> { }

        [SerializeField] bool m_Maskable = true;
        [SerializeField] CullStateChangedEvent m_OnCullStateChanged = new CullStateChangedEvent();
        [NonSerialized] protected bool m_ShouldRecalculateStencil = true;
        [NonSerialized] protected Material m_MaskMaterial;
        [NonSerialized] protected bool m_IncludeForMasking;
        [NonSerialized] protected int m_StencilValue;
        [NonSerialized] bool m_IsMaskingGraphic;

        public CullStateChangedEvent onCullStateChanged { get => m_OnCullStateChanged; set => m_OnCullStateChanged = value; }
        public bool maskable { get => m_Maskable; set { if (m_Maskable == value) return; m_Maskable = value; UIWorld.MarkHierarchyDirty(); SetMaterialDirty(); } }
        public bool isMaskingGraphic { get => m_IsMaskingGraphic; set => m_IsMaskingGraphic = value; }

        public virtual Material GetModifiedMaterial(Material baseMaterial) => baseMaterial;
        public virtual void Cull(Rect clipRect, bool validRect)
        {
            bool cull = !validRect || !clipRect.Overlaps(RootCanvasRect(), true);
            UpdateCull(cull);
        }
        internal void UpdateCull(bool cull)
        {
            var cr = canvasRenderer;
            if (cr == null || cr.cull == cull) return;
            cr.cull = cull;
            m_OnCullStateChanged.Invoke(cull);
            OnCullingChanged();
        }
        Rect RootCanvasRect() => rectTransform.rect;
        public virtual void SetClipRect(Rect clipRect, bool validRect) { UIWorld.MarkHierarchyDirty(); }
        public virtual void SetClipSoftness(Vector2 clipSoftness) { UIWorld.MarkHierarchyDirty(); }
        public virtual void RecalculateClipping() { UIWorld.MarkHierarchyDirty(); }
        public virtual void RecalculateMasking() { m_ShouldRecalculateStencil = true; UIWorld.MarkHierarchyDirty(); SetMaterialDirty(); }
        public virtual void ParentMaskStateChanged() => RecalculateMasking();

        protected override void OnEnable() { base.OnEnable(); m_ShouldRecalculateStencil = true; }
        protected override void OnDisable() { m_ShouldRecalculateStencil = true; base.OnDisable(); }
        protected override void OnTransformParentChanged() { base.OnTransformParentChanged(); m_ShouldRecalculateStencil = true; }
        protected override void OnCanvasHierarchyChanged() { base.OnCanvasHierarchyChanged(); m_ShouldRecalculateStencil = true; }
    }

    /// <summary>Base of mesh effects (Unity's BaseMeshEffect): ModifyMesh runs after the graphic's OnPopulateMesh.</summary>
    [ExecuteAlways]
    public abstract class BaseMeshEffect : UIBehaviour, IMeshModifier
    {
        [NonSerialized] Graphic m_Graphic;
        protected Graphic graphic { get { if (m_Graphic == null) m_Graphic = GetComponent<Graphic>(); return m_Graphic; } }

        protected override void OnEnable() { base.OnEnable(); if (graphic != null) graphic.SetVerticesDirty(); }
        protected override void OnDisable() { if (graphic != null) graphic.SetVerticesDirty(); base.OnDisable(); }
        protected override void OnDidApplyAnimationProperties() { if (graphic != null) graphic.SetVerticesDirty(); base.OnDidApplyAnimationProperties(); }
        public virtual void ModifyMesh(Mesh mesh) => Log.NotYet("BaseMeshEffect.ModifyMesh(Mesh)");
        public abstract void ModifyMesh(VertexHelper vh);
    }
}
