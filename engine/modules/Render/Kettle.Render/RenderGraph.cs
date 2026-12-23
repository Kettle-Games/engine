using System.Numerics;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Describes a frame as passes that declare what they read and write. Compiling it drops passes nothing downstream
/// needs, checks every read has a writer before it, and makes the transient textures (sized to the output). Executing
/// it runs the passes in order with no allocation. Quality tiers add or swap passes; the renderer never branches on
/// them while drawing.
/// </summary>
public sealed class RenderGraph : IDisposable
{
    public readonly record struct Handle(int Index)
    {
        public bool Valid => Index >= 0;
        public static readonly Handle None = new(-1);
    }

    sealed class Resource
    {
        public string Name;
        public GpuFormat Format;
        public bool Imported;
        public int Width, Height;   // 0: the output's size
        public int Divisor = 1;     // render-sized: the render size, divided
        public bool RenderSized;    // follows the render size (smaller than the output when upscaling)
        public GpuTexture Texture;
    }

    public sealed class Pass
    {
        public readonly string Name;
        internal Handle Color = Handle.None, Depth = Handle.None;
        internal bool LoadColor, LoadDepth;
        internal Vector4 ClearColor;
        internal float ClearDepth = 1;
        internal readonly List<Handle> ReadList = new();
        internal Action<GpuPass> Run;
        internal bool Kept;
        internal readonly Zone Zone;
        internal readonly Plot GpuPlot;
        public bool Culled { get; internal set; }
        /// <summary>The pass's GPU time in the last measured frame, in milliseconds (see <see cref="RenderGraph.Execute"/>).</summary>
        public double GpuMs { get; internal set; }

        internal Pass(string name) { Name = name; Zone = Profiler.Named("pass " + name); GpuPlot = PlotFor(name); }

        // one plot name a pass name, kept for the process (the profiler holds on to the name)
        static readonly Dictionary<string, Plot> plots = new();
        static Plot PlotFor(string name)
        {
            lock (plots)
            {
                if (!plots.TryGetValue(name, out var p)) plots[name] = p = Profiler.Plot("gpu ms " + name);
                return p;
            }
        }

        /// <summary>Writes this colour target (cleared, unless <paramref name="load"/>).</summary>
        public Pass Writes(Handle color, Vector4 clear = default, bool load = false) { Color = color; ClearColor = clear; LoadColor = load; return this; }
        public Pass WritesDepth(Handle depth, float clear = 1, bool load = false) { Depth = depth; ClearDepth = clear; LoadDepth = load; return this; }
        public Pass Reads(Handle texture) { ReadList.Add(texture); return this; }
        public Pass Execute(Action<GpuPass> run) { Run = run; return this; }
        /// <summary>Never culled: it writes something kept for the next frame (a history).</summary>
        public Pass Keep() { Kept = true; return this; }
        /// <summary>Changes the clear colour (a camera's background) without recompiling.</summary>
        public void SetClear(Vector4 c) => ClearColor = c;
    }

    readonly GpuDevice device;
    readonly List<Resource> resources = new();
    readonly List<Pass> passes = new();
    Handle output = Handle.None;
    int width, height, renderWidth, renderHeight;
    public bool Compiled { get; private set; }

    /// <param name="device">null to plan only (checks): nothing is created.</param>
    public RenderGraph(GpuDevice device) { this.device = device; }

    public Handle Texture(string name, GpuFormat format) => Add(new Resource { Name = name, Format = format });
    /// <summary>A texture of its own size, whatever the output's (a shadow atlas).</summary>
    public Handle Texture(string name, GpuFormat format, int width, int height) => Add(new Resource { Name = name, Format = format, Width = width, Height = height });

    /// <summary>A texture at the render size (the output's, or smaller when upscaling), or a fraction of it (rounded up,
    /// at least 1×1): the scene, bloom's and blur's levels.</summary>
    public Handle Scaled(string name, GpuFormat format, int divisor = 1) => Add(new Resource { Name = name, Format = format, Divisor = Math.Max(1, divisor), RenderSized = true });

    /// <summary>The size a texture gets at the compiled output size.</summary>
    public (int Width, int Height) SizeOf(Handle h)
    {
        var r = resources[h.Index];
        if (r.Imported && r.Texture != null) return (r.Texture.Width, r.Texture.Height);
        if (r.Width > 0) return (r.Width, r.Height);
        if (!r.RenderSized) return (width, height);
        return (Math.Max(1, (renderWidth + r.Divisor - 1) / r.Divisor), Math.Max(1, (renderHeight + r.Divisor - 1) / r.Divisor));
    }

    /// <summary>Changes a fixed-size texture's size (a quality change); compile again after.</summary>
    public void Resize(Handle h, int width, int height)
    {
        var r = resources[h.Index];
        if (r.Width == width && r.Height == height) return;
        r.Width = width; r.Height = height; Compiled = false;
    }
    public Handle Import(string name, GpuTexture texture) => Add(new Resource { Name = name, Format = texture.Format, Imported = true, Texture = texture });

    Handle Add(Resource r) { resources.Add(r); Compiled = false; return new Handle(resources.Count - 1); }

    public Pass AddPass(string name) { var p = new Pass(name); passes.Add(p); Compiled = false; return p; }

    public GpuTexture Get(Handle h) => resources[h.Index].Texture;

    /// <summary>Points an imported resource at a new texture (the output after a resize); compile again after.</summary>
    public void Reimport(Handle h, GpuTexture texture) { resources[h.Index].Texture = texture; Compiled = false; }
    public IReadOnlyList<Pass> Passes => passes;

    /// <summary>Works out what runs to produce <paramref name="result"/> and makes the textures it needs. Render-sized
    /// textures take <paramref name="renderWidth"/>×<paramref name="renderHeight"/> (0: the output's size).</summary>
    public void Compile(Handle result, int width, int height, int renderWidth = 0, int renderHeight = 0)
    {
        Compiled = false;   // until every texture is made
        output = result; this.width = width; this.height = height;
        this.renderWidth = renderWidth > 0 ? renderWidth : width; this.renderHeight = renderHeight > 0 ? renderHeight : height;
        // walk back from the output: a pass is needed if it writes something a needed pass reads (or the output)
        var needed = new HashSet<int> { result.Index };
        foreach (var p in passes) p.Culled = true;
        for (int i = passes.Count - 1; i >= 0; i--)
        {
            var p = passes[i];
            if (!p.Kept && !(p.Color.Valid && needed.Contains(p.Color.Index)) && !(p.Depth.Valid && needed.Contains(p.Depth.Index))) continue;
            p.Culled = false;
            foreach (var r in p.ReadList) needed.Add(r.Index);
            if (p.LoadColor && p.Color.Valid) needed.Add(p.Color.Index);
            if (p.LoadDepth && p.Depth.Valid) needed.Add(p.Depth.Index);
        }
        // every read needs an earlier writer (imported textures count as written)
        var written = new HashSet<int>();
        for (int i = 0; i < resources.Count; i++) if (resources[i].Imported) written.Add(i);
        foreach (var p in passes)
        {
            if (p.Culled) continue;
            foreach (var r in p.ReadList)
                if (!written.Contains(r.Index)) throw new InvalidOperationException($"pass {p.Name} reads {resources[r.Index].Name} before anything writes it");
            if (p.Color.Valid) written.Add(p.Color.Index);
            if (p.Depth.Valid) written.Add(p.Depth.Index);
            if (p.Run == null) throw new InvalidOperationException($"pass {p.Name} has nothing to execute");
        }
        // transient textures, only for resources a kept pass touches
        var used = new HashSet<int>();
        var read = new HashSet<int>();
        foreach (var p in passes)
            if (!p.Culled) { if (p.Color.Valid) used.Add(p.Color.Index); if (p.Depth.Valid) used.Add(p.Depth.Index); foreach (var r in p.ReadList) { used.Add(r.Index); read.Add(r.Index); } }
        for (int i = 0; i < resources.Count; i++)
        {
            var r = resources[i];
            if (r.Imported) continue;
            r.Texture?.Dispose();
            bool sampled = r.Format != GpuFormat.Depth32F || read.Contains(i);
            var (w, h) = SizeOf(new Handle(i));
            r.Texture = used.Contains(i) && device != null ? device.CreateTarget(w, h, r.Format, sampled, name: r.Name) : null;
        }
        Compiled = true;
    }

    /// <summary>The GPU time of the frame's uploads (before the first pass) in the last measured frame.</summary>
    public double UploadGpuMs { get; private set; }

    /// <summary>Runs the kept passes into the frame. No allocation. With <paramref name="measure"/>, the work before
    /// the passes and each pass are submitted and waited for one at a time, timing each on the GPU (slower: for
    /// profiling).</summary>
    public void Execute(GpuFrame frame, bool measure = false)
    {
        if (!Compiled) throw new InvalidOperationException("compile the graph first");
        if (measure) UploadGpuMs = frame.SubmitAndWait();
        for (int i = 0; i < passes.Count; i++)
        {
            var p = passes[i];
            if (p.Culled) continue;
            var color = p.Color.Valid ? new ColorTarget { Texture = resources[p.Color.Index].Texture, Load = p.LoadColor, Clear = p.ClearColor } : default;
            var depth = p.Depth.Valid ? new DepthTarget { Texture = resources[p.Depth.Index].Texture, Load = p.LoadDepth, Clear = p.ClearDepth } : default;
            using (p.Zone.Begin())
            {
                var gp = frame.BeginPass(color, depth);
                p.Run(gp);
                frame.EndPass();
            }
            if (measure)
            {
                p.GpuMs = frame.SubmitAndWait();
                p.GpuPlot.Set(p.GpuMs);
            }
        }
    }

    /// <summary>The compiled frame, one pass per line: what checks and the profiler show.</summary>
    public string Describe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var p in passes)
        {
            sb.Append(p.Culled ? "(culled) " : "").Append(p.Name).Append(':');
            foreach (var r in p.ReadList) sb.Append(" reads ").Append(resources[r.Index].Name);
            if (p.Color.Valid) sb.Append(" writes ").Append(resources[p.Color.Index].Name);
            if (p.Depth.Valid) sb.Append(" depth ").Append(resources[p.Depth.Index].Name);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        foreach (var r in resources) if (!r.Imported) r.Texture?.Dispose();
    }
}
