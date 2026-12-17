using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace UnityEngine
{
    /// <summary>Base of everything drawn. Registers in <see cref="RenderWorld.Renderers"/> while enabled on an active GameObject.
    /// Per-renderer overrides (SetPropertyBlock) are kept in <see cref="PropertyBlock"/> / <see cref="PropertyBlockFor"/>.</summary>
    public partial class Renderer : Component
    {
        internal bool enabledFlag = true;
        internal int worldIndex = -1;
        Material[] sharedMats = Array.Empty<Material>();
        /// <summary>Materials this renderer created through `.material` / `.materials` (destroyed with it, like Unity).</summary>
        List<Material> ownedInstances;
        MaterialPropertyBlock block;
        Dictionary<int, MaterialPropertyBlock> blocksPerMaterial;
        bool visible;

        /// <summary>The renderer's per-object GPU cache.</summary>
        public object RendererData;
        /// <summary>Bumped when materials, property blocks or draw flags change.</summary>
        public int version;

        internal override bool EngineEnabled => enabledFlag;
        public bool enabled
        {
            get => enabledFlag;
            set { if (enabledFlag == value) return; enabledFlag = value; version++; Lifecycle.EnabledChanged(this); }
        }
        internal override void OnEngineEnable() => RenderWorld.Add(this);
        internal override void OnEngineDisable() => RenderWorld.Remove(this);
        internal override void OnEngineDestroy()
        {
            if (ownedInstances != null) foreach (var m in ownedInstances) if (m) Destroy(m);
            ownedInstances = null;
        }

        /// <summary>Instantiate: copy everything, but not the GPU cache or registration; property blocks are copied by value.</summary>
        internal override void CopyTo(Component target, Cloner.Map map)
        {
            base.CopyTo(target, map);
            var r = (Renderer)target;
            r.RendererData = null;
            r.worldIndex = -1;
            r.ownedInstances = null;
            r.visible = false;
            if (block != null) { r.block = new MaterialPropertyBlock(); r.block.CopyFrom(block); }
            if (blocksPerMaterial != null)
            {
                r.blocksPerMaterial = new Dictionary<int, MaterialPropertyBlock>();
                foreach (var kv in blocksPerMaterial) { var b = new MaterialPropertyBlock(); b.CopyFrom(kv.Value); r.blocksPerMaterial[kv.Key] = b; }
            }
            CopyExtra(r, map);
        }
        /// <summary>Subclasses reset their own caches here after Instantiate's field copy.</summary>
        internal virtual void CopyExtra(Renderer target, Cloner.Map map) { }

        // ---- materials ----
        /// <summary>The materials the renderer draws with (no copy; engine side).</summary>
        public ReadOnlySpan<Material> SharedMaterialsSpan => sharedMats;
        public int SharedMaterialCount => sharedMats.Length;
        public Material GetSharedMaterial(int i) => (uint)i < (uint)sharedMats.Length ? sharedMats[i] : null;

        public Material sharedMaterial
        {
            get => sharedMats.Length > 0 ? sharedMats[0] : null;
            set
            {
                if (sharedMats.Length == 0) sharedMats = new Material[1];
                sharedMats[0] = value;
                version++;
            }
        }
        public Material[] sharedMaterials
        {
            get => (Material[])sharedMats.Clone();
            set { sharedMats = value != null ? (Material[])value.Clone() : Array.Empty<Material>(); version++; }
        }
        public void GetSharedMaterials(List<Material> m) { m.Clear(); m.AddRange(sharedMats); }
        public void SetSharedMaterials(List<Material> m) => sharedMaterials = m?.ToArray();
        public void SetMaterials(List<Material> m) => sharedMaterials = m?.ToArray();
        public void GetMaterials(List<Material> m) { m.Clear(); m.AddRange(materials); }

        Material Instance(int i)
        {
            var src = sharedMats[i];
            if (src == null) return null;
            if (ownedInstances != null && ownedInstances.Contains(src)) return src;
            var inst = new Material(src) { name = src.name + " (Instance)" };
            ownedInstances ??= new List<Material>();
            ownedInstances.Add(inst);
            sharedMats[i] = inst;
            version++;
            return inst;
        }
        /// <summary>Like Unity: the first access clones the shared material into a per-renderer instance.</summary>
        public Material material
        {
            get => sharedMats.Length > 0 ? Instance(0) : null;
            set => sharedMaterial = value;
        }
        public Material[] materials
        {
            get
            {
                for (int i = 0; i < sharedMats.Length; i++) Instance(i);
                return (Material[])sharedMats.Clone();
            }
            set => sharedMaterials = value;
        }

        // ---- property blocks ----
        /// <summary>The whole-renderer override block (null when none). Engine side; don't modify.</summary>
        public MaterialPropertyBlock PropertyBlock => block;
        /// <summary>The override block for one material slot (falls back to the whole-renderer block).</summary>
        public MaterialPropertyBlock PropertyBlockFor(int materialIndex)
            => blocksPerMaterial != null && blocksPerMaterial.TryGetValue(materialIndex, out var b) ? b : block;
        public bool HasPropertyBlock() => (block != null && !block.isEmpty) || (blocksPerMaterial != null && blocksPerMaterial.Count > 0);
        public void SetPropertyBlock(MaterialPropertyBlock properties)
        {
            if (properties == null || properties.isEmpty) { block = null; version++; return; }
            block ??= new MaterialPropertyBlock();
            block.CopyFrom(properties);
            version++;
        }
        public void SetPropertyBlock(MaterialPropertyBlock properties, int materialIndex)
        {
            if (properties == null || properties.isEmpty) { blocksPerMaterial?.Remove(materialIndex); version++; return; }
            blocksPerMaterial ??= new Dictionary<int, MaterialPropertyBlock>();
            if (!blocksPerMaterial.TryGetValue(materialIndex, out var b)) blocksPerMaterial[materialIndex] = b = new MaterialPropertyBlock();
            b.CopyFrom(properties);
            version++;
        }
        public void GetPropertyBlock(MaterialPropertyBlock properties)
        {
            if (properties == null) return;
            if (block != null) properties.CopyFrom(block); else properties.Clear();
        }
        public void GetPropertyBlock(MaterialPropertyBlock properties, int materialIndex)
        {
            if (properties == null) return;
            if (blocksPerMaterial != null && blocksPerMaterial.TryGetValue(materialIndex, out var b)) properties.CopyFrom(b);
            else properties.Clear();
        }

        // ---- draw flags ----
        ShadowCastingMode shadowMode = ShadowCastingMode.On;
        bool receive = true;
        public ShadowCastingMode shadowCastingMode { get => shadowMode; set { shadowMode = value; version++; } }
        public bool receiveShadows { get => receive; set { receive = value; version++; } }
        public bool staticShadowCaster { get; set; }
        public uint renderingLayerMask { get; set; } = 1;
        public int rendererPriority { get; set; }
        public int sortingOrder { get; set; }
        public int sortingLayerID { get; set; }
        public string sortingLayerName { get => sortingLayerID == 0 ? "Default" : SortingLayer.IDToName(sortingLayerID); set => sortingLayerID = SortingLayer.NameToID(value); }
        public bool forceRenderingOff { get; set; }
        public bool allowOcclusionWhenDynamic { get; set; } = true;
        public MotionVectorGenerationMode motionVectorGenerationMode { get; set; } = MotionVectorGenerationMode.Object;
        [Obsolete] public bool motionVectors { get => motionVectorGenerationMode == MotionVectorGenerationMode.Object; set => motionVectorGenerationMode = value ? MotionVectorGenerationMode.Object : MotionVectorGenerationMode.Camera; }
        public LightProbeUsage lightProbeUsage { get; set; } = LightProbeUsage.BlendProbes;
        public ReflectionProbeUsage reflectionProbeUsage { get; set; } = ReflectionProbeUsage.BlendProbes;
        public Transform probeAnchor { get; set; }
        public GameObject lightProbeProxyVolumeOverride { get; set; }
        public int lightmapIndex { get; set; } = -1;
        public int realtimeLightmapIndex { get; set; } = -1;
        public Vector4 lightmapScaleOffset { get; set; } = new Vector4(1, 1, 0, 0);
        public bool isPartOfStaticBatch => false;
        public bool isLOD => false;
        public RayTracingMode rayTracingMode { get; set; }

        /// <summary>True when any camera drew it last frame (the renderer calls <see cref="SetVisible"/>).</summary>
        public bool isVisible => visible;
        public void SetVisible(bool v) => visible = v;

        public Matrix4x4 localToWorldMatrix => transform.localToWorldMatrix;
        public Matrix4x4 worldToLocalMatrix => transform.worldToLocalMatrix;

        // ---- bounds ----
        Bounds? localOverride, worldOverride;
        /// <summary>Bounds in local space of the drawn geometry (mesh bounds, line bounds...). Overridden per kind.</summary>
        internal virtual Bounds ComputeLocalBounds() => new Bounds(Vector3.zero, Vector3.zero);
        internal virtual bool BoundsAreWorld => false;
        public Bounds localBounds
        {
            get
            {
                if (localOverride.HasValue) return localOverride.Value;
                if (BoundsAreWorld) return TransformBounds(ComputeLocalBounds(), transform.worldToLocalMatrix);
                return ComputeLocalBounds();
            }
            set { localOverride = value; version++; }
        }
        public void ResetLocalBounds() { localOverride = null; version++; }
        public Bounds bounds
        {
            get
            {
                if (worldOverride.HasValue) return worldOverride.Value;
                if (localOverride.HasValue) return TransformBounds(localOverride.Value, transform.localToWorldMatrix);
                var b = ComputeLocalBounds();
                return BoundsAreWorld ? b : TransformBounds(b, transform.localToWorldMatrix);
            }
            set { worldOverride = value; version++; }
        }
        public void ResetBounds() { worldOverride = null; version++; }

        /// <summary>The AABB of a box after a matrix (Arvo's method).</summary>
        public static Bounds TransformBounds(Bounds b, Matrix4x4 m)
        {
            var c = m.MultiplyPoint3x4(b.center);
            var e = b.extents;
            var ne = new Vector3(
                Math.Abs(m.m00) * e.x + Math.Abs(m.m01) * e.y + Math.Abs(m.m02) * e.z,
                Math.Abs(m.m10) * e.x + Math.Abs(m.m11) * e.y + Math.Abs(m.m12) * e.z,
                Math.Abs(m.m20) * e.x + Math.Abs(m.m21) * e.y + Math.Abs(m.m22) * e.z);
            return new Bounds(c, ne * 2f);
        }

        public void GetClosestReflectionProbes(List<ReflectionProbeBlendInfo> result) => result?.Clear();
    }

    public enum RayTracingMode { Off = 0, Static = 1, DynamicTransform = 2, DynamicGeometry = 3 }
    public struct ReflectionProbeBlendInfo { public float weight; }

    public static class SortingLayer
    {
        public static int NameToID(string name) => name == null || name == "Default" ? 0 : Kettle.Compat.ShaderIds.Get("SortingLayer:" + name);
        public static string IDToName(int id) => id == 0 ? "Default" : (Kettle.Compat.ShaderIds.Name(id) ?? "Default").Replace("SortingLayer:", "");
        public static int GetLayerValueFromID(int id) => 0;
        public static int GetLayerValueFromName(string name) => 0;
        public static bool IsValid(int id) => true;
    }

    public sealed class MeshFilter : Component
    {
        Mesh meshRef;
        bool owned;
        public Mesh sharedMesh { get => meshRef; set { meshRef = value; owned = false; } }
        /// <summary>Like Unity: reading `.mesh` clones a shared mesh into an instance this filter owns.</summary>
        public Mesh mesh
        {
            get
            {
                if (meshRef == null) { meshRef = new Mesh(); owned = true; return meshRef; }
                if (!owned)
                {
                    var inst = (Mesh)meshRef.CloneAsset();
                    inst.name = meshRef.name + " Instance";
                    meshRef = inst; owned = true;
                }
                return meshRef;
            }
            set { meshRef = value; owned = false; }
        }
        internal override void OnEngineDestroy() { if (owned && meshRef) Destroy(meshRef); }
        internal override void CopyTo(Component target, Cloner.Map map)
        {
            var f = (MeshFilter)target;
            f.meshRef = meshRef;
            f.owned = false;
        }
    }

    public class MeshRenderer : Renderer
    {
        MeshFilter filter;
        /// <summary>The mesh to draw (from the sibling MeshFilter), or null.</summary>
        public Mesh Mesh
        {
            get
            {
                if (filter == null || filter.destroyed || filter.go != go) filter = go != null ? go.GetComponent<MeshFilter>() : null;
                return filter != null ? filter.sharedMesh : null;
            }
        }
        internal override Bounds ComputeLocalBounds() => Mesh != null ? Mesh.bounds : default;
        internal override void CopyExtra(Renderer target, Cloner.Map map) => ((MeshRenderer)target).filter = null;
        public Mesh additionalVertexStreams { get; set; }
        public Mesh enlightenVertexStream { get; set; }
        public int subMeshStartIndex => 0;
        public float scaleInLightmap { get; set; } = 1f;
        public ReceiveGI receiveGI { get; set; } = ReceiveGI.LightProbes;
        public bool stitchLightmapSeams { get; set; }
    }

    public enum ReceiveGI { Lightmaps = 1, LightProbes = 2 }

    public class SkinnedMeshRenderer : Renderer
    {
        Mesh meshRef;
        Transform[] boneArray = Array.Empty<Transform>();
        Mesh skinned;
        Matrix4x4[] skinScratch = Array.Empty<Matrix4x4>();
        int skinnedFrame = -1;

        public Mesh sharedMesh { get => meshRef; set { meshRef = value; version++; } }
        public Transform[] bones { get => (Transform[])boneArray.Clone(); set { boneArray = value != null ? (Transform[])value.Clone() : Array.Empty<Transform>(); version++; } }
        public Transform rootBone { get; set; }
        public SkinQuality quality { get; set; }
        public bool updateWhenOffscreen { get; set; }
        public bool skinnedMotionVectors { get; set; } = true;
        public bool forceMatrixRecalculationPerRender { get; set; }
        public float GetBlendShapeWeight(int index) => 0f;
        public void SetBlendShapeWeight(int index, float value) { }
        public ReadOnlySpan<Transform> BonesSpan => boneArray;

        internal override Bounds ComputeLocalBounds() => meshRef != null ? meshRef.bounds : default;
        internal override void CopyExtra(Renderer target, Cloner.Map map)
        {
            var s = (SkinnedMeshRenderer)target;
            s.skinned = null; s.skinScratch = Array.Empty<Matrix4x4>(); s.skinnedFrame = -1;
            // bones point into the copied hierarchy
            var b = new Transform[boneArray.Length];
            for (int i = 0; i < b.Length; i++) b[i] = boneArray[i] != null && map != null && map.TryGetValue(boneArray[i], out var m) ? (Transform)m : boneArray[i];
            s.boneArray = b;
            if (rootBone != null && map != null && map.TryGetValue(rootBone, out var rb)) s.rootBone = (Transform)rb;
        }
        internal override void OnEngineDestroy()
        {
            base.OnEngineDestroy();
            if (skinned) DestroyImmediate(skinned);
        }

        /// <summary>CPU-skinned copy of the mesh in this renderer's local space (the renderer draws it with this transform).
        /// Recomputed at most once a frame; no allocation after the first call for a given mesh size.</summary>
        public Mesh GetSkinnedMesh()
        {
            if (meshRef == null) return null;
            if (skinnedFrame == Time.frameCount && skinned != null) return skinned;
            skinned ??= new Mesh(false) { name = (meshRef.name ?? "") + " (Skinned)", hideFlags = HideFlags.HideAndDontSave };
            Skin(skinned, transform.worldToLocalMatrix);
            skinnedFrame = Time.frameCount;
            return skinned;
        }

        public void BakeMesh(Mesh mesh) => BakeMesh(mesh, false);
        /// <summary>Skins into `mesh`, in this renderer's local space (without its scale unless useScale).</summary>
        public void BakeMesh(Mesh mesh, bool useScale)
        {
            if (mesh == null || meshRef == null) return;
            var t = transform;
            var toLocal = useScale ? t.worldToLocalMatrix : Matrix4x4.TRS(t.position, t.rotation, Vector3.one).inverse;
            Skin(mesh, toLocal);
        }

        readonly List<Vector3> posScratch = new List<Vector3>(), nrmScratch = new List<Vector3>();
        readonly List<Vector4> tanScratch = new List<Vector4>();
        void Skin(Mesh dst, Matrix4x4 worldToTarget)
        {
            var src = meshRef;
            var bp = src.BindPoses;
            int nb = Math.Min(bp.Length, boneArray.Length);
            if (skinScratch.Length < nb) skinScratch = new Matrix4x4[nb];
            for (int i = 0; i < nb; i++)
                skinScratch[i] = boneArray[i] != null ? worldToTarget * boneArray[i].localToWorldMatrix * bp[i] : Matrix4x4.identity;
            var p = src.Positions; var n = src.Normals; var tg = src.Tangents; var w = src.BoneWeights;
            posScratch.Clear(); nrmScratch.Clear(); tanScratch.Clear();
            for (int v = 0; v < p.Length; v++)
            {
                Matrix4x4 m;
                if (w.Length > 0 && nb > 0)
                {
                    var bw = w[v];
                    m = Blend(bw, nb);
                }
                else m = worldToTarget * transform.localToWorldMatrix;
                posScratch.Add(m.MultiplyPoint3x4(p[v]));
                if (n.Length > 0) nrmScratch.Add(m.MultiplyVector(n[v]).normalized);
                if (tg.Length > 0) { var t3 = m.MultiplyVector(new Vector3(tg[v].x, tg[v].y, tg[v].z)).normalized; tanScratch.Add(new Vector4(t3.x, t3.y, t3.z, tg[v].w)); }
            }
            bool layoutChanged = dst.vertexCount != p.Length || dst.subMeshCount != src.subMeshCount || dst.IndexCount != src.IndexCount;
            dst.SetVertices(posScratch);
            if (nrmScratch.Count > 0) dst.SetNormals(nrmScratch);
            if (tanScratch.Count > 0) dst.SetTangents(tanScratch.ToArray());
            if (layoutChanged)
            {
                var cols = new List<Color>(); src.GetColors(cols); dst.SetColors(cols);
                for (int c = 0; c < 4; c++) { if (src.UVDimension(c) == 0) continue; var uv = new List<Vector4>(); src.GetUVs(c, uv); dst.SetUVs(c, uv); }
                dst.indexFormat = src.indexFormat;
                dst.subMeshCount = src.subMeshCount;
                for (int s = 0; s < src.subMeshCount; s++) dst.SetIndices(src.GetIndices(s, false), src.GetTopology(s), s, false, (int)src.GetBaseVertex(s));
            }
            dst.RecalculateBounds();
        }
        Matrix4x4 Blend(BoneWeight bw, int nb)
        {
            var r = new Matrix4x4();
            Acc(ref r, bw.boneIndex0, bw.weight0, nb);
            Acc(ref r, bw.boneIndex1, bw.weight1, nb);
            Acc(ref r, bw.boneIndex2, bw.weight2, nb);
            Acc(ref r, bw.boneIndex3, bw.weight3, nb);
            return r;
        }
        void Acc(ref Matrix4x4 r, int bone, float wt, int nb)
        {
            if (wt <= 0f || (uint)bone >= (uint)nb) return;
            var m = skinScratch[bone];
            r.m00 += m.m00 * wt; r.m01 += m.m01 * wt; r.m02 += m.m02 * wt; r.m03 += m.m03 * wt;
            r.m10 += m.m10 * wt; r.m11 += m.m11 * wt; r.m12 += m.m12 * wt; r.m13 += m.m13 * wt;
            r.m20 += m.m20 * wt; r.m21 += m.m21 * wt; r.m22 += m.m22 * wt; r.m23 += m.m23 * wt;
            r.m30 += m.m30 * wt; r.m31 += m.m31 * wt; r.m32 += m.m32 * wt; r.m33 += m.m33 * wt;
        }
    }

    public sealed class SpriteRenderer : Renderer
    {
        Sprite spriteRef;
        Color tint = Color.white;
        public Sprite sprite { get => spriteRef; set { spriteRef = value; version++; } }
        public Color color { get => tint; set { tint = value; version++; } }
        public bool flipX { get; set; }
        public bool flipY { get; set; }
        public SpriteDrawMode drawMode { get; set; }
        public Vector2 size { get; set; } = Vector2.one;
        public SpriteTileMode tileMode { get; set; }
        public float adaptiveModeThreshold { get; set; } = 0.5f;
        public SpriteMaskInteraction maskInteraction { get; set; }
        public SpriteSortPoint spriteSortPoint { get; set; }
        internal override Bounds ComputeLocalBounds() => spriteRef != null ? spriteRef.bounds : default;

        /// <summary>Fills `target` with the sprite's quad (local space, colored, flipped), for the renderer to draw with the sprite's
        /// texture bound as _MainTex.</summary>
        readonly System.Collections.Generic.List<Vector3> bmPos = new System.Collections.Generic.List<Vector3>(4);
        readonly System.Collections.Generic.List<Vector2> bmUv = new System.Collections.Generic.List<Vector2>(4);
        readonly System.Collections.Generic.List<Color> bmCol = new System.Collections.Generic.List<Color>(4);
        readonly System.Collections.Generic.List<int> bmIdx = new System.Collections.Generic.List<int>(6);
        Sprite bmSprite; int bmVersion = -1; bool bmFlipX, bmFlipY; Color bmTint;
        /// <summary>Fills `target` with the sprite's quad in local space (flip and colour applied). Skips the rebuild when nothing
        /// changed; allocation-free once warm (the sprite's own arrays are cached on first use).</summary>
        public void BuildMesh(Mesh target)
        {
            if (target == null || spriteRef == null) return;
            if (bmSprite == spriteRef && bmVersion == target.version && bmFlipX == flipX && bmFlipY == flipY && bmTint == tint) return;
            var v = spriteRef.Vertices; var uv = spriteRef.UVs; var tris = spriteRef.Triangles;
            bmPos.Clear(); bmUv.Clear(); bmCol.Clear(); bmIdx.Clear();
            for (int i = 0; i < v.Length; i++) { bmPos.Add(new Vector3(flipX ? -v[i].x : v[i].x, flipY ? -v[i].y : v[i].y, 0)); bmCol.Add(tint); bmUv.Add(uv[i]); }
            bool flip = flipX ^ flipY;
            for (int i = 0; i < tris.Length; i += 3)
            {
                bmIdx.Add(tris[i]);
                bmIdx.Add(flip ? tris[i + 2] : tris[i + 1]);
                bmIdx.Add(flip ? tris[i + 1] : tris[i + 2]);
            }
            target.Clear();
            target.SetVertices(bmPos);
            target.SetUVs(0, bmUv);
            target.SetColors(bmCol);
            target.SetTriangles(bmIdx, 0, true);
            bmSprite = spriteRef; bmVersion = target.version; bmFlipX = flipX; bmFlipY = flipY; bmTint = tint;
        }
    }
}
