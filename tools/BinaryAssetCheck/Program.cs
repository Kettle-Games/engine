using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Kettle.Serialization.Binary;

// BinaryAssetCheck [file.asset ...]
// Opens Unity binary serialized files, prints their tables and, for TerrainData, its field tree
// and a summary (heightmap, splat maps, prototypes, bounds, holes).
static class Program
{
    static readonly string Bards = Environment.GetEnvironmentVariable("KETTLE_BARDS") ?? @"C:\Projects\bards";

    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var paths = args.Length > 0 ? args : new[]
        {
            Path.Combine(Bards, @"Assets\World\Generated\Overworld Terrain.asset"),
            Path.Combine(Bards, @"Assets\New Terrain.asset"),
            Path.Combine(Bards, @"Assets\New Terrain 1.asset"),
        };
        int failures = 0;
        foreach (var p in paths)
        {
            try { Check(p); }
            catch (Exception e) { failures++; Console.WriteLine($"FAILED {p}: {e}"); }
            Console.WriteLine();
        }
        return failures;
    }

    static void Check(string path)
    {
        Console.WriteLine(new string('=', 100));
        Console.WriteLine(path);
        var sw = Stopwatch.StartNew();
        using var f = SerializedFileReader.Open(path);
        Console.WriteLine($"format {f.Version}, Unity {f.UnityVersion}, platform {f.TargetPlatform}, " +
                          $"typeTree {f.EnableTypeTree}, {(f.BigEndian ? "big" : "little")}-endian, " +
                          $"metadata {f.MetadataSize} B, data @{f.DataOffset}, file {f.FileSize} B " +
                          $"(opened in {sw.Elapsed.TotalMilliseconds:F1} ms)");

        Console.WriteLine($"types ({f.Types.Count}):");
        foreach (var t in f.Types)
        {
            int unknown = t.Nodes?.Count(n => n.Type.StartsWith("?") || n.Name.StartsWith("?")) ?? 0;
            Console.WriteLine($"  class {t.ClassID,-6} {t.TypeName,-24} nodes {t.Nodes?.Count ?? 0,-5} script {t.ScriptTypeIndex}" +
                              (unknown > 0 ? $"  !! {unknown} unresolved strings" : ""));
        }
        Console.WriteLine($"externals ({f.Externals.Count}):");
        foreach (var e in f.Externals) Console.WriteLine($"  {e}  {GuidAsset(e.Guid)}");
        Console.WriteLine($"script types ({f.ScriptTypes.Count}), ref types ({f.RefTypes.Count})");
        Console.WriteLine($"objects ({f.Objects.Count}):");
        foreach (var o in f.Objects)
            Console.WriteLine($"  pathID {o.PathID,-22} class {o.ClassID,-5} {o.TypeName,-20} @{o.ByteStart,-10} {o.ByteSize,10} B");

        // Read every object (proves the reader consumes exactly byteSize for each).
        foreach (var o in f.Objects)
        {
            var t = f.GetSerializedType(o);
            if (t?.Root == null) continue;
            sw.Restart();
            var node = f.ReadObject(o.PathID, out int consumed);
            string name = node["m_Name"].IsMissing ? "" : node["m_Name"].AsString();
            string fit = consumed == o.ByteSize ? "all bytes consumed" : $"!! consumed {consumed} of {o.ByteSize} bytes";
            Console.WriteLine($"  read {o.TypeName} '{name}' in {sw.Elapsed.TotalMilliseconds:F1} ms, {fit}");
            if (o.TypeName != "TerrainData")
            {
                node.Dump(Console.Out, 4, 3, "    ");
            }
        }

        var td = f.FindFirst("TerrainData");
        if (td == null) return;
        var terrain = f.ReadObject(td.Value.PathID);
        Console.WriteLine();
        Console.WriteLine("TerrainData field tree:");
        terrain.Dump(Console.Out, 6, 12, "  ");
        Console.WriteLine();
        Summarize(f, terrain);
    }

    static void Summarize(SerializedFileReader f, BinaryNode td)
    {
        Console.WriteLine("TerrainData summary:");
        Console.WriteLine($"  name: {td["m_Name"].AsString()}");

        var hm = td["m_Heightmap"];
        int res = hm.Has("m_Resolution") ? hm["m_Resolution"].AsInt() : -1;
        var scale = hm["m_Scale"].AsVector3();
        var heights = hm["m_Heights"];
        Console.WriteLine($"  heightmap resolution: {res}  m_Scale: ({scale.X}, {scale.Y}, {scale.Z})");
        if (res > 0)
            Console.WriteLine($"  => size: ({scale.X * (res - 1)}, {scale.Y}, {scale.Z * (res - 1)})  [x,z = scale * (res-1)]");
        if (!heights.IsMissing)
        {
            var h = heights.AsInt16Array();
            short min = short.MaxValue, max = short.MinValue;
            long sum = 0;
            foreach (short v in h) { if (v < min) min = v; if (v > max) max = v; sum += v; }
            Console.WriteLine($"  heights: {h.Length} x {heights.Data.GetType().GetElementType().Name} " +
                              $"(= {Math.Sqrt(h.Length):F2}^2), min {min}, max {max}, mean {(double)sum / h.Length:F1}");
            Console.WriteLine($"  heights in world units (v / 32766 * m_Scale.y): min {min / 32766.0 * scale.Y:F3}, max {max / 32766.0 * scale.Y:F3}");
            if (res > 0 && h.Length == res * res)
            {
                // Row-major [z, x]: print a few samples, corners and the centre.
                Console.WriteLine($"  samples [z,x]: [0,0]={h[0]} [0,{res - 1}]={h[res - 1]} [{res - 1},0]={h[(res - 1) * res]} " +
                                  $"[{res / 2},{res / 2}]={h[(res / 2) * res + res / 2]}");

                // Orientation: heights at compass points 0.7 of the way from the centre to the edge,
                // read as row = z (Unity's heights[y, x]) and, for contrast, as row = x.
                int c = res / 2, d = (int)((res / 2) * 0.7);
                foreach (var (label, dx, dz) in new[] { ("north +z", 0, d), ("east +x", d, 0), ("south -z", 0, -d), ("west -x", -d, 0) })
                {
                    int x = c + dx, z = c + dz;
                    Console.WriteLine($"  {label,-9} at local ({x * scale.X:F0}, {z * scale.Z:F0}) m: " +
                                      $"row=z {h[z * res + x] / 32766.0 * scale.Y,7:F1} m   (row=x would give {h[x * res + z] / 32766.0 * scale.Y,7:F1} m)");
                }
            }

            // Which divisor did Unity use? m_MinMaxPatchHeights holds normalised floats computed from the
            // int16 samples, so v * divisor should land on integers for the right one.
            if (!hm["m_MinMaxPatchHeights"].IsMissing)
            {
                var mm = hm["m_MinMaxPatchHeights"].AsFloatArray();
                foreach (double div in new[] { 32766.0, 32767.0, 32768.0 })
                {
                    double err = 0;
                    foreach (float v in mm) err = Math.Max(err, Math.Abs(v * div - Math.Round(v * div)));
                    Console.WriteLine($"  divisor {div}: max |v*div - round| over m_MinMaxPatchHeights = {err:F4}");
                }
                float mmMin = mm.Where((v, i) => i % 2 == 0).Min(), mmMax = mm.Where((v, i) => i % 2 == 1).Max();
                Console.WriteLine($"  m_MinMaxPatchHeights overall: min {mmMin} (x32766 = {mmMin * 32766:F2}), max {mmMax} (x32766 = {mmMax * 32766:F2})");
            }
        }
        var holes = hm["m_Holes"];
        if (!holes.IsMissing && holes.Count > 0)
        {
            var hb = holes.AsByteArray();
            int holeCount = hb.Count(b => b == 0);
            Console.WriteLine($"  holes: {hb.Length} bytes (= {Math.Sqrt(hb.Length):F0}^2, one per heightmap quad), " +
                              $"{holeCount} holes (0 = hole, 255 = solid)");
        }
        foreach (var c in hm.Children ?? new List<BinaryNode>())
            if (c.Name != "m_Heights" && c.Name != "m_Scale" && c.Name != "m_Resolution")
                Console.WriteLine($"  heightmap.{Short(c)}");

        var splat = td["m_SplatDatabase"];
        if (!splat.IsMissing)
        {
            Console.WriteLine("  splat database:");
            foreach (var c in splat.Children)
            {
                if (c.Kind == BinaryNodeKind.Array)
                {
                    Console.WriteLine($"    {c.Name}: {c.Count}");
                    foreach (var e in c.Children)
                        Console.WriteLine($"      {Describe(f, e)}");
                }
                else Console.WriteLine($"    {Short(c)}");
            }
        }

        var detail = td["m_DetailDatabase"];
        if (!detail.IsMissing)
        {
            Console.WriteLine("  detail database:");
            foreach (var c in detail.Children)
                Console.WriteLine($"    {Short(c)}");
            var protos = detail["m_DetailPrototypes"];
            if (!protos.IsMissing)
                foreach (var p in protos.Children)
                    Console.WriteLine($"      detail prototype: {Describe(f, p["prototype"])} prototypeTexture {Describe(f, p["prototypeTexture"])}");
            var tprotos = detail["m_TreePrototypes"];
            if (!tprotos.IsMissing)
                foreach (var p in tprotos.Children)
                    Console.WriteLine($"      tree prototype: {Describe(f, p["prefab"])} bendFactor {p["bendFactor"].AsFloat()}");
            var trees = detail["m_TreeInstances"];
            if (!trees.IsMissing && trees.Count > 0)
            {
                var first = trees[0];
                Console.WriteLine($"      tree instances: {trees.Count}, first: pos {first["position"].AsVector3()} index {first["index"].AsInt()}");
            }
        }

        foreach (var c in td.Children)
        {
            if (c.Name is "m_Name" or "m_Heightmap" or "m_SplatDatabase" or "m_DetailDatabase") continue;
            Console.WriteLine($"  {Short(c)}");
        }
    }

    static string Short(BinaryNode c)
    {
        var w = new StringWriter();
        c.Dump(w, 4, 2);
        var lines = w.ToString().TrimEnd().Split('\n');
        return lines.Length <= 6 ? string.Join("\n    ", lines.Select(l => l.TrimEnd()))
            : string.Join("\n    ", lines.Take(6).Select(l => l.TrimEnd())) + $"\n    … ({lines.Length - 6} more lines)";
    }

    static string Describe(SerializedFileReader f, BinaryNode pptr)
    {
        if (pptr.IsMissing) return "-";
        if (!pptr.IsPPtr) return pptr.ToString();
        var (fileID, pathID) = pptr.AsPPtr();
        if (fileID == 0 && pathID == 0) return "null";
        if (fileID == 0)
        {
            if (f.TryGetObject(pathID, out var o))
            {
                string extra = "";
                if (o.TypeName == "Texture2D")
                {
                    var tex = f.ReadObject(pathID);
                    extra = $" '{tex["m_Name"].AsString()}' {tex["m_Width"].AsInt()}x{tex["m_Height"].AsInt()} format {tex["m_TextureFormat"].AsInt()}";
                }
                return $"{pptr.TypeName} -> local {pathID} ({o.TypeName}){extra}";
            }
            return $"{pptr.TypeName} -> local {pathID} (missing)";
        }
        var e = fileID - 1 < f.Externals.Count ? f.Externals[fileID - 1] : null;
        return $"{pptr.TypeName} -> external #{fileID} guid {e?.Guid} fileID {pathID} {GuidAsset(e?.Guid)}";
    }

    static Dictionary<string, string> guidIndex;

    /// <summary>Asset path for a guid, found by scanning Bards' .meta files once.</summary>
    static string GuidAsset(string guid)
    {
        if (guid == null) return "";
        if (guidIndex == null)
        {
            guidIndex = new Dictionary<string, string>();
            foreach (var meta in Directory.EnumerateFiles(Path.Combine(Bards, "Assets"), "*.meta", SearchOption.AllDirectories))
            {
                foreach (var line in File.ReadLines(meta).Take(3))
                    if (line.StartsWith("guid: "))
                    {
                        guidIndex[line.Substring(6).Trim()] = Path.GetRelativePath(Bards, meta[..^5]);
                        break;
                    }
            }
        }
        return guidIndex.TryGetValue(guid, out var p) ? $"({p})" : "(not in Assets)";
    }
}
