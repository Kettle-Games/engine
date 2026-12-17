using Kettle;
using System;
using Kettle.Compat;

namespace UnityEngine.UI
{
    /// <summary>Sprite image: simple, 9-sliced, tiled and filled (horizontal, vertical, radial 90/180/360).</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    [AddComponentMenu("UI/Image", 11)]
    public class Image : MaskableGraphic, ILayoutElement, ICanvasRaycastFilter
    {
        public enum Type { Simple, Sliced, Tiled, Filled }
        public enum FillMethod { Horizontal, Vertical, Radial90, Radial180, Radial360 }
        public enum OriginHorizontal { Left, Right }
        public enum OriginVertical { Bottom, Top }
        public enum Origin90 { BottomLeft, TopLeft, TopRight, BottomRight }
        public enum Origin180 { Bottom, Left, Top, Right }
        public enum Origin360 { Bottom, Right, Top, Left }

        [SerializeField] Sprite m_Sprite;
        [NonSerialized] Sprite m_OverrideSprite;
        [SerializeField] Type m_Type = Type.Simple;
        [SerializeField] bool m_PreserveAspect;
        [SerializeField] bool m_FillCenter = true;
        [SerializeField] FillMethod m_FillMethod = FillMethod.Radial360;
        [Range(0, 1)] [SerializeField] float m_FillAmount = 1.0f;
        [SerializeField] bool m_FillClockwise = true;
        [SerializeField] int m_FillOrigin;
        [SerializeField] bool m_UseSpriteMesh;
        [SerializeField] float m_PixelsPerUnitMultiplier = 1.0f;
        float m_AlphaHitTestMinimumThreshold;
        float m_CachedReferencePixelsPerUnit = 100;

        public Sprite sprite
        {
            get => m_Sprite;
            set
            {
                if (ReferenceEquals(m_Sprite, value) && (m_Sprite != null || value == null)) return;
                m_Sprite = value;
                SetAllDirty();
            }
        }
        public void DisableSpriteOptimizations() { }
        public Sprite overrideSprite { get => activeSprite; set { if (ReferenceEquals(m_OverrideSprite, value)) return; m_OverrideSprite = value; SetAllDirty(); } }
        Sprite activeSprite => m_OverrideSprite != null ? m_OverrideSprite : m_Sprite;
        public Type type { get => m_Type; set { if (m_Type == value) return; m_Type = value; SetVerticesDirty(); } }
        public bool preserveAspect { get => m_PreserveAspect; set { if (m_PreserveAspect == value) return; m_PreserveAspect = value; SetVerticesDirty(); } }
        public bool fillCenter { get => m_FillCenter; set { if (m_FillCenter == value) return; m_FillCenter = value; SetVerticesDirty(); } }
        public FillMethod fillMethod { get => m_FillMethod; set { if (m_FillMethod == value) return; m_FillMethod = value; SetVerticesDirty(); m_FillOrigin = 0; } }
        public float fillAmount { get => m_FillAmount; set { value = Mathf.Clamp01(value); if (m_FillAmount == value) return; m_FillAmount = value; SetVerticesDirty(); } }
        public bool fillClockwise { get => m_FillClockwise; set { if (m_FillClockwise == value) return; m_FillClockwise = value; SetVerticesDirty(); } }
        public int fillOrigin { get => m_FillOrigin; set { if (m_FillOrigin == value) return; m_FillOrigin = value; SetVerticesDirty(); } }
        [Obsolete] public float eventAlphaThreshold { get => 1 - alphaHitTestMinimumThreshold; set => alphaHitTestMinimumThreshold = 1 - value; }
        public float alphaHitTestMinimumThreshold { get => m_AlphaHitTestMinimumThreshold; set => m_AlphaHitTestMinimumThreshold = value; }
        public bool useSpriteMesh { get => m_UseSpriteMesh; set { if (m_UseSpriteMesh == value) return; m_UseSpriteMesh = value; SetVerticesDirty(); } }
        public float pixelsPerUnitMultiplier { get => m_PixelsPerUnitMultiplier; set { m_PixelsPerUnitMultiplier = Mathf.Max(0.01f, value); SetVerticesDirty(); } }

        public static Material defaultETC1GraphicMaterial => null;

        public override Texture mainTexture
        {
            get
            {
                var s = activeSprite;
                if (s == null) return null;
                return UIBridge.SpriteTexture(s);
            }
        }
        public bool hasBorder { get { var s = activeSprite; return s != null && UIBridge.SpriteBorder(s).sqrMagnitude > 0f; } }

        public float pixelsPerUnit
        {
            get
            {
                float spritePixelsPerUnit = 100;
                var s = activeSprite;
                if (s != null) spritePixelsPerUnit = UIBridge.SpritePixelsPerUnit(s);
                var c = canvas;
                if (c != null) m_CachedReferencePixelsPerUnit = c.referencePixelsPerUnit;
                return spritePixelsPerUnit / m_CachedReferencePixelsPerUnit;
            }
        }
        protected float multipliedPixelsPerUnit => pixelsPerUnit * m_PixelsPerUnitMultiplier;

        public override Material material
        {
            get => m_Material != null ? m_Material : defaultMaterial;
            set => base.material = value;
        }

        public virtual void OnBeforeSerialize() { }
        public virtual void OnAfterDeserialize()
        {
            if (m_FillOrigin < 0) m_FillOrigin = 0;
            m_FillAmount = Mathf.Clamp01(m_FillAmount);
        }

        public override void SetNativeSize()
        {
            var s = activeSprite;
            if (s == null) return;
            var r = UIBridge.SpriteRect(s);
            float w = r.width / pixelsPerUnit, h = r.height / pixelsPerUnit;
            rectTransform.anchorMax = rectTransform.anchorMin;
            rectTransform.sizeDelta = new Vector2(w, h);
            SetAllDirty();
        }

        // ---------------------------------------------------------------- mesh
        protected override void OnPopulateMesh(VertexHelper toFill)
        {
            toFill.Clear();
            var s = activeSprite;
            if (s == null) { base.OnPopulateMesh(toFill); return; }
            switch (m_Type)
            {
                case Type.Simple: GenerateSimpleSprite(toFill, m_PreserveAspect); break;
                case Type.Sliced: GenerateSlicedSprite(toFill); break;
                case Type.Tiled: GenerateTiledSprite(toFill); break;
                case Type.Filled: GenerateFilledSprite(toFill, m_PreserveAspect); break;
            }
        }

        Vector4 OuterUV(Sprite s)
        {
            var tex = UIBridge.SpriteTexture(s);
            if (tex == null) return new Vector4(0, 0, 1, 1);
            float tw = UIBridge.TextureWidth(tex), th = UIBridge.TextureHeight(tex);
            if (tw <= 0 || th <= 0) return new Vector4(0, 0, 1, 1);
            var tr = UIBridge.SpriteTextureRect(s);
            return new Vector4(tr.x / tw, tr.y / th, tr.xMax / tw, tr.yMax / th);
        }
        Vector4 InnerUV(Sprite s)
        {
            var tex = UIBridge.SpriteTexture(s);
            if (tex == null) return new Vector4(0, 0, 1, 1);
            float tw = UIBridge.TextureWidth(tex), th = UIBridge.TextureHeight(tex);
            if (tw <= 0 || th <= 0) return new Vector4(0, 0, 1, 1);
            var tr = UIBridge.SpriteTextureRect(s);
            var b = UIBridge.SpriteBorder(s);
            return new Vector4((tr.x + b.x) / tw, (tr.y + b.y) / th, (tr.xMax - b.z) / tw, (tr.yMax - b.w) / th);
        }

        Vector4 GetDrawingDimensions(bool shouldPreserveAspect)
        {
            var s = activeSprite;
            var size = s == null ? Vector2.zero : UIBridge.SpriteRect(s).size;
            var r = GetPixelAdjustedRect();
            if (shouldPreserveAspect && size.sqrMagnitude > 0.0f) PreserveSpriteAspectRatio(ref r, size);
            return new Vector4(r.x, r.y, r.x + r.width, r.y + r.height);
        }

        void PreserveSpriteAspectRatio(ref Rect rect, Vector2 spriteSize)
        {
            float spriteRatio = spriteSize.x / spriteSize.y;
            float rectRatio = rect.width / rect.height;
            var pivot = rectTransform.pivot;
            if (spriteRatio > rectRatio)
            {
                float oldHeight = rect.height;
                rect.height = rect.width * (1.0f / spriteRatio);
                rect.y += (oldHeight - rect.height) * pivot.y;
            }
            else
            {
                float oldWidth = rect.width;
                rect.width = rect.height * spriteRatio;
                rect.x += (oldWidth - rect.width) * pivot.x;
            }
        }

        void GenerateSimpleSprite(VertexHelper vh, bool lPreserveAspect)
        {
            var v = GetDrawingDimensions(lPreserveAspect);
            var uv = OuterUV(activeSprite);
            Color32 c = color;
            vh.Clear();
            vh.AddVert(new Vector3(v.x, v.y), c, new Vector2(uv.x, uv.y));
            vh.AddVert(new Vector3(v.x, v.w), c, new Vector2(uv.x, uv.w));
            vh.AddVert(new Vector3(v.z, v.w), c, new Vector2(uv.z, uv.w));
            vh.AddVert(new Vector3(v.z, v.y), c, new Vector2(uv.z, uv.y));
            vh.AddTriangle(0, 1, 2);
            vh.AddTriangle(2, 3, 0);
        }

        static readonly float[] s_X = new float[4], s_Y = new float[4], s_U = new float[4], s_V = new float[4];

        void GenerateSlicedSprite(VertexHelper toFill)
        {
            if (!hasBorder) { GenerateSimpleSprite(toFill, false); return; }
            var s = activeSprite;
            var outer = OuterUV(s);
            var inner = InnerUV(s);
            var border = UIBridge.SpriteBorder(s);
            var rect = GetPixelAdjustedRect();
            var adjustedBorders = GetAdjustedBorders(border / multipliedPixelsPerUnit, rect);

            s_X[0] = 0; s_X[3] = rect.width; s_X[1] = adjustedBorders.x; s_X[2] = rect.width - adjustedBorders.z;
            s_Y[0] = 0; s_Y[3] = rect.height; s_Y[1] = adjustedBorders.y; s_Y[2] = rect.height - adjustedBorders.w;
            for (int i = 0; i < 4; ++i) { s_X[i] += rect.x; s_Y[i] += rect.y; }
            s_U[0] = outer.x; s_U[1] = inner.x; s_U[2] = inner.z; s_U[3] = outer.z;
            s_V[0] = outer.y; s_V[1] = inner.y; s_V[2] = inner.w; s_V[3] = outer.w;

            toFill.Clear();
            Color32 c = color;
            for (int x = 0; x < 3; ++x)
            {
                int x2 = x + 1;
                for (int y = 0; y < 3; ++y)
                {
                    if (!m_FillCenter && x == 1 && y == 1) continue;
                    int y2 = y + 1;
                    AddQuad(toFill, new Vector2(s_X[x], s_Y[y]), new Vector2(s_X[x2], s_Y[y2]), c, new Vector2(s_U[x], s_V[y]), new Vector2(s_U[x2], s_V[y2]));
                }
            }
        }

        void GenerateTiledSprite(VertexHelper toFill)
        {
            var s = activeSprite;
            var outer = OuterUV(s);
            var inner = InnerUV(s);
            var border = UIBridge.SpriteBorder(s);
            var spriteSize = UIBridge.SpriteRect(s).size;
            var rect = GetPixelAdjustedRect();
            float tileWidth = (spriteSize.x - border.x - border.z) / multipliedPixelsPerUnit;
            float tileHeight = (spriteSize.y - border.y - border.w) / multipliedPixelsPerUnit;
            border = GetAdjustedBorders(border / multipliedPixelsPerUnit, rect);
            Color32 c = color;
            toFill.Clear();
            float xMin = border.x, xMax = rect.width - border.z, yMin = border.y, yMax = rect.height - border.w;
            if (tileWidth <= 0) tileWidth = xMax - xMin;
            if (tileHeight <= 0) tileHeight = yMax - yMin;
            if (m_FillCenter && tileWidth > 0 && tileHeight > 0)
            {
                long nTilesW = (long)Math.Ceiling((xMax - xMin) / tileWidth), nTilesH = (long)Math.Ceiling((yMax - yMin) / tileHeight);
                if (nTilesW * nTilesH > 16000) { nTilesW = Math.Min(nTilesW, 126); nTilesH = Math.Min(nTilesH, 126); }
                var uvMin = new Vector2(inner.x, inner.y);
                for (long j = 0; j < nTilesH; j++)
                {
                    float y1 = yMin + j * tileHeight, y2 = Mathf.Min(yMin + (j + 1) * tileHeight, yMax);
                    for (long i = 0; i < nTilesW; i++)
                    {
                        float x1 = xMin + i * tileWidth, x2 = Mathf.Min(xMin + (i + 1) * tileWidth, xMax);
                        var uvMax = new Vector2(inner.x + (inner.z - inner.x) * (x2 - x1) / tileWidth, inner.y + (inner.w - inner.y) * (y2 - y1) / tileHeight);
                        AddQuad(toFill, new Vector2(x1, y1) + rect.position, new Vector2(x2, y2) + rect.position, c, uvMin, uvMax);
                    }
                }
            }
            if (hasBorder)
            {
                // corners and stretched edges (edges are stretched, not tiled)
                s_X[0] = 0; s_X[1] = xMin; s_X[2] = xMax; s_X[3] = rect.width;
                s_Y[0] = 0; s_Y[1] = yMin; s_Y[2] = yMax; s_Y[3] = rect.height;
                s_U[0] = outer.x; s_U[1] = inner.x; s_U[2] = inner.z; s_U[3] = outer.z;
                s_V[0] = outer.y; s_V[1] = inner.y; s_V[2] = inner.w; s_V[3] = outer.w;
                for (int x = 0; x < 3; ++x)
                    for (int y = 0; y < 3; ++y)
                    {
                        if (x == 1 && y == 1) continue;
                        AddQuad(toFill, new Vector2(s_X[x], s_Y[y]) + rect.position, new Vector2(s_X[x + 1], s_Y[y + 1]) + rect.position, c,
                                new Vector2(s_U[x], s_V[y]), new Vector2(s_U[x + 1], s_V[y + 1]));
                    }
            }
        }

        static void AddQuad(VertexHelper vh, Vector2 posMin, Vector2 posMax, Color32 color, Vector2 uvMin, Vector2 uvMax)
        {
            int start = vh.currentVertCount;
            vh.AddVert(new Vector3(posMin.x, posMin.y, 0), color, new Vector2(uvMin.x, uvMin.y));
            vh.AddVert(new Vector3(posMin.x, posMax.y, 0), color, new Vector2(uvMin.x, uvMax.y));
            vh.AddVert(new Vector3(posMax.x, posMax.y, 0), color, new Vector2(uvMax.x, uvMax.y));
            vh.AddVert(new Vector3(posMax.x, posMin.y, 0), color, new Vector2(uvMax.x, uvMin.y));
            vh.AddTriangle(start, start + 1, start + 2);
            vh.AddTriangle(start + 2, start + 3, start);
        }

        Vector4 GetAdjustedBorders(Vector4 border, Rect adjustedRect)
        {
            var original = rectTransform.rect;
            for (int axis = 0; axis <= 1; axis++)
            {
                float borderScaleRatio;
                if (original.size[axis] != 0)
                {
                    borderScaleRatio = adjustedRect.size[axis] / original.size[axis];
                    border[axis] *= borderScaleRatio;
                    border[axis + 2] *= borderScaleRatio;
                }
                float combinedBorders = border[axis] + border[axis + 2];
                if (adjustedRect.size[axis] < combinedBorders && combinedBorders != 0)
                {
                    borderScaleRatio = adjustedRect.size[axis] / combinedBorders;
                    border[axis] *= borderScaleRatio;
                    border[axis + 2] *= borderScaleRatio;
                }
            }
            return border;
        }

        // ---- filled
        void GenerateFilledSprite(VertexHelper toFill, bool preserveAspect)
        {
            toFill.Clear();
            if (m_FillAmount < 0.001f) return;
            var v = GetDrawingDimensions(preserveAspect);
            var outer = OuterUV(activeSprite);
            Color32 c = color;
            float tx0 = outer.x, ty0 = outer.y, tx1 = outer.z, ty1 = outer.w;

            if (m_FillMethod == FillMethod.Horizontal || m_FillMethod == FillMethod.Vertical)
            {
                if (m_FillMethod == FillMethod.Horizontal)
                {
                    float fill = (tx1 - tx0) * m_FillAmount;
                    if (m_FillOrigin == 1) { v.x = v.z - (v.z - v.x) * m_FillAmount; tx0 = tx1 - fill; }
                    else { v.z = v.x + (v.z - v.x) * m_FillAmount; tx1 = tx0 + fill; }
                }
                else
                {
                    float fill = (ty1 - ty0) * m_FillAmount;
                    if (m_FillOrigin == 1) { v.y = v.w - (v.w - v.y) * m_FillAmount; ty0 = ty1 - fill; }
                    else { v.w = v.y + (v.w - v.y) * m_FillAmount; ty1 = ty0 + fill; }
                }
                AddQuad(toFill, new Vector2(v.x, v.y), new Vector2(v.z, v.w), c, new Vector2(tx0, ty0), new Vector2(tx1, ty1));
                return;
            }

            // radial: a fan from the pivot (centre, edge middle or corner) over the swept part of the rectangle
            float total, start; Vector2 p;
            float cx = (v.x + v.z) * 0.5f, cy = (v.y + v.w) * 0.5f;
            int o = m_FillOrigin;
            switch (m_FillMethod)
            {
                case FillMethod.Radial90:
                    total = 90;
                    switch (o & 3)
                    {
                        default: p = new Vector2(v.x, v.y); start = 90; break;   // BottomLeft
                        case 1: p = new Vector2(v.x, v.w); start = 360; break;   // TopLeft
                        case 2: p = new Vector2(v.z, v.w); start = 270; break;   // TopRight
                        case 3: p = new Vector2(v.z, v.y); start = 180; break;   // BottomRight
                    }
                    break;
                case FillMethod.Radial180:
                    total = 180;
                    switch (o & 3)
                    {
                        default: p = new Vector2(cx, v.y); start = 180; break;   // Bottom
                        case 1: p = new Vector2(v.x, cy); start = 90; break;     // Left
                        case 2: p = new Vector2(cx, v.w); start = 360; break;    // Top
                        case 3: p = new Vector2(v.z, cy); start = 270; break;    // Right
                    }
                    break;
                default:
                    total = 360; p = new Vector2(cx, cy);
                    switch (o & 3)
                    {
                        default: start = 270; break;  // Bottom
                        case 1: start = 0; break;     // Right
                        case 2: start = 90; break;    // Top
                        case 3: start = 180; break;   // Left
                    }
                    break;
            }
            float sweep = total * m_FillAmount;
            if (!m_FillClockwise) start -= total;   // the other end of the range, sweeping counter-clockwise
            float dir = m_FillClockwise ? -1f : 1f;
            RadialFan(toFill, v, new Vector4(tx0, ty0, tx1, ty1), p, start, dir * sweep, c);
        }

        static readonly Vector2[] s_Fan = new Vector2[8];
        static readonly float[] s_FanKey = new float[8];

        static void RadialFan(VertexHelper vh, Vector4 r, Vector4 uv, Vector2 pivot, float startDeg, float sweepDeg, Color32 c)
        {
            float a0 = startDeg * Mathf.Deg2Rad, a1 = (startDeg + sweepDeg) * Mathf.Deg2Rad;
            float absSweep = Mathf.Abs(sweepDeg);
            int n = 0;
            s_Fan[n] = Hit(r, pivot, a0); s_FanKey[n++] = 0;
            // rectangle corners inside the sweep, ordered along it
            for (int i = 0; i < 4; i++)
            {
                var corner = new Vector2(i == 0 || i == 3 ? r.x : r.z, i < 2 ? r.y : r.w);
                var d = corner - pivot;
                if (d.sqrMagnitude < 1e-8f) continue;
                float ang = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
                float rel = (ang - startDeg) * Mathf.Sign(sweepDeg == 0 ? 1 : sweepDeg);
                rel = ((rel % 360f) + 360f) % 360f;
                if (rel > 1e-4f && rel < absSweep - 1e-4f) { s_Fan[n] = corner; s_FanKey[n++] = rel; }
            }
            s_Fan[n] = Hit(r, pivot, a1); s_FanKey[n++] = absSweep;
            // insertion sort by key
            for (int i = 1; i < n; i++)
            {
                var kp = s_Fan[i]; float k = s_FanKey[i]; int j = i - 1;
                while (j >= 0 && s_FanKey[j] > k) { s_Fan[j + 1] = s_Fan[j]; s_FanKey[j + 1] = s_FanKey[j]; j--; }
                s_Fan[j + 1] = kp; s_FanKey[j + 1] = k;
            }
            int baseIndex = vh.currentVertCount;
            vh.AddVert(new Vector3(pivot.x, pivot.y), c, MapUV(r, uv, pivot));
            for (int i = 0; i < n; i++) vh.AddVert(new Vector3(s_Fan[i].x, s_Fan[i].y), c, MapUV(r, uv, s_Fan[i]));
            for (int i = 0; i < n - 1; i++) vh.AddTriangle(baseIndex, baseIndex + 1 + i, baseIndex + 2 + i);
        }

        static Vector2 MapUV(Vector4 r, Vector4 uv, Vector2 p)
        {
            float tx = r.z > r.x ? (p.x - r.x) / (r.z - r.x) : 0, ty = r.w > r.y ? (p.y - r.y) / (r.w - r.y) : 0;
            return new Vector2(Mathf.Lerp(uv.x, uv.z, tx), Mathf.Lerp(uv.y, uv.w, ty));
        }

        static Vector2 Hit(Vector4 r, Vector2 p, float a)
        {
            float dx = Mathf.Cos(a), dy = Mathf.Sin(a);
            float t = float.MaxValue;
            if (dx > 1e-6f) t = Mathf.Min(t, (r.z - p.x) / dx); else if (dx < -1e-6f) t = Mathf.Min(t, (r.x - p.x) / dx);
            if (dy > 1e-6f) t = Mathf.Min(t, (r.w - p.y) / dy); else if (dy < -1e-6f) t = Mathf.Min(t, (r.y - p.y) / dy);
            if (t == float.MaxValue || t < 0) t = 0;
            return new Vector2(p.x + dx * t, p.y + dy * t);
        }

        // ---------------------------------------------------------------- ILayoutElement
        public virtual void CalculateLayoutInputHorizontal() { }
        public virtual void CalculateLayoutInputVertical() { }
        public virtual float minWidth => (m_Type == Type.Sliced || m_Type == Type.Tiled) && activeSprite != null ? (UIBridge.SpriteBorder(activeSprite).x + UIBridge.SpriteBorder(activeSprite).z) / pixelsPerUnit : 0;
        public virtual float preferredWidth
        {
            get
            {
                var s = activeSprite;
                if (s == null) return 0;
                if (m_Type == Type.Sliced || m_Type == Type.Tiled) return (UIBridge.SpriteBorder(s).x + UIBridge.SpriteBorder(s).z) / pixelsPerUnit;
                return UIBridge.SpriteRect(s).size.x / pixelsPerUnit;
            }
        }
        public virtual float flexibleWidth => -1;
        public virtual float minHeight => (m_Type == Type.Sliced || m_Type == Type.Tiled) && activeSprite != null ? (UIBridge.SpriteBorder(activeSprite).y + UIBridge.SpriteBorder(activeSprite).w) / pixelsPerUnit : 0;
        public virtual float preferredHeight
        {
            get
            {
                var s = activeSprite;
                if (s == null) return 0;
                if (m_Type == Type.Sliced || m_Type == Type.Tiled) return (UIBridge.SpriteBorder(s).y + UIBridge.SpriteBorder(s).w) / pixelsPerUnit;
                return UIBridge.SpriteRect(s).size.y / pixelsPerUnit;
            }
        }
        public virtual float flexibleHeight => -1;
        public virtual int layoutPriority => 0;

        public virtual bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
        {
            if (m_AlphaHitTestMinimumThreshold <= 0) return true;
            if (m_AlphaHitTestMinimumThreshold > 1) return false;
            Log.NotYet("Image.alphaHitTestMinimumThreshold (texture reads)");
            return true;
        }
    }


    [RequireComponent(typeof(CanvasRenderer))]
    [AddComponentMenu("UI/Raw Image", 12)]
    public class RawImage : MaskableGraphic
    {
        [SerializeField] Texture m_Texture;
        [SerializeField] Rect m_UVRect = new Rect(0f, 0f, 1f, 1f);

        public override Texture mainTexture => m_Texture;
        public Texture texture { get => m_Texture; set { if (m_Texture == value) return; m_Texture = value; SetVerticesDirty(); SetMaterialDirty(); } }
        public Rect uvRect { get => m_UVRect; set { if (m_UVRect == value) return; m_UVRect = value; SetVerticesDirty(); } }

        public override void SetNativeSize()
        {
            var tex = mainTexture;
            if (tex == null) return;
            int w = Mathf.RoundToInt(UIBridge.TextureWidth(tex) * uvRect.width), h = Mathf.RoundToInt(UIBridge.TextureHeight(tex) * uvRect.height);
            rectTransform.anchorMax = rectTransform.anchorMin;
            rectTransform.sizeDelta = new Vector2(w, h);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            var r = GetPixelAdjustedRect();
            var v = new Vector4(r.x, r.y, r.x + r.width, r.y + r.height);
            Color32 c = color;
            var u = m_UVRect;
            vh.AddVert(new Vector3(v.x, v.y), c, new Vector2(u.xMin, u.yMin));
            vh.AddVert(new Vector3(v.x, v.w), c, new Vector2(u.xMin, u.yMax));
            vh.AddVert(new Vector3(v.z, v.w), c, new Vector2(u.xMax, u.yMax));
            vh.AddVert(new Vector3(v.z, v.y), c, new Vector2(u.xMax, u.yMin));
            vh.AddTriangle(0, 1, 2);
            vh.AddTriangle(2, 3, 0);
        }
    }
}
