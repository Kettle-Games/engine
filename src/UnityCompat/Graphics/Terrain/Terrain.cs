using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace UnityEngine
{
    /// <summary>A terrain's heights and layers. Heights are normalized 0..1 (× size.y), row-major [z * res + x].
    /// <see cref="version"/> bumps on every change; <see cref="DirtyRegion"/> is the union (in heightmap samples) of height changes
    /// since the renderer/physics last cleared it (set it to default after consuming).</summary>
    public sealed partial class TerrainData : Object
    {
        int res = 33;
        float[] heights = new float[33 * 33];
        bool[] holes; // (res-1)², true = surface present (Unity's convention)
        Vector3 sizeValue = new Vector3(1000, 600, 1000);
        RenderTexture heightTex;
        public int version;
        public RectInt DirtyRegion;
        public object RendererData;
        public object PhysicsData;

        public TerrainData() { ObjectRegistry.Register(this); }

        /// <summary>The raw heights, row-major [z * heightmapResolution + x], normalized 0..1.</summary>
        public ReadOnlySpan<float> Heights => heights;
        public ReadOnlySpan<bool> HoleSurface => holes;

        void MarkDirty(int x, int y, int w, int h)
        {
            var r = new RectInt(x, y, w, h);
            if (DirtyRegion.width <= 0 || DirtyRegion.height <= 0) DirtyRegion = r;
            else
            {
                int x0 = Math.Min(DirtyRegion.xMin, r.xMin), y0 = Math.Min(DirtyRegion.yMin, r.yMin);
                int x1 = Math.Max(DirtyRegion.xMax, r.xMax), y1 = Math.Max(DirtyRegion.yMax, r.yMax);
                DirtyRegion = new RectInt(x0, y0, x1 - x0, y1 - y0);
            }
            version++;
        }

        public int heightmapResolution
        {
            get => res;
            set
            {
                // Unity clamps to 2^n + 1 in [33, 4097]
                int v = Mathf.Clamp(value, 33, 4097);
                int p = 32; while (p + 1 < v) p *= 2;
                v = p + 1;
                if (v == res) return;
                res = v; heights = new float[v * v]; holes = null;
                if (heightTex != null) { heightTex.Release(); heightTex = null; }
                MarkDirty(0, 0, v, v);
            }
        }
        public int heightmapWidth => res;
        public int heightmapHeight => res;
        public int holesResolution => res - 1;
        public Vector3 size
        {
            get => sizeValue;
            set { sizeValue = value; version++; MarkDirty(0, 0, res, res); }
        }
        public Vector3 heightmapScale => new Vector3(sizeValue.x / (res - 1), sizeValue.y, sizeValue.z / (res - 1));
        public Bounds bounds
        {
            get
            {
                float min = 1f, max = 0f;
                for (int i = 0; i < heights.Length; i++) { float h = heights[i]; if (h < min) min = h; if (h > max) max = h; }
                if (min > max) { min = max = 0f; }
                var lo = new Vector3(0, min * sizeValue.y, 0); var hi = new Vector3(sizeValue.x, max * sizeValue.y, sizeValue.z);
                return new Bounds((lo + hi) * 0.5f, hi - lo);
            }
        }

        /// <summary>A GPU texture the renderer fills from <see cref="Heights"/> (R16_UNorm, res×res). Like Unity, the renderer
        /// should store height × 0.5 (Unity's packing: normalized height maps to 0..0.5 of the texture range).</summary>
        public RenderTexture heightmapTexture
        {
            get
            {
                if (heightTex == null)
                {
                    heightTex = new RenderTexture(res, res, 0, GraphicsFormat.R16_UNorm) { name = name + " Heightmap", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                    heightTex.hideFlags = HideFlags.HideAndDontSave;
                }
                return heightTex;
            }
        }
        public Texture holesTexture => null;
        public bool enableHolesTextureCompression { get; set; }

        public float GetHeight(int x, int y)
        {
            x = Mathf.Clamp(x, 0, res - 1); y = Mathf.Clamp(y, 0, res - 1);
            return heights[y * res + x] * sizeValue.y;
        }
        public float[,] GetHeights(int xBase, int yBase, int width, int height)
        {
            var r = new float[height, width];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    r[y, x] = heights[Mathf.Clamp(yBase + y, 0, res - 1) * res + Mathf.Clamp(xBase + x, 0, res - 1)];
            return r;
        }
        public void SetHeights(int xBase, int yBase, float[,] h)
        {
            if (h == null) return;
            int hh = h.GetLength(0), ww = h.GetLength(1);
            int x0 = Math.Max(0, xBase), y0 = Math.Max(0, yBase);
            int x1 = Math.Min(res, xBase + ww), y1 = Math.Min(res, yBase + hh);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                    heights[y * res + x] = Mathf.Clamp01(h[y - yBase, x - xBase]);
            if (x1 > x0 && y1 > y0) MarkDirty(x0, y0, x1 - x0, y1 - y0);
        }
        public void SetHeightsDelayLOD(int xBase, int yBase, float[,] h) => SetHeights(xBase, yBase, h);
        /// <summary>Writes heights from a flat row-major span (engine-side bulk load; no float[,] needed).</summary>
        public void SetHeightsRaw(int xBase, int yBase, int width, int height, ReadOnlySpan<float> rowMajor)
        {
            for (int y = 0; y < height; y++)
            {
                int ty = yBase + y; if ((uint)ty >= (uint)res) continue;
                for (int x = 0; x < width; x++)
                {
                    int tx = xBase + x; if ((uint)tx >= (uint)res) continue;
                    heights[ty * res + tx] = Mathf.Clamp01(rowMajor[y * width + x]);
                }
            }
            MarkDirty(Math.Max(0, xBase), Math.Max(0, yBase), Math.Min(width, res - xBase), Math.Min(height, res - yBase));
        }
        public void SyncHeightmap() { }
        public void DirtyHeightmapRegion(RectInt region, TerrainHeightmapSyncControl syncControl) => MarkDirty(region.x, region.y, region.width, region.height);
        public void CopyActiveRenderTextureToHeightmap(RectInt sourceRect, Vector2Int dest, TerrainHeightmapSyncControl syncControl) => Log.NotYet("TerrainData.CopyActiveRenderTextureToHeightmap");

        /// <summary>Bilinear height (world units above the terrain's origin) at normalized coordinates (0..1 across the terrain).</summary>
        public float GetInterpolatedHeight(float x, float y)
        {
            float fx = Mathf.Clamp01(x) * (res - 1), fy = Mathf.Clamp01(y) * (res - 1);
            int ix = Math.Min((int)fx, res - 2), iy = Math.Min((int)fy, res - 2);
            float tx = fx - ix, ty = fy - iy;
            int i = iy * res + ix;
            float h00 = heights[i], h10 = heights[i + 1], h01 = heights[i + res], h11 = heights[i + res + 1];
            float a = h00 + (h10 - h00) * tx, b = h01 + (h11 - h01) * tx;
            return (a + (b - a) * ty) * sizeValue.y;
        }
        public void GetInterpolatedHeights(float[] results, int resultOffset, int resultCount, float[] normX, float[] normZ)
        {
            for (int i = 0; i < resultCount; i++) results[resultOffset + i] = GetInterpolatedHeight(normX[i], normZ[i]);
        }
        public float[,] GetInterpolatedHeights(float xBase, float yBase, int xCount, int yCount, float xInterval, float yInterval)
        {
            var r = new float[yCount, xCount];
            for (int y = 0; y < yCount; y++) for (int x = 0; x < xCount; x++) r[y, x] = GetInterpolatedHeight(xBase + x * xInterval, yBase + y * yInterval);
            return r;
        }
        /// <summary>Surface normal at normalized coordinates (central differences on the interpolated heights).</summary>
        public Vector3 GetInterpolatedNormal(float x, float y)
        {
            float dx = 1f / (res - 1), dy = dx;
            float hl = GetInterpolatedHeight(x - dx, y), hr = GetInterpolatedHeight(x + dx, y);
            float hd = GetInterpolatedHeight(x, y - dy), hu = GetInterpolatedHeight(x, y + dy);
            float sx = sizeValue.x * dx * 2f, sz = sizeValue.z * dy * 2f;
            var n = new Vector3(-(hr - hl) / Math.Max(sx, 1e-6f), 1f, -(hu - hd) / Math.Max(sz, 1e-6f));
            return n.normalized;
        }
        public float GetSteepness(float x, float y) => Vector3.Angle(GetInterpolatedNormal(x, y), Vector3.up);

        // ---- holes ----
        public bool IsHole(int x, int y)
        {
            if (holes == null) return false;
            int r = res - 1;
            if ((uint)x >= (uint)r || (uint)y >= (uint)r) return false;
            return !holes[y * r + x];
        }
        public bool[,] GetHoles(int xBase, int yBase, int width, int height)
        {
            var o = new bool[height, width];
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) o[y, x] = !IsHole(xBase + x, yBase + y);
            return o;
        }
        public void SetHoles(int xBase, int yBase, bool[,] holesArray)
        {
            int r = res - 1;
            if (holes == null) { holes = new bool[r * r]; Array.Fill(holes, true); }
            int hh = holesArray.GetLength(0), ww = holesArray.GetLength(1);
            for (int y = 0; y < hh; y++) for (int x = 0; x < ww; x++)
            {
                int tx = xBase + x, ty = yBase + y;
                if ((uint)tx < (uint)r && (uint)ty < (uint)r) holes[ty * r + tx] = holesArray[y, x];
            }
            MarkDirty(Math.Max(0, xBase), Math.Max(0, yBase), Math.Min(ww + 1, res - xBase), Math.Min(hh + 1, res - yBase));
        }
        public void SetHolesDelayLOD(int xBase, int yBase, bool[,] holesArray) => SetHoles(xBase, yBase, holesArray);

        // ---- layers / splat (data only) ----
        TerrainLayer[] layers = new TerrainLayer[0];
        float[] alpha;
        int alphaRes = 16;
        public TerrainLayer[] terrainLayers { get => (TerrainLayer[])layers.Clone(); set { layers = value != null ? (TerrainLayer[])value.Clone() : new TerrainLayer[0]; alpha = null; version++; alphaVersion++; } }
        public int alphamapLayers => layers.Length;
        public int alphamapResolution { get => alphaRes; set { alphaRes = Mathf.Clamp(value, 16, 4096); alpha = null; version++; alphaVersion++; } }
        public int alphamapWidth => alphaRes;
        public int alphamapHeight => alphaRes;
        public int baseMapResolution { get; set; } = 1024;
        public int alphamapTextureCount => (layers.Length + 3) / 4;
        public Texture2D[] alphamapTextures
        {
            get { var a = new Texture2D[alphamapTextureCount]; for (int i = 0; i < a.Length; i++) a[i] = GetAlphamapTexture(i); return a; }
        }
        Texture2D[] alphaTex = new Texture2D[0];
        int alphaTexVersion = int.MinValue, alphaVersion;
        /// <summary>Layers 4i..4i+3 as RGBA (Unity's splat control maps), rebuilt when the alphamaps change.</summary>
        public Texture2D GetAlphamapTexture(int index)
        {
            int count = alphamapTextureCount;
            if ((uint)index >= (uint)count) return null;
            if (alphaTex.Length != count) Array.Resize(ref alphaTex, count);
            if (alphaTexVersion != alphaVersion)
            {
                alphaTexVersion = alphaVersion;
                for (int t = 0; t < count; t++) FillAlphaTexture(t);
            }
            return alphaTex[index];
        }
        void FillAlphaTexture(int t)
        {
            var tex = alphaTex[t];
            if (tex == null || tex.width != alphaRes)
            {
                tex = alphaTex[t] = new Texture2D(alphaRes, alphaRes, TextureFormat.RGBA32, false, true)
                { name = $"{name} Splat {t}", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            }
            int n = layers.Length, px = alphaRes * alphaRes;
            var c = new Color32[px];
            for (int i = 0; i < px; i++)
            {
                byte Ch(int l) => (byte)(l >= n ? 0 : Mathf.Clamp(Mathf.RoundToInt((alpha != null ? alpha[i * n + l] : (l == 0 ? 1f : 0f)) * 255f), 0, 255));
                int b = t * 4;
                c[i] = new Color32(Ch(b), Ch(b + 1), Ch(b + 2), Ch(b + 3));
            }
            tex.SetPixels32(c);
            tex.Apply(false);
        }
        public float[,,] GetAlphamaps(int x, int y, int width, int height)
        {
            int n = layers.Length;
            var o = new float[height, width, n];
            for (int j = 0; j < height; j++) for (int i = 0; i < width; i++) for (int l = 0; l < n; l++)
                o[j, i, l] = alpha != null ? alpha[((y + j) * alphaRes + (x + i)) * n + l] : (l == 0 ? 1f : 0f);
            return o;
        }
        public void SetAlphamaps(int x, int y, float[,,] map)
        {
            int n = layers.Length;
            if (n == 0) return;
            if (alpha == null) { alpha = new float[alphaRes * alphaRes * n]; for (int i = 0; i < alphaRes * alphaRes; i++) alpha[i * n] = 1f; }
            int hh = map.GetLength(0), ww = map.GetLength(1), ll = Math.Min(n, map.GetLength(2));
            for (int j = 0; j < hh; j++) for (int i = 0; i < ww; i++)
            {
                int tx = x + i, ty = y + j;
                if ((uint)tx >= (uint)alphaRes || (uint)ty >= (uint)alphaRes) continue;
                for (int l = 0; l < ll; l++) alpha[(ty * alphaRes + tx) * n + l] = map[j, i, l];
            }
            version++; alphaVersion++;
        }
        public void SetBaseMapDirty() { }

        // ---- trees / details (not used by Bards at runtime) ----
        public TreeInstance[] treeInstances { get; set; } = new TreeInstance[0];
        public int treeInstanceCount => treeInstances.Length;
        public TreePrototype[] treePrototypes { get; set; } = new TreePrototype[0];
        public DetailPrototype[] detailPrototypes { get; set; } = new DetailPrototype[0];
        public int detailWidth => 0;
        public int detailHeight => 0;
        public int detailResolution => 0;
        public float wavingGrassStrength { get; set; }
        public float wavingGrassAmount { get; set; }
        public float wavingGrassSpeed { get; set; }
        public Color wavingGrassTint { get; set; }
        public void RefreshPrototypes() { }
        public int[,] GetDetailLayer(int xBase, int yBase, int width, int height, int layer) => new int[height, width];
        public void SetDetailLayer(int xBase, int yBase, int layer, int[,] details) => Log.NotYet("TerrainData.SetDetailLayer");
        public void SetDetailResolution(int detailResolution, int resolutionPerPatch) { }

        internal override Object CloneAsset()
        {
            var c = new TerrainData { name = name };
            c.res = res; c.heights = (float[])heights.Clone(); c.holes = (bool[])holes?.Clone(); c.sizeValue = sizeValue;
            c.layers = (TerrainLayer[])layers.Clone(); c.alpha = (float[])alpha?.Clone(); c.alphaRes = alphaRes;
            c.DirtyRegion = new RectInt(0, 0, res, res);
            return c;
        }
    }

    public struct TreeInstance { public Vector3 position; public float widthScale, heightScale, rotation; public Color32 color, lightmapColor; public int prototypeIndex; }
    public sealed class TreePrototype { public GameObject prefab { get; set; } public float bendFactor { get; set; } public int navMeshLod { get; set; } }
    public sealed class DetailPrototype
    {
        public GameObject prototype { get; set; }
        public Texture2D prototypeTexture { get; set; }
        public float minWidth { get; set; } = 1;
        public float maxWidth { get; set; } = 2;
        public float minHeight { get; set; } = 1;
        public float maxHeight { get; set; } = 2;
        public Color healthyColor { get; set; } = Color.green;
        public Color dryColor { get; set; } = Color.yellow;
        public DetailRenderMode renderMode { get; set; }
        public bool usePrototypeMesh { get; set; }
    }

    /// <summary>A terrain paint layer (textures + tiling). Data only; the renderer reads what it needs.</summary>
    public sealed class TerrainLayer : Object
    {
        public TerrainLayer() { ObjectRegistry.Register(this); }
        public Texture2D diffuseTexture { get; set; }
        public Texture2D normalMapTexture { get; set; }
        public Texture2D maskMapTexture { get; set; }
        public Vector2 tileSize { get; set; } = new Vector2(15, 15);
        public Vector2 tileOffset { get; set; }
        public Color specular { get; set; } = Color.black;
        public float metallic { get; set; }
        public float smoothness { get; set; }
        public float normalScale { get; set; } = 1f;
        public Vector4 diffuseRemapMin { get; set; }
        public Vector4 diffuseRemapMax { get; set; } = Vector4.one;
        public Vector4 maskMapRemapMin { get; set; }
        public Vector4 maskMapRemapMax { get; set; } = Vector4.one;
    }

    /// <summary>The terrain component. Registers in RenderWorld.Terrains; the renderer builds its mesh from terrainData
    /// (heights + DirtyRegion) and draws it at <see cref="GetPosition"/> with materialTemplate (+ the splat property block).</summary>
    public sealed partial class Terrain : Behaviour
    {
        static readonly List<Terrain> active = new List<Terrain>();
        // saved like Unity's (m_TerrainData, m_MaterialTemplate), so a terrain made in the editor round-trips through the scene
        [SerializeField] internal TerrainData m_TerrainData;
        [SerializeField] internal Material m_MaterialTemplate;
        MaterialPropertyBlock splatBlock;
        [NonSerialized] public object RendererData;
        [NonSerialized] public int version;

        public TerrainData terrainData { get => m_TerrainData; set { m_TerrainData = value; version++; } }
        /// <summary>The terrain's material; null draws with the engine's default material (as a terrain without one would).</summary>
        public Material materialTemplate { get => m_MaterialTemplate; set { m_MaterialTemplate = value; version++; } }
        public bool drawInstanced { get; set; }
        public float basemapDistance { get; set; } = 1000f;
        public float heightmapPixelError { get; set; } = 5f;
        public int heightmapMaximumLOD { get; set; }
        public int heightmapMinimumLODSimplification { get; set; }
        public ShadowCastingMode shadowCastingMode { get; set; } = ShadowCastingMode.TwoSided;
        [Obsolete] public bool castShadows { get => shadowCastingMode != ShadowCastingMode.Off; set => shadowCastingMode = value ? ShadowCastingMode.TwoSided : ShadowCastingMode.Off; }
        public ReflectionProbeUsage reflectionProbeUsage { get; set; } = ReflectionProbeUsage.BlendProbes;
        public bool drawHeightmap { get; set; } = true;
        public bool drawTreesAndFoliage { get; set; } = true;
        public bool allowAutoConnect { get; set; } = true;
        public int groupingID { get; set; }
        public float treeDistance { get; set; } = 5000f;
        public float treeBillboardDistance { get; set; } = 50f;
        public float treeCrossFadeLength { get; set; } = 5f;
        public int treeMaximumFullLODCount { get; set; } = 50;
        public float detailObjectDistance { get; set; } = 80f;
        public float detailObjectDensity { get; set; } = 1f;
        public bool preserveTreePrototypeLayers { get; set; }
        public bool keepUnusedRenderingResources { get; set; }
        public bool bakeLightProbesForTrees { get; set; }
        public bool collectDetailPatches { get; set; } = true;
        public bool enableHeightmapRayTracing { get; set; }
        public uint renderingLayerMask { get; set; } = 1;
        public int lightmapIndex { get; set; } = -1;
        public Vector4 lightmapScaleOffset { get; set; } = new Vector4(1, 1, 0, 0);
        public TerrainRenderFlags editorRenderFlags { get; set; } = TerrainRenderFlags.All;
        public Terrain leftNeighbor { get; private set; }
        public Terrain rightNeighbor { get; private set; }
        public Terrain topNeighbor { get; private set; }
        public Terrain bottomNeighbor { get; private set; }
        public Texture normalmapTexture => null;

        public static Terrain activeTerrain => active.Count > 0 ? active[0] : null;
        public static Terrain[] activeTerrains => active.ToArray();
        public static void GetActiveTerrains(List<Terrain> terrainList) { terrainList.Clear(); terrainList.AddRange(active); }
        public static GameObject CreateTerrainGameObject(TerrainData assignTerrain)
        {
            var go = new GameObject("Terrain");
            var t = go.AddComponent<Terrain>();
            t.terrainData = assignTerrain;
            return go;
        }
        public static void SetConnectivityDirty() { }

        internal override void OnEngineEnable()
        {
            if (!active.Contains(this)) active.Add(this);
            if (!RenderWorld.Terrains.Contains(this)) RenderWorld.Terrains.Add(this);
        }
        internal override void OnEngineDisable()
        {
            active.Remove(this);
            RenderWorld.Terrains.Remove(this);
        }

        public Vector3 GetPosition() => transform.position;
        /// <summary>Terrain height (world units above the terrain's origin) under a world point. Like Unity, ignores rotation/scale.</summary>
        public float SampleHeight(Vector3 worldPosition)
        {
            var data = m_TerrainData;
            if (data == null) return 0f;
            var o = GetPosition(); var s = data.size;
            float nx = s.x > 0 ? (worldPosition.x - o.x) / s.x : 0f;
            float nz = s.z > 0 ? (worldPosition.z - o.z) / s.z : 0f;
            return data.GetInterpolatedHeight(nx, nz);
        }
        public void SetSplatMaterialPropertyBlock(MaterialPropertyBlock properties)
        {
            if (properties == null) { splatBlock = null; version++; return; }
            splatBlock ??= new MaterialPropertyBlock();
            splatBlock.CopyFrom(properties);
            version++;
        }
        public void GetSplatMaterialPropertyBlock(MaterialPropertyBlock dest) { if (dest == null) return; if (splatBlock != null) dest.CopyFrom(splatBlock); else dest.Clear(); }
        /// <summary>The splat property block for the renderer (null when none).</summary>
        public MaterialPropertyBlock SplatPropertyBlock => splatBlock;
        public void Flush() { }
        public void SetNeighbors(Terrain left, Terrain top, Terrain right, Terrain bottom) { leftNeighbor = left; topNeighbor = top; rightNeighbor = right; bottomNeighbor = bottom; }
        public void ApplyDelayedHeightmapModification() { }
        public float GetClosestReflectionProbes(List<ReflectionProbeBlendInfo> result) { result?.Clear(); return 0f; }
        public void AddTreeInstance(TreeInstance instance) => Log.NotYet("Terrain.AddTreeInstance");
    }
}
