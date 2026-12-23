using Kettle.Platform;

namespace Kettle.Render;

// A game's surface details (SurfaceDetails.cs): read from ContentRoot's shaders/details when first needed, each drawn
// with its own cooked variant of the program it extends (Shaders("foliage+NAME"); every detail's pipelines are made
// when the details are read). A draw
// whose detail is on carries its index and its values' slot in this frame's list; its textures go in fragment slots
// 2 to 5, which Flat Lit and Flat Terrain leave free, and its values at uniform slot 2.
public sealed partial class SceneRenderer
{
    VertexAttribute[] surfaceAttributes;
    List<SurfaceDetail> details;
    string detailsRoot;
    DetailValues[] detailValues = new DetailValues[8];
    GpuTexture[] detailTextures = new GpuTexture[8 * SurfaceDetail.MaxTextures];
    bool[] detailData = new bool[8 * SurfaceDetail.MaxTextures];
    int detailCount;

    /// <summary>The project's surface details (read again when <see cref="ContentRoot"/> changes).</summary>
    List<SurfaceDetail> Details
    {
        get
        {
            if (details != null && ReferenceEquals(detailsRoot, ContentRoot)) return details;
            DisposeDetails();
            var read = SurfaceDetail.Load(ContentRoot);
            detailsRoot = ContentRoot;
            details = read;
            if (details.Count > 0) Log.Info($"surface details: {string.Join(", ", details.Select(x => $"{x.Name} on {x.Extends}"))}");
            foreach (var s in details) MakeDetailPipelines(s);   // all at once, on the first frame that draws a surface: not one hitch per detail later
            return details;
        }
    }

    /// <summary>Names of the surface details read from the project (for checks and tools).</summary>
    public IEnumerable<string> SurfaceDetailNames => Details.Select(x => x.Name);

    void BeginDetails() => detailCount = 0;

    /// <summary>The first detail on <paramref name="shader"/> that's on for this material (or by its global): its
    /// index + 1 and its values' slot this frame; 0 for none.</summary>
    int DetailFor(string shader, Material m, out int slot)
    {
        slot = 0;
        var list = Details;
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (s.Failed || !string.Equals(s.Extends, shader, StringComparison.Ordinal) || !s.On(m)) continue;
            if (s.Pipelines == null) continue;
            if (detailCount == detailValues.Length)
            {
                Array.Resize(ref detailValues, detailCount * 2);
                Array.Resize(ref detailTextures, detailCount * 2 * SurfaceDetail.MaxTextures);
                Array.Resize(ref detailData, detailCount * 2 * SurfaceDetail.MaxTextures);
            }
            slot = detailCount++;
            s.Gather(m, ref detailValues[slot]);
            for (int t = 0; t < s.TextureCount; t++)
            {
                var tex = s.Texture(m, t, out bool data);
                detailTextures[slot * SurfaceDetail.MaxTextures + t] = data ? LinearTexture(tex) : ResolveTexture(tex);
                detailData[slot * SurfaceDetail.MaxTextures + t] = data;
            }
            return i + 1;
        }
        return 0;
    }

    /// <summary>Puts a draw on a detail of <paramref name="shader"/>, if one is on.</summary>
    void UseDetail(ref Draw d, string shader, Material m)
    {
        d.Detail = DetailFor(shader, m, out d.DetailSlot);
    }

    GpuPipeline DetailPipeline(in Draw d)
    {
        var p = details[d.Detail - 1].Pipelines;
        return p[Math.Min(d.Pipeline & 1, p.Length - 1)];
    }

    void BindDetail(GpuPass pass, in Draw d, ref GpuMaterial boundMaterial)
    {
        var s = details[d.Detail - 1];
        int at = d.DetailSlot * SurfaceDetail.MaxTextures;
        for (int t = 0; t < s.TextureCount; t++)
            pass.BindFragmentTexture(2 + t, detailTextures[at + t], detailData[at + t] ? linear : surfaceSampler);
        if (s.TextureCount > 0) boundMaterial = null;   // its textures took the material's slots
        pass.FragmentUniforms(2, detailValues[d.DetailSlot]);
    }

    bool MakeDetailPipelines(SurfaceDetail s)
    {
        byte[] code;
        try { code = Shaders(s.Variant, ShaderStage.Fragment); }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException or FormatException or IOException)
        {
            s.Failed = true;
            Log.Error($"surface detail {s.Name}: its program {s.Variant} can't be loaded: {e.Message}");
            return false;
        }
        try { MakeDetailPipelines(s, code); return true; }
        catch (InvalidOperationException e)   // the driver refused its program
        {
            s.Failed = true;
            foreach (var p in s.Pipelines) Release(p);
            s.Pipelines = null;
            Log.Error($"surface detail {s.Name}: its program {s.Variant} can't be made: {e.Message}");
            return false;
        }
    }

    void MakeDetailPipelines(SurfaceDetail s, byte[] code)
    {
        if (s.Extends == FlatLitShader)
        {
            s.Pipelines = new GpuPipeline[2];
            using var vs = Device.CreateShader(Shaders("foliage", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 3, storageBuffers: 2);
            using var ps = Device.CreateShader(code, ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 3, storageBuffers: 3);
            for (int i = 0; i < 2; i++) s.Pipelines[i] = Pipeline(FoliageDesc(s.Variant + (i == 0 ? "" : "-2s"), vs, ps, twoSided: i == 1));
        }
        else
        {
            s.Pipelines = new GpuPipeline[1];
            using var vs = Device.CreateShader(Shaders("terrain", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1);
            using var ps = Device.CreateShader(code, ShaderStage.Fragment, "PSMain", samplers: 6, uniformBuffers: 3, storageBuffers: 3);
            s.Pipelines[0] = Pipeline(new PipelineDesc
            {
                Name = s.Variant, Vertex = vs, Fragment = ps, Attributes = surfaceAttributes, Stride = Vertex.Stride, Color = GpuFormat.Rgba16F,
                HasDepth = true, DepthTest = DepthTest.Less, DepthWrite = true, Cull = CullMode.Back, Blend = Platform.BlendMode.Opaque,
            });
        }
    }

    void DisposeDetails()
    {
        if (details == null) return;
        foreach (var s in details)
            if (s.Pipelines != null)
                foreach (var p in s.Pipelines) Release(p);
        details = null;
    }
}
