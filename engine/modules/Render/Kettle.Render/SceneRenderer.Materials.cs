using System.Numerics;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>Materials and models: textures on the GPU, the uniforms each material starts from, and models loaded
/// once by path and drawn every frame without allocating.</summary>
public sealed partial class SceneRenderer
{
    /// <summary>A material ready to draw: its five textures (defaults where it has none) and starting uniforms.</summary>
    sealed class GpuMaterial
    {
        public GpuTexture BaseColor, Normal, MetalRough, Occlusion, Emissive;
        public MaterialUniforms Uniforms;
        public int Pipeline;
    }

    sealed class LoadedModel
    {
        public Bounds Box;                   // every part's vertices, in the model's space (Model.localBounds)
        public int[] Meshes;                 // the model's meshes, as renderer meshes
        public GpuMaterial[] Materials;
        public GpuTexture[] Textures;
        public int[] PartMesh;               // for each node that draws a mesh: the model's mesh index
        public Matrix4x4[] PartMatrix;       // and its transform relative to the model
        public int[] PartSkin;               // and its skin (-1: rigid)
        public string[] PartName;
        public SkinData[] Skins;
        public Matrix4x4[][] RestPalette;    // per skin: each bone's matrix at the model's own pose, relative to the model
    }

    /// <summary>Where model paths are read from (the project in the editor, the cooked content in a build).</summary>
    public string ContentRoot = ".";

    /// <summary>Loads a model by its path: by default a cooked .kmodel under <see cref="ContentRoot"/>. The editor
    /// sets this to import glTF through the pipeline. Called once per path; null means it can't be drawn.</summary>
    public Func<string, ModelData> ModelLoader;

    GpuSampler surfaceSampler;
    GpuTexture white, flatNormal, whiteLinear;
    GpuMaterial defaultMaterial;
    readonly Dictionary<string, LoadedModel> models = new(StringComparer.Ordinal);
    int[] blendOrder = new int[64];
    double[] blendKeys = new double[64];
    int blendCount;

    /// <summary>Models loaded so far (by path; failures count too).</summary>
    public int ModelsLoaded => models.Count;

    void CreateDefaultMaterial()
    {
        surfaceSampler = Device.CreateSurfaceSampler(anisotropy: 8);
        white = Device.CreateTexture(1, 1, GpuFormat.Rgba8Srgb, new byte[] { 255, 255, 255, 255 }, "white");
        whiteLinear = Device.CreateTexture(1, 1, GpuFormat.Rgba8, new byte[] { 255, 255, 255, 255 }, "white-linear");
        flatNormal = Device.CreateTexture(1, 1, GpuFormat.Rgba8, new byte[] { 128, 128, 255, 255 }, "flat-normal");
        defaultMaterial = new GpuMaterial
        {
            BaseColor = white, Normal = flatNormal, MetalRough = whiteLinear, Occlusion = whiteLinear, Emissive = white,
            Uniforms = new MaterialUniforms { BaseColor = Vector4.One, Params = new Vector4(0, 0.6f, 0, 0) },
        };
    }

    void BindMaterial(GpuPass pass, GpuMaterial m)
    {
        pass.BindFragmentTexture(1, m.BaseColor, surfaceSampler);
        pass.BindFragmentTexture(2, m.Normal, surfaceSampler);
        pass.BindFragmentTexture(3, m.MetalRough, surfaceSampler);
        pass.BindFragmentTexture(4, m.Occlusion, surfaceSampler);
        pass.BindFragmentTexture(5, m.Emissive, surfaceSampler);
    }

    void AddModel(Model c, in Matrix4x4 world)
    {
        if (!ReferenceEquals(c.resolved, c.model) || !ReferenceEquals(c.resolvedBy, this) || c.resolvedAt != modelsForgotten)
        {
            c.resolvedBy = this; c.resolvedAt = modelsForgotten;   // what was loaded belongs to one renderer (its mesh indices are that renderer's)
            c.loaded = c.model == null ? null : Load(c.model);
            c.resolved = c.model;
        }
        if (c.loaded is not LoadedModel lm) { c.box = default; return; }
        c.box = lm.Box;
        var color = c.color;
        // its saved materials (Unity's, when the converter keeps them): a sub-mesh on a shader Kettle draws itself
        // (Bards' flat look, its foliage) is drawn by it; the rest keep the model's own materials
        // a glow appended to its materials (Bards' muses) is drawn again over it, not as one of its materials
        var glow = GlowOf(c);
        bool own = c.m_Materials.Length > 0 && !IsGlow(c.m_Materials[0]);
        if ((c.block != null || own && !IsFoliage(c.m_Materials[0])) && !IsGlow(c.MaterialAt(0)))
        {
            // a script's material or property block tints the whole model with its base colour
            Color emissive = default; float metallic = 0, roughness = 0;
            c.Inputs(0, ref color, ref emissive, ref metallic, ref roughness);
        }
        var tint = new Vector4(Linear(color), color.a);
        for (int p = 0; p < lm.PartMesh.Length; p++)
        {
            int mesh = lm.Meshes[lm.PartMesh[p]];
            // a skinned part is drawn in the model's own pose (its bones aren't objects here: a SkinnedMeshRenderer
            // moves them); its node's transform is ignored, as glTF says
            int skin = lm.PartSkin[p], first = 0;
            var partWorld = skin >= 0 ? world : lm.PartMatrix[p] * world;
            Vector4 sphere = default;
            if (skin >= 0)
            {
                var rest = lm.RestPalette[skin];
                first = ReserveBones(rest.Length);
                rest.CopyTo(palette, first);
                sphere = Sphere(SkinnedSphere(meshes[mesh].Sphere, first, rest.Length), world);
            }
            var subs = meshes[mesh].SubMeshes;
            for (int s = 0; s < subs.Length; s++)
            {
                if (own && skin < 0 && c.MaterialAt(subs[s].Material) is { } water && IsWater(water))
                {
                    AddWater(mesh, subs[s].FirstIndex, subs[s].IndexCount, partWorld, water);
                    continue;
                }
                if (own && skin < 0 && c.MaterialAt(subs[s].Material) is { } unity && IsFoliage(unity))
                {
                    // the material's colour, then a property block's (default: the material's own)
                    Color flat = default;
                    if (c.block != null) { flat = Color.white; Color e = default; float mt = 0, rg = 0; c.Inputs(subs[s].Material, ref flat, ref e, ref mt, ref rg); }
                    DrawFoliageAt(mesh, meshes[mesh].Extras != null, s, unity, new ReadOnlySpan<Matrix4x4>(in partWorld), c.castShadows, default, flat, default);
                    if (glow != null) Glow(ref AddDraw(mesh, subs[s].FirstIndex, subs[s].IndexCount, partWorld, defaultMaterial, false), glow);
                    continue;
                }
                var mat = subs[s].Material >= 0 && subs[s].Material < lm.Materials.Length ? lm.Materials[subs[s].Material] : defaultMaterial;
                ref var d = ref AddDraw(mesh, subs[s].FirstIndex, subs[s].IndexCount, partWorld, mat, c.castShadows);
                d.Material.BaseColor *= tint;
                if (skin >= 0) Skinned(ref d, first, sphere);
                if (glow != null) GlowCopy(drawCount - 1, glow);
            }
        }
    }

    /// <summary>Reads and uploads a model now (outside a frame) so the first frame that draws it has nothing to load:
    /// a host calls it for a scene's models as the scene comes in. Kept as a drawn model is; a model already loaded,
    /// or one that fails to load (warned once), is left as it is. Returns whether it is on the GPU.</summary>
    public bool Preload(string modelPath) => !string.IsNullOrEmpty(modelPath) && Load(modelPath) != null;

    LoadedModel Load(string path)
    {
        if (models.TryGetValue(path, out var known)) return known;
        using var _ = modelZone.Begin();
        LoadedModel lm = null;
        try
        {
            var data = ModelLoader != null ? ModelLoader(path) : ModelFormat.Read(File.ReadAllBytes(Path.Combine(ContentRoot, path)), path);
            if (data != null) lm = Upload(data, path);
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Kettle.Log.Warn($"model {path}: {e.Message}");
        }
        models[path] = lm;
        return lm;
    }

    internal static GpuFormat FormatOf(TextureData t) => t.Encoding switch
    {
        TextureEncoding.Bc7 => t.Srgb ? GpuFormat.Bc7Srgb : GpuFormat.Bc7,
        TextureEncoding.Bc5 => GpuFormat.Bc5,
        TextureEncoding.Astc4x4 => t.Srgb ? GpuFormat.Astc4x4Srgb : GpuFormat.Astc4x4,
        _ => t.Srgb ? GpuFormat.Rgba8Srgb : GpuFormat.Rgba8,
    };

    /// <summary>Set by checks: decode compressed textures on the CPU as if the GPU lacked their format.</summary>
    public static bool ForceTextureDecode;

    LoadedModel Upload(ModelData data, string path)
    {
        var lm = new LoadedModel { Textures = new GpuTexture[data.Textures.Count], Meshes = new int[data.Meshes.Count] };
        int uploaded = 0;
        try { Upload(data, path, lm, ref uploaded); return lm; }
        catch   // what it had made so far goes too
        {
            foreach (var t in lm.Textures) t?.Dispose();
            for (int i = 0; i < uploaded; i++) FreeMesh(lm.Meshes[i]);
            throw;
        }
    }

    void Upload(ModelData data, string path, LoadedModel lm, ref int uploaded)
    {
        for (int i = 0; i < data.Textures.Count; i++)
        {
            var t = data.Textures[i];
            var format = FormatOf(t);
            if (format != GpuFormat.Rgba8Srgb && format != GpuFormat.Rgba8 && (ForceTextureDecode || !Device.SupportsFormat(format)))
            {
                // a build cooked for other GPUs: decode on the CPU (slower to load, same look)
                Kettle.Log.Warn($"model {path}: this GPU can't sample {t.Encoding}; decoding {t.Name} to RGBA8");
                t = TextureDecode.ToRgba8(t);
                format = FormatOf(t);
            }
            lm.Textures[i] = Device.CreateTexture(t.Width, t.Height, format, t.Levels, $"{path}#{t.Name}");
        }
        GpuTexture Tex(int i, GpuTexture fallback) => i >= 0 && i < lm.Textures.Length ? lm.Textures[i] : fallback;
        lm.Materials = new GpuMaterial[data.Materials.Count];
        for (int i = 0; i < data.Materials.Count; i++)
        {
            var x = data.Materials[i];
            lm.Materials[i] = new GpuMaterial
            {
                BaseColor = Tex(x.BaseColorTexture, white), Normal = Tex(x.NormalTexture, flatNormal),
                MetalRough = Tex(x.MetallicRoughnessTexture, whiteLinear), Occlusion = Tex(x.OcclusionTexture, whiteLinear),
                Emissive = Tex(x.EmissiveTexture, white),
                Uniforms = new MaterialUniforms
                {
                    BaseColor = x.BaseColor, Emissive = new Vector4(x.Emissive, 0),
                    Params = new Vector4(x.Metallic, x.Roughness, x.Alpha == AlphaMode.Mask ? MathF.Max(x.AlphaCutoff, 1e-3f) : 0, x.NormalTexture >= 0 ? x.NormalScale : 0),
                    Params2 = new Vector4(x.OcclusionTexture >= 0 ? x.OcclusionStrength : 0, 0, 0, 0),
                },
                Pipeline = (x.Alpha == AlphaMode.Blend ? 2 : 0) + (x.DoubleSided ? 1 : 0),
            };
        }
        for (int i = 0; i < data.Meshes.Count; i++)
        {
            lm.Meshes[i] = AddMesh(Upload(data.Meshes[i], new Mesh()));
            uploaded++;
        }
        var worlds = data.WorldMatrices();
        var parts = new List<int>();
        for (int i = 0; i < data.Nodes.Count; i++) if (data.Nodes[i].Mesh >= 0 && data.Nodes[i].Mesh < lm.Meshes.Length) parts.Add(i);
        lm.PartMesh = parts.Select(i => data.Nodes[i].Mesh).ToArray();
        lm.PartMatrix = parts.Select(i => worlds[i]).ToArray();
        lm.PartName = parts.Select(i => data.Nodes[i].Name).ToArray();
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        for (int p = 0; p < lm.PartMesh.Length; p++)
            foreach (var v in data.Meshes[lm.PartMesh[p]].Vertices)
            {
                var at = Vector3.Transform(v.Position, lm.PartMatrix[p]);
                min = Vector3.Min(min, at); max = Vector3.Max(max, at);
            }
        if (min.X <= max.X) lm.Box = new Bounds((min + max) / 2, max - min);
        // a part is skinned when its node names a skin that fits its mesh
        lm.PartSkin = parts.Select(i => data.Nodes[i].Skin is int k && k >= 0 && k < data.Skins.Count && data.Meshes[data.Nodes[i].Mesh].IsSkinned ? k : -1).ToArray();
        lm.Skins = data.Skins.ToArray();
        lm.RestPalette = data.Skins.Select(s => s.InverseBind.Select((ib, j) => s.Joints[j] >= 0 && s.Joints[j] < worlds.Length ? ib * worlds[s.Joints[j]] : Matrix4x4.Identity).ToArray()).ToArray();
    }

    /// <summary>Lets go of a loaded model so the next draw loads it again (its file changed).</summary>
    public void ForgetModel(string path)
    {
        if (!models.Remove(path, out var lm)) return;
        modelsForgotten++;   // what drew it looks it up again
        if (lm == null) return;
        foreach (var t in lm.Textures) Retire(t);
        foreach (int mi in lm.Meshes) FreeMesh(mi);
    }

    /// <summary>Goes up each time a model is let go (<see cref="ForgetModel"/>): a Model or SkinnedMeshRenderer that
    /// resolved its model before then resolves it again.</summary>
    internal int modelsForgotten;

    // files changed outside Kettle (Runtime.FileChanged), told on the runtime's thread and let go of at the next frame:
    // the models read from them. (Pictures, materials and mesh assets are read again in place by the runtime: their
    // versions move, and what's on the GPU goes up again.)
    Runtime watched;
    Action<string> fileChanged;
    readonly List<string> changedFiles = new();

    void WatchFiles(Runtime r)
    {
        if (!ReferenceEquals(r, watched))
        {
            fileChanged ??= path => { lock (changedFiles) changedFiles.Add(path); };
            if (watched != null) watched.FileChanged -= fileChanged;
            watched = r;
            if (r != null) r.FileChanged += fileChanged;
        }
        if (changedFiles.Count == 0) return;
        lock (changedFiles)
        {
            foreach (var path in changedFiles) ForgetModel(path);
            changedFiles.Clear();
        }
    }

    /// <summary>See-through draws, far to near from the eye (sorting two arrays of numbers allocates nothing).</summary>
    void SortBlended(Vector3 eye)
    {
        blendCount = 0;
        for (int i = 0; i < drawCount; i++)
        {
            if (draws[i].Pipeline < 2) continue;
            if (blendCount == blendOrder.Length) { Array.Resize(ref blendOrder, blendCount * 2); Array.Resize(ref blendKeys, blendCount * 2); }
            var c = new Vector3(draws[i].Sphere.X, draws[i].Sphere.Y, draws[i].Sphere.Z);
            blendOrder[blendCount] = i;
            blendKeys[blendCount] = draws[i].Order * 1e12 - Vector3.DistanceSquared(c, eye);   // sorting order first
            blendCount++;
        }
        if (blendCount > 1) Array.Sort(blendKeys, blendOrder, 0, blendCount);
    }

    void DisposeMaterials()
    {
        foreach (var lm in models.Values)
            if (lm != null) foreach (var t in lm.Textures) t.Dispose();
        white.Dispose(); whiteLinear.Dispose(); flatNormal.Dispose();
        surfaceSampler.Dispose();
    }
}
