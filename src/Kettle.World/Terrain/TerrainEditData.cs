using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Kettle.World
{
    /// <summary>Sculpting tools (docs/TerrainEditor.md "Tools"). New ones go at the end (files store the names anyway).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TerrainTool { Raise, Lower, Smooth, Flatten, Paint, Scatter, Erase, Terrace, Roughen, Sharpen, Relax, Grab, Clone, Erode }

    /// <summary>One brush stamp: terrain-local metres (x, z from the terrain's corner) and pressure 0..1.</summary>
    public struct TerrainDab
    {
        public float X { get; set; }
        public float Z { get; set; }
        public float P { get; set; }
        /// <summary>Grab: how far the ground under the brush is pulled by this dab (metres, from the previous dab).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float DX { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float DZ { get; set; }
    }

    /// <summary>A stroke is vector data, never pixels: re-rasterised on load at whatever resolution the terrain has.</summary>
    public sealed class TerrainStroke
    {
        public TerrainTool Tool { get; set; }
        /// <summary>Brush radius in metres.</summary>
        public float Radius { get; set; } = 12f;
        /// <summary>Raise/lower: metres per dab at full pressure. Smooth/flatten: blend per dab (0..1).</summary>
        public float Strength { get; set; } = 0.25f;
        /// <summary>0 = soft all the way from the centre, 1 = a hard disc.</summary>
        public float Hardness { get; set; } = 0.3f;
        /// <summary>Flatten: the height (metres above the terrain origin) picked at the stroke's start.</summary>
        public float Target { get; set; }
        /// <summary>Flatten to a slope (a plane through three points): the target rises this much per metre of x and of z
        /// from the stroke's first dab, where it is <see cref="Target"/>. Both 0 = level.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float PlaneX { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float PlaneZ { get; set; }
        /// <summary>Terrace: the height of a step (m). Roughen: the noise's feature size (m).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float Step { get; set; }
        /// <summary>Clone: where the ground is copied from, as an offset from each dab (metres).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float OffsetX { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float OffsetZ { get; set; }
        /// <summary>Paint: the ground colour ("#rrggbb", sRGB) and, for reading the file, its palette name.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string Color { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string Paint { get; set; }
        /// <summary>Scatter / erase: the scatter set's kind by name ("" or null = erase any) and instances per 100 m² at full strength.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string Kind { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public float Density { get; set; }
        public List<TerrainDab> Dabs { get; set; } = new List<TerrainDab>();
    }

    public sealed class TerrainEditLayer
    {
        public string Name { get; set; } = "Layer";
        public bool Visible { get; set; } = true;
        /// <summary>Scales every stroke's effect (0..1): fade a layer instead of repainting it.</summary>
        public float Opacity { get; set; } = 1f;
        /// <summary>Where in the world's pipeline the layer applies: "finish" (on top of the baked terrain) or "landform"
        /// (before a generator's later stages, for a project whose plug-in regenerates the world, T3).</summary>
        public string Stage { get; set; } = "finish";
        public List<TerrainStroke> Strokes { get; set; } = new List<TerrainStroke>();
    }

    public sealed class TerrainEditSet
    {
        public List<TerrainEditLayer> Layers { get; set; } = new List<TerrainEditLayer>();
    }

    /// <summary>The file: edits per terrain, keyed by the TerrainData asset's path.</summary>
    public sealed class TerrainEditFile
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, TerrainEditSet> Terrains { get; set; } = new Dictionary<string, TerrainEditSet>();
    }
}
