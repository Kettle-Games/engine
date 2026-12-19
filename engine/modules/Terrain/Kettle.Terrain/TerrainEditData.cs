using System.Collections.Generic;

namespace Kettle.Terrain
{
    /// <summary>Sculpting tools . New ones go at the end (files store the names anyway).</summary>
    public enum TerrainTool { Raise, Lower, Smooth, Flatten, Paint, Scatter, Erase, Terrace, Roughen, Sharpen, Relax, Grab, Clone, Erode }

    /// <summary>One brush stamp: terrain-local metres (x, z from the terrain's corner) and pressure 0..1.</summary>
    public struct TerrainDab
    {
        public float X { get; set; }
        public float Z { get; set; }
        public float P { get; set; }
        /// <summary>Grab: how far the ground under the brush is pulled by this dab (metres, from the previous dab).</summary>
        public float DX { get; set; }
        public float DZ { get; set; }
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
        public float PlaneX { get; set; }
        public float PlaneZ { get; set; }
        /// <summary>Terrace: the height of a step (m). Roughen: the noise's feature size (m).</summary>
        public float Step { get; set; }
        /// <summary>Clone: where the ground is copied from, as an offset from each dab (metres).</summary>
        public float OffsetX { get; set; }
        public float OffsetZ { get; set; }
        /// <summary>Paint: the ground colour ("#rrggbb", sRGB) and, for reading the file, its palette name.</summary>
        public string Color { get; set; }
        public string Paint { get; set; }
        /// <summary>Scatter / erase: the ScatterField kind ("" or null = erase any) and instances per 100 m² at full strength.</summary>
        public string Kind { get; set; }
        public float Density { get; set; }
        public List<TerrainDab> Dabs { get; set; } = new List<TerrainDab>();
    }

    public sealed class TerrainEditLayer
    {
        public string Name { get; set; } = "Layer";
        public bool Visible { get; set; } = true;
        /// <summary>Scales every stroke's effect (0..1): fade a layer instead of repainting it.</summary>
        public float Opacity { get; set; } = 1f;
        public List<TerrainStroke> Strokes { get; set; } = new List<TerrainStroke>();
    }

}
