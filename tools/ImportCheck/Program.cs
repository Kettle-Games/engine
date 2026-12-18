using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Kettle;
using Kettle.Compat;
using Kettle.Compat.Importers;
using Kettle.Compat.Loading;
using UnityEngine;
using Object = UnityEngine.Object;

// ImportCheck [projectRoot]
// Loads every .shader, .mat and image of a Unity project through the Kettle importers, the Overworld TerrainData and the
// Mesh documents (Overworld.unity's embedded ones and the .asset meshes), the built-in resources and Shader.Find names,
// and prints counts, failures and a few spot values. Exit code = number of failures.
static class Program
{
    static int failures;
    static readonly List<string> failed = new List<string>();

    static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string root = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("KETTLE_BARDS") ?? @"C:\Projects\bards";
        Log.Echo = false;
        var warnings = new List<string>();
        Log.Logged += (lvl, msg) => { if (lvl != LogLevel.Info) lock (warnings) warnings.Add(msg); };
        var total = Stopwatch.StartNew();

        AssetLoader.Init(root);
        UnityImporters.Init();
        var db = AssetLoader.Db;
        var paths = db.AssetPaths.Where(p => p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p, StringComparer.Ordinal).ToList();

        // ---- shaders ----
        var sw = Stopwatch.StartNew();
        int shaders = 0;
        foreach (var p in paths.Where(p => p.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)))
        {
            var s = AssetLoader.LoadMain(p, typeof(Shader)) as Shader;
            if (s == null || s.Asset == null) { Fail("shader " + p); continue; }
            shaders++;
        }
        Console.WriteLine($"shaders:   {shaders} loaded ({sw.ElapsedMilliseconds} ms)");
        var flat = Shader.Find("Bards/Flat Lit");
        Console.WriteLine($"  Bards/Flat Lit: {flat?.GetPropertyCount()} properties, passes [{string.Join(", ", flat?.PassNames ?? new List<string>())}], queue {flat?.renderQueue}, keywords {flat?.DeclaredKeywords.Count}");
        foreach (var n in new[] { "Bards/Flat Lit", "Bards/Foliage", "Bards/Water", "Bards/Grass", "Bards/Flat Terrain", "Hidden/Bards/Ground Fog Sim",
                                  "Skybox/Procedural", "Sprites/Default", "Standard", "Universal Render Pipeline/Lit",
                                  "Universal Render Pipeline/Particles/Unlit", "Universal Render Pipeline/Unlit", "UI/Default" })
        {
            var s = Shader.Find(n);
            if (s == null) Fail("Shader.Find " + n);
            else Console.WriteLine($"  Find(\"{n}\") -> {s.name}, queue {s.renderQueue}, {s.GetPropertyCount()} props, {s.passCount} passes");
        }
        foreach (var kv in ShaderImporter.ProjectShaderNames.OrderBy(k => k.Key))
            if (kv.Key.StartsWith("Bards", StringComparison.Ordinal) || kv.Key.StartsWith("Hidden/Bards", StringComparison.Ordinal))
                if (Shader.Find(kv.Key) == null) Fail("Shader.Find " + kv.Key);
        // same instance by GUID and by name
        var byGuid = AssetLoader.Load("ccce67447a8246fba4020277bb66565f", 4800000, typeof(Shader));
        Console.WriteLine($"  same Shader by GUID and by name: {ReferenceEquals(byGuid, flat)}");
        if (!ReferenceEquals(byGuid, flat)) Fail("Flat Lit instance differs by GUID / name");

        // ---- materials ----
        sw.Restart();
        int mats = 0, errorShader = 0;
        Material sample = null;
        var byShader = new Dictionary<string, int>();
        foreach (var p in paths.Where(p => p.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)))
        {
            var m = AssetLoader.LoadMain(p, typeof(Material)) as Material;
            if (m == null) { Fail("material " + p); continue; }
            mats++;
            string sn = m.shader?.name ?? "(none)";
            byShader[sn] = byShader.TryGetValue(sn, out var c) ? c + 1 : 1;
            if (sn == Kettle.Shaders.BuiltinShaderLibrary.ErrorShaderName) { errorShader++; Console.WriteLine($"  error shader: {p}"); }
            if (sample == null && p.EndsWith("Crow/Beak.mat", StringComparison.Ordinal)) sample = m;
        }
        Console.WriteLine($"materials: {mats} loaded, {errorShader} on the error shader ({sw.ElapsedMilliseconds} ms)");
        foreach (var kv in byShader.OrderByDescending(k => k.Value)) Console.WriteLine($"  {kv.Value,4} x {kv.Key}");
        if (sample != null)
            Console.WriteLine($"  Crow/Beak.mat: _BaseColor {sample.GetColor("_BaseColor")}, _Wrap {sample.GetFloat("_Wrap")}, _Faceted {sample.GetFloat("_Faceted")}, " +
                              $"_MortarWidth (default) {sample.GetFloat("_MortarWidth")}, queue {sample.renderQueue}, keywords [{string.Join(" ", sample.shaderKeywords)}], " +
                              $"MotionVectors pass enabled {sample.GetShaderPassEnabled("MOTIONVECTORS")}, color {sample.color}");
        var sky = AssetLoader.LoadMain("Assets/World/Generated/Sky.mat", typeof(Material)) as Material;
        Console.WriteLine($"  Sky.mat: shader {sky?.shader?.name}, _Exposure {sky?.GetFloat("_Exposure")}, _SkyTint {sky?.GetColor("_SkyTint")}, keywords [{string.Join(" ", sky?.shaderKeywords ?? new string[0])}]");
        var texMat = paths.Where(p => p.EndsWith(".mat")).Select(p => AssetLoader.LoadMain(p, typeof(Material)) as Material)
                          .FirstOrDefault(m => m != null && m.Sheet.Textures != null && m.Sheet.Textures.Count > 0);
        if (texMat != null)
        {
            var id = texMat.Sheet.Textures.Keys.First();
            texMat.Sheet.TryGetTextureST(id, out var st);
            Console.WriteLine($"  textured material {texMat.name}: {ShaderIds.Name(id)} = {texMat.Sheet.Textures[id]?.name} ST {st}");
        }

        // ---- textures ----
        sw.Restart();
        int texs = 0, sprites = 0;
        foreach (var p in paths.Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)))
        {
            var t = AssetLoader.LoadMain(p, typeof(Texture2D)) as Texture2D;
            if (t == null) { Fail("texture " + p); continue; }
            texs++;
            db.TryGetGuid(p, out var g);
            if (db.GetImporter(g)?.GetInt("textureType", 0) == 8)
            {
                var sp = AssetLoader.LoadMain(p, typeof(Sprite)) as Sprite;
                if (sp == null) Fail("sprite " + p); else sprites++;
            }
        }
        Console.WriteLine($"textures:  {texs} loaded, {sprites} sprite textures ({sw.ElapsedMilliseconds} ms)");
        var ground = AssetLoader.LoadMain("Assets/World/Generated/Ground.png", typeof(Texture2D)) as Texture2D;
        Console.WriteLine($"  Ground.png {ground?.width}x{ground?.height} mips {ground?.mipChainRequested} linear {ground?.linear} filter {ground?.filterMode} wrap {ground?.wrapModeU}, pixel(1024,1024) {ground?.GetPixel(1024, 1024)}");
        var mist = AssetLoader.LoadMain("Assets/World/Generated/Mist.png", typeof(Texture2D)) as Texture2D;
        Console.WriteLine($"  Mist.png {mist?.width}x{mist?.height} linear {mist?.linear} mips {mist?.mipChainRequested}");
        var oval = AssetLoader.LoadMain("Assets/Face/oval.png", typeof(Sprite)) as Sprite;
        Console.WriteLine($"  Face/oval sprite: rect {oval?.rect}, pivot {oval?.pivot}, ppu {oval?.pixelsPerUnit}, texture wrap {oval?.texture?.wrapModeU}");
        if (db.TryGetGuid("Assets/TextMesh Pro/Sprites/EmojiOne.png", out var emojiGuid))
        {
            AssetLoader.Load(emojiGuid, 2800000, typeof(Texture2D));
            var e5 = AssetLoader.Load(emojiGuid, 21300026, typeof(Sprite)) as Sprite;
            Console.WriteLine($"  EmojiOne (textureType Default, so no sprites in Unity either) 21300026 -> {(e5 == null ? "null" : e5.name)}");
        }

        var tmp = AssetLoader.LoadMain("Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset", typeof(Object));
        if (db.TryGetGuid("Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset", out var fontGuid))
        {
            var atlas = AssetLoader.Load(fontGuid, 28684132378477856, typeof(Texture2D)) as Texture2D;
            int nonZero = 0; if (atlas != null) foreach (var c in atlas.Pixels32) if (c.a != 0) nonZero++;
            Console.WriteLine($"  TMP atlas (YAML Texture2D): {atlas?.name} {atlas?.width}x{atlas?.height} {atlas?.format}, {nonZero} texels with alpha; font asset {tmp?.GetType().Name ?? "null (no game assembly)"}");
            if (atlas == null || nonZero == 0) Fail("TMP atlas texture");
        }

        int yamlTex = 0;
        foreach (var p in paths.Where(p => p.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)))
        {
            if (!Kettle.Serialization.UnityYaml.HasYamlHeader(File.ReadAllBytes(AssetLoader.FullPathOf(p)))) continue;
            if (!db.TryGetGuid(p, out var g)) continue;
            foreach (var d in AssetLoader.Yaml(p).Documents.Where(d => d.ClassId == 28))
            {
                var t = AssetLoader.Load(g, d.FileId, typeof(Texture2D)) as Texture2D;
                if (t == null) Fail($"YAML Texture2D {p}#{d.FileId}");
                else { yamlTex++; Console.WriteLine($"  YAML Texture2D {p}: {t.name} {t.width}x{t.height} {t.format} linear {t.linear}"); }
            }
        }

        // ---- terrain ----
        sw.Restart();
        var td = AssetLoader.Load("9e7d4b79819068a4ea4777bd1dcf84c7", 15600000, typeof(TerrainData)) as TerrainData;
        if (td == null) Fail("Overworld TerrainData");
        else
        {
            int res = td.heightmapResolution, holes = 0;
            for (int z = 0; z < res - 1; z++) for (int x = 0; x < res - 1; x++) if (td.IsHole(x, z)) holes++;
            Console.WriteLine($"terrain:   {td.name} res {res} size {td.size} ({sw.ElapsedMilliseconds} ms)");
            Console.WriteLine($"  height at centre (1024,1024): {td.GetHeight(1024, 1024)} m (expect ~46.0), north (1200,2039 m) {td.GetInterpolatedHeight(1200f / 2400, 2039f / 2400):F1} m (expect ~477), holes {holes} (expect 3585)");
            var layers = td.terrainLayers;
            Console.WriteLine($"  layers {layers.Length}: {string.Join(", ", layers.Select(l => $"{l.name} diffuse {l.diffuseTexture?.name} tile {l.tileSize}"))}, alphamap res {td.alphamapResolution}");
            if (Math.Abs(td.GetHeight(1024, 1024) - 46.0f) > 0.1f) Fail("terrain centre height");
            if (holes != 3585) Fail("terrain holes");
        }

        // ---- meshes ----
        sw.Restart();
        int meshes = 0, verts = 0;
        var scene = AssetLoader.Yaml("Assets/Overworld.unity");
        foreach (var d in scene.Documents.Where(d => d.ClassId == 43))
        {
            var m = MeshImporter.Read(d);
            if (m == null || m.vertexCount == 0) { Fail($"Overworld mesh {d.FileId}"); continue; }
            meshes++; verts += m.vertexCount;
            Console.WriteLine($"  Overworld mesh {d.FileId} '{m.name}': {m.vertexCount} verts, {m.subMeshCount} submeshes, {m.IndexCount} indices, normals {m.HasNormals}, colours {m.HasColors}, bounds {m.bounds}");
        }
        int assetMeshes = 0, emptyMeshes = 0;
        Mesh sampleMesh = null;
        foreach (var p in paths.Where(p => p.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)))
        {
            var bytes = File.ReadAllBytes(Path.Combine(root, p));
            if (!Kettle.Serialization.UnityYaml.HasYamlHeader(bytes)) continue;
            var y = AssetLoader.Yaml(p);
            if (!db.TryGetGuid(p, out var g)) continue;
            foreach (var d in y.Documents.Where(d => d.ClassId == 43))
            {
                var m = AssetLoader.Load(g, d.FileId, typeof(Mesh)) as Mesh;
                int expectV = d.Root["m_VertexData"]?.GetInt("m_VertexCount", 0) ?? 0;
                if (m == null || m.vertexCount != expectV) { Fail($"mesh {p}#{d.FileId}"); continue; }
                if (expectV == 0) { emptyMeshes++; continue; }
                assetMeshes++; verts += m.vertexCount;
                sampleMesh ??= m;
                if (m.IndexCount > 0)
                {
                    int max = 0; foreach (var i in m.Indices) max = Math.Max(max, i);
                    if (max >= m.vertexCount) Fail($"mesh {p}#{d.FileId}: index {max} >= {m.vertexCount}");
                }
            }
        }
        Console.WriteLine($"meshes:    {meshes} in Overworld.unity, {assetMeshes} in .asset files (+{emptyMeshes} empty placeholders), {verts} vertices ({sw.ElapsedMilliseconds} ms)");
        if (sampleMesh != null)
            Console.WriteLine($"  {sampleMesh.name}: v0 {sampleMesh.Positions[0]} n0 {(sampleMesh.HasNormals ? sampleMesh.Normals[0].ToString() : "-")} c0 {(sampleMesh.HasColors ? sampleMesh.Colors[0].ToString() : "-")} uv0 {sampleMesh.UV(0)[0]}, bounds {sampleMesh.bounds}");

        // ---- embedded references through FileLoader (the scene) ----
        sw.Restart();
        try
        {
            var loader = new FileLoader("Assets/Overworld.unity", scene, asPrefab: false);
            loader.Load();
            int filters = 0, withMesh = 0, renderers = 0, withMat = 0, lights = 0;
            foreach (var o in loader.Objects.Values)
            {
                if (o is MeshFilter mf) { filters++; if (mf.sharedMesh != null) withMesh++; }
                if (o is MeshRenderer mr) { renderers++; if (mr.sharedMaterial != null) withMat++; }
                if (o is Light) lights++;
            }
            var terrains = loader.Objects.Values.OfType<Terrain>().ToList();
            Console.WriteLine($"scene:     Overworld.unity {loader.Objects.Count} objects; MeshFilters {withMesh}/{filters} with a mesh, MeshRenderers {withMat}/{renderers} with a material, {lights} lights, terrains {terrains.Count} (data {terrains.FirstOrDefault()?.terrainData?.name}) ({sw.ElapsedMilliseconds} ms)");
            var embedded = scene.Documents.Where(d => d.ClassId == 43).Select(d => d.FileId).ToHashSet();
            int embeddedUsed = loader.Objects.Values.OfType<MeshFilter>().Count(mf => mf.sharedMesh != null && db.TryGetGuid("Assets/Overworld.unity", out var sg)
                                && embedded.Any(id => AssetLoader.TryGetCached(sg, id, out var x) && ReferenceEquals(x, mf.sharedMesh)));
            Console.WriteLine($"  MeshFilters using the scene's embedded meshes: {embeddedUsed} (expect {embedded.Count})");
            if (embeddedUsed != embedded.Count) Fail("embedded scene meshes not wired");
            // RenderSettings through Boot.SceneSettings
            SceneRegistry.LoadingScene = SceneRegistry.NewScene("Overworld", "Assets/Overworld.unity");
            SceneRegistry.LoadingScene.Source = loader;
            Kettle.Compat.Boot.SceneSettings?.Invoke(scene);
            Console.WriteLine($"  RenderSettings: fog {RenderSettings.fog} {RenderSettings.fogMode} {RenderSettings.fogColor} {RenderSettings.fogStartDistance}-{RenderSettings.fogEndDistance}, " +
                              $"ambient {RenderSettings.ambientMode} sky {RenderSettings.ambientSkyColor}, skybox {RenderSettings.skybox?.name} ({RenderSettings.skybox?.shader?.name}), sun {RenderSettings.sun?.name}");
            if (RenderSettings.skybox == null) Fail("RenderSettings.skybox");
            if (RenderSettings.sun == null) Fail("RenderSettings.sun");
        }
        catch (Exception e) { Fail("scene load: " + e); }

        // ---- built-ins ----
        var builtinGuidE = Kettle.Assets.BuiltinGuids.ExtraResources;
        var builtinGuidF = Kettle.Assets.BuiltinGuids.DefaultResources;
        foreach (var (g, id, t) in new[] { (builtinGuidE, 10202L, typeof(Mesh)), (builtinGuidE, 10207L, typeof(Mesh)), (builtinGuidE, 10209L, typeof(Mesh)),
                                            (builtinGuidF, 10303L, typeof(Material)), (builtinGuidF, 10304L, typeof(Material)), (builtinGuidF, 10754L, typeof(Material)), (builtinGuidF, 106L, typeof(Shader)) })
        {
            var o = AssetLoader.Load(new Kettle.Assets.ObjectRef(id, g, 0), t);
            if (o == null) Fail($"built-in {id}");
            else Console.WriteLine($"  built-in {id}: {o.GetType().Name} '{o.name}'{(o is Material bm ? " shader " + bm.shader?.name : "")}");
        }

        Console.WriteLine();
        var notYet = Log.NotYetList.OrderBy(s => s).ToList();
        Console.WriteLine($"not yet ({notYet.Count}): " + string.Join("; ", notYet.Where(s => !s.StartsWith("script ")).Take(60)) + $" (+{notYet.Count(s => s.StartsWith("script "))} game scripts: no game assembly here)");
        var other = warnings.Where(w => !w.StartsWith("not yet:")).ToList();
        Console.WriteLine($"warnings/errors ({other.Count}):");
        foreach (var w in other.Take(30)) Console.WriteLine("  " + (w.Length > 300 ? w.Substring(0, 300) + "..." : w));
        Console.WriteLine();
        Console.WriteLine($"{failures} failures in {total.ElapsedMilliseconds} ms");
        foreach (var f in failed) Console.WriteLine("  FAILED " + f);
        return failures;
    }

    static void Fail(string what) { failures++; failed.Add(what); }
}
