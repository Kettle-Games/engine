using System.Globalization;
using System.Numerics;
using System.Text;
using Kettle.Render;

namespace Kettle.Unity.Import;

/// <summary>
/// Converts a Unity project's scenes into a Kettle project (milestone 13). Reads the Unity project in place and never
/// writes to it. Per object: the hierarchy and transforms; mesh renderers (Unity's built-in meshes become shapes, mesh
/// assets become .kmodel files with their materials); lights; cameras; box, sphere and capsule colliders;
/// rigidbodies; the scene's fog as a global volume. Game scripts (MonoBehaviours) are kept on their objects as data,
/// named by their class, with their serialized fields, until the scripts themselves come over. What isn't brought
/// over is counted in the report with the reason.
/// </summary>
public sealed partial class UnityConverter
{
    public readonly UnityProject Project;
    public readonly string Out;
    public readonly ConvertReport Report = new();
    /// <summary>Terrains with more samples a side are thinned to this (every second sample, and so on).</summary>
    public int MaxTerrainResolution = 1025;
    /// <summary>The game's port plan (its shader map names the game's shaders as Kettle's), or null.</summary>
    public PortPlan Port { get; set; }
    readonly Dictionary<string, Assembled> prefabs = new();
    readonly Dictionary<string, string> models = new(StringComparer.Ordinal);   // mesh + materials → model path
    readonly Dictionary<string, UnityMesh.Result> meshes = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> collisionMeshes = new(StringComparer.Ordinal);   // mesh → .kcol path

    public UnityConverter(UnityProject project, string outDir)
    {
        Project = project;
        Out = Path.GetFullPath(outDir);
    }

    /// <summary>Converts one thing. What goes wrong with it is in the report and the log, and the rest goes on.</summary>
    bool Attempt(string what, string where, Action convert)
    {
        try { convert(); return true; }
        catch (Exception e) when (ProjectFiles.OneFiles(e))
        {
            Report.Skip(what, $"{where}: {e.Message}");
            Log.Warn($"{what} left behind: {where}: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    // ---- scenes ----

    readonly Dictionary<string, string> sceneNames = new(StringComparer.OrdinalIgnoreCase);   // name → its Unity path

    sealed class Context
    {
        public Assembled A;
        public SceneData Scene;
        public ulong Seed;
        public readonly Dictionary<long, ObjectId> ObjectOf = new();   // GameObject file ID → Kettle object
        public readonly Dictionary<long, long> GameObjectOfComponent = new();
    }

    /// <summary>Converts one scene (path relative to the Unity project) and writes it to scenes/&lt;name&gt;.scene.json.</summary>
    public SceneData ConvertScene(string scenePath, out string written)
    {
        var file = Project.FileAt(scenePath) ?? throw new FileNotFoundException($"{scenePath}: not a text Unity scene", scenePath);
        var scene = Convert(file, scenePath);
        // two scenes of one name in different folders: the second isn't written over the first
        string name = scene.Name;
        for (int n = 2; !sceneNames.TryAdd(scene.Name, scenePath) && sceneNames[scene.Name] != scenePath; n++) scene.Name = $"{name} {n}";
        if (scene.Name != name) Report.Notes.Add($"Scene {scenePath} is called \"{scene.Name}\": {sceneNames[name]} has the name {name}.");
        Directory.CreateDirectory(Path.Combine(Out, "scenes"));
        written = $"scenes/{scene.Name}.scene.json";
        SceneFormat.Save(scene, Path.Combine(Out, written));
        Report.Count("scene");
        return scene;
    }

    /// <summary>Where a Unity prefab referenced from a script's field is written: its path under prefabs/ (what the
    /// field holds; Kettle builds it as a template object for Instantiate).</summary>
    public static string PrefabPath(string unityPath)
    {
        string p = unityPath.Replace('\\', '/');
        if (p.StartsWith("Assets/", StringComparison.Ordinal)) p = p["Assets/".Length..];
        return "prefabs/" + p + ".json";
    }

    readonly Queue<string> prefabsToWrite = new();
    readonly HashSet<string> prefabsAsked = new(StringComparer.Ordinal);

    /// <summary>Writes every prefab that script fields refer to (and those they refer to in turn).</summary>
    public int ConvertReferencedPrefabs()
    {
        int n = 0;
        while (prefabsToWrite.TryDequeue(out var unityPath))
        {
            var file = Project.FileAt(unityPath);
            if (file == null) { Report.Skip("prefab", $"{unityPath} isn't a text prefab"); continue; }
            n++;
            Attempt("prefab", unityPath, () =>
            {
                var data = Convert(file, unityPath);
                string target = Path.Combine(Out, PrefabPath(unityPath));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                SceneFormat.Save(data, target);
                Report.Count("prefab referenced by a script");
            });
        }
        return n;
    }

    /// <summary>A scene or prefab file's objects as Kettle data.</summary>
    SceneData Convert(UnityFile file, string unityPath)
    {
        var cx = new Context { Scene = new SceneData { Name = Path.GetFileNameWithoutExtension(unityPath) }, Seed = Hash(file.Guid ?? unityPath) };
        cx.A = Assembled.Expand(Project, file, Report, prefabs);

        // GameObjects and their transforms
        var transformOf = new Dictionary<UnityObject, UnityObject>();   // GameObject → Transform
        var goOf = new Dictionary<UnityObject, UnityObject>();          // Transform → GameObject
        foreach (var o in cx.A.Objects)
        {
            if (o.ClassId is not (4 or 224)) continue;
            var go = cx.A.Resolve(UnityRef.Of(o.Body["m_GameObject"]));
            if (go == null) continue;
            transformOf[go] = o; goOf[o] = go;
        }
        // children in their parent's order, then any the parent's list doesn't name (copied prefab roots)
        var children = new Dictionary<UnityObject, List<UnityObject>>();
        var roots = new List<UnityObject>();
        foreach (var t in goOf.Keys)
        {
            var father = cx.A.Resolve(UnityRef.Of(t.Body["m_Father"]));
            if (father == null || !goOf.ContainsKey(father)) { roots.Add(t); continue; }
            if (!children.TryGetValue(father, out var list)) children[father] = list = new();
            list.Add(t);
        }
        foreach (var (father, list) in children)
        {
            var order = new Dictionary<UnityObject, int>();
            var named = father.Body["m_Children"] as YSeq;
            if (named != null)
                for (int i = 0; i < named.Count; i++) if (cx.A.Resolve(UnityRef.Of(named[i])) is UnityObject c) order.TryAdd(c, i);
            var keyed = list.Select((c, i) => (c, k: order.TryGetValue(c, out int at) ? at : named?.Count + i ?? i)).OrderBy(x => x.k).Select(x => x.c).ToList();
            list.Clear(); list.AddRange(keyed);
        }
        var sceneRoots = file.Objects.FirstOrDefault(o => o.ClassId == 1660057539)?.Body["m_Roots"] as YSeq;
        if (sceneRoots != null)
        {
            var order = new Dictionary<UnityObject, int>();
            for (int i = 0; i < sceneRoots.Count; i++) if (cx.A.Resolve(UnityRef.Of(sceneRoots[i])) is UnityObject r) order.TryAdd(r, i);
            roots = roots.Select((r, i) => (r, k: order.TryGetValue(r, out int at) ? at : sceneRoots.Count + i)).OrderBy(x => x.k).Select(x => x.r).ToList();
        }

        // first pass: IDs for every object, so references between them resolve
        void Name(UnityObject t)
        {
            var go = goOf[t];
            cx.ObjectOf[go.FileId] = Id(cx, go.FileId, 0);
            if (go.Body["m_Component"] is YSeq comps)
                foreach (var c in comps.Items) { var r = UnityRef.Of(c["component"]); var co = cx.A.Resolve(r); if (co != null) cx.GameObjectOfComponent[co.FileId] = go.FileId; }
            if (children.TryGetValue(t, out var kids)) foreach (var k in kids) Name(k);
        }
        foreach (var r in roots) Name(r);

        void Make(UnityObject t, ObjectId parent)
        {
            var go = goOf[t];
            if (cx.Scene.Contains(cx.ObjectOf[go.FileId])) { Report.Skip("object", $"{unityPath}: two with the file ID {go.FileId}"); return; }
            var o = new ObjectData { Id = cx.ObjectOf[go.FileId], Name = go.Body["m_Name"]?.Text ?? "GameObject", Parent = parent };
            if (go.Body["m_IsActive"]?.Int(1) == 0) { o.Active = false; Report.Count("object switched off"); }
            if (go.Body["m_Layer"]?.Int() is int layer and > 0) { o.Layer = layer; Report.Count("object on a layer"); }
            if (cx.A.InstanceRoots.TryGetValue(go, out string prefab)) { o.Extra.Add(new("prefab", Value.Of(PrefabPath(prefab)))); Report.Count("prefab instance root named"); }
            cx.Scene.Insert(o, -1);
            Report.Count("object");
            o.Components.Add(TransformData(cx, t));
            var made = new List<ObjectData>();
            if (go.Body["m_Component"] is YSeq comps)
                foreach (var c in comps.Items)
                {
                    var co = cx.A.Resolve(UnityRef.Of(c["component"]));
                    if (co == null) { Report.Skip("component", "missing (its prefab or script isn't in the project)"); continue; }
                    if (co.ClassId is 4 or 224) continue;
                    int had = o.Components.Count, hadMade = made.Count;
                    if (Attempt(co.Type ?? "component", $"{o.Name} in {unityPath}", () => Component(cx, go, co, o, made))) continue;
                    while (o.Components.Count > had) o.Components.RemoveAt(o.Components.Count - 1);   // not half of one
                    made.RemoveRange(hadMade, made.Count - hadMade);
                }
            foreach (var extra in made) cx.Scene.Insert(extra, -1);
            if (children.TryGetValue(t, out var kids)) foreach (var k in kids) Make(k, o.Id);
        }
        foreach (var r in roots) Make(r, ObjectId.None);

        foreach (var o in file.Objects) if (o.ClassId == 104) Attempt("render settings", unityPath, () => RenderSettings(cx, o));
        return cx.Scene;
    }

    /// <summary>Writes kettle.project.json (starting in the first scene) and the conversion report. With
    /// <paramref name="scripts"/>, the project's scripts are the rewritten ones in scripts/ (ScriptRewriter writes them),
    /// so a build compiles them in.</summary>
    public void WriteProject(string name, IReadOnlyList<string> scenes, bool scripts = false)
    {
        Directory.CreateDirectory(Out);
        ConvertReferencedPrefabs();
        ConvertResources();
        // prefabs name data assets and data assets name prefabs (an instrument's world model): until neither asks for more
        do ConvertReferencedAssets(); while (ConvertReferencedPrefabs() > 0);
        ConvertModelClips();
        var sb = new StringBuilder();
        sb.Append("{\n  \"kettle\": \"project\",\n  \"version\": 2,\n");
        sb.Append($"  \"name\": {Value.Of(name).ToJson()},\n");
        if (scenes.Count > 0) sb.Append($"  \"start\": {Value.Of(scenes[0]).ToJson()},\n");
        sb.Append("  \"scenes\": [").Append(string.Join(", ", scenes.Select(s => Value.Of(s).ToJson()))).Append("],\n");
        void Left(string file, string why) => Report.Skip("file", $"{Path.GetRelativePath(Project.Root, file).Replace('\\', '/')}: {why}");
        int plugins = UnityPlugins.Copy(Project.Root, Out, Left);
        if (plugins > 0) { sb.Append("  \"plugins\": \"plugins\",\n"); Report.Count("plugin library", plugins); }
        if (scripts) sb.Append("  \"scripts\": \"scripts\",\n");
        int streaming = UnityPlugins.CopyStreamingAssets(Project.Root, Out, Left);
        if (streaming > 0) Report.Count("streaming asset (copied as is)", streaming);
        if (UnityPlugins.Steam(Project.Root, Project.PackageFolder("com.rlabrecque.steamworks.net"), Out, out string steamNote) is { } steam)
        {
            sb.Append("  \"steam\": ").Append(steam).Append(",\n");
            Report.Notes.Add("Steam: the app and depot ids came from BuildPipeline/Steam/steam.config.json" + (steam.Contains("libraries") ? ", and Steam's libraries from the Steamworks.NET package." : "."));
        }
        if (steamNote != null) Report.Notes.Add("Steam: " + steamNote);
        sb.Append("  \"shells\": [\"Level\"]\n}\n");
        File.WriteAllText(Path.Combine(Out, "kettle.project.json"), sb.ToString());
        foreach (var (file, why) in Project.Problems) { Report.Skip("file", $"{file}: {why}"); Log.Warn($"left behind: {file}: {why}"); }
        Report.Notes.Insert(0, $"Converted from `{Project.Root}` ({Project.AssetCount} assets indexed). Made by `kettle convert-unity`; the Unity project is only read.");
        File.WriteAllText(Path.Combine(Out, "convert-report.md"), Report.ToMarkdown($"{name}: conversion report"));
    }

    // ---- components ----

    ComponentData TransformData(Context cx, UnityObject t)
    {
        if (t.ClassId == 224) return RectTransformData(cx, t);
        var c = new ComponentData { Type = "Transform", Id = Id(cx, t.FileId, 0) };
        var b = t.Body;
        var p = Vec3(b["m_LocalPosition"], Vector3.Zero);
        var q = Quat(b["m_LocalRotation"]);
        var s = Vec3(b["m_LocalScale"], Vector3.One);
        if (p != Vector3.Zero) c.Fields.Add(new("localPosition", V(p)));
        if (!q.IsIdentity) { var e = Euler.FromQuaternion(q); c.Fields.Add(new("localRotation", V(e))); }
        if (s != Vector3.One) c.Fields.Add(new("localScale", V(s)));
        Report.Count("Transform");
        return c;
    }

    void Component(Context cx, UnityObject go, UnityObject co, ObjectData o, List<ObjectData> extra)
    {
        var b = co.Body;
        switch (co.ClassId)
        {
            case 33: return;   // MeshFilter: read with its renderer
            case 23: MeshRenderer(cx, go, co, o, extra); return;
            case 108: Light(cx, co, o); return;
            case 20: Camera(cx, co, o); return;
            case 65: case 135: case 136: Collider(cx, co, o); return;
            case 54:
            {
                var c = Add(cx, o, co, "Rigidbody");
                c.Fields.Add(new("mass", Value.Of(b["m_Mass"]?.Float(1) ?? 1)));
                if (b["m_UseGravity"]?.Int(1) == 0) c.Fields.Add(new("useGravity", Value.False));
                if (b["m_IsKinematic"]?.Int() == 1) c.Fields.Add(new("isKinematic", Value.True));
                // damping (Unity 6 names it so; earlier, drag), frozen axes (the same flags), interpolation, sweeping
                if ((b["m_LinearDamping"] ?? b["m_Drag"]) is YNode drag && drag.Float() != 0) c.Fields.Add(new("drag", Value.Of(R(drag.Float()))));
                if ((b["m_AngularDamping"] ?? b["m_AngularDrag"]) is YNode spin) c.Fields.Add(new("angularDrag", Value.Of(R(spin.Float(0.05f)))));
                if (b["m_Constraints"]?.Int() is int frozen and not 0) c.Fields.Add(new("frozen", Value.Of(frozen)));
                if (b["m_Interpolate"]?.Int() is int lerp and not 0) c.Fields.Add(new("interpolation", Value.Of(lerp)));
                if (b["m_CollisionDetection"]?.Int() is int sweep and not 0) c.Fields.Add(new("continuous", Value.True));
                Report.Count("Rigidbody");
                return;
            }
            case 114: Script(cx, co, o); return;
            case 218: Terrain(cx, co, o); return;
            case 154: Report.Count("TerrainCollider (the terrain's own)"); return;
            case 64: MeshCollider(cx, co, o); return;
            case 222: Report.Count("CanvasRenderer (drawn by its graphic)"); return;
            case 223: CanvasData(cx, co, o); return;
            case 225: CanvasGroupData(cx, co, o); return;
            case 82: AudioSourceData(cx, co, o); return;
            case 81: BehaviourData(cx, o, co, "AudioListener"); Report.Count("AudioListener"); return;
            case 120: LineRendererData(cx, co, o); return;
            case 137: SkinnedMeshRendererData(cx, co, o); return;
            default: Report.Skip(co.Type, "no Kettle counterpart yet"); return;
        }
    }

    ComponentData Add(Context cx, ObjectData o, UnityObject co, string type)
    {
        var c = new ComponentData { Type = type, Id = Id(cx, co.FileId, 0) };
        o.Components.Add(c);
        return c;
    }

    static readonly Dictionary<long, string> BuiltInMeshes = new()
    {
        [10202] = "cube", [10206] = "cylinder", [10207] = "sphere", [10208] = "capsule", [10209] = "plane", [10210] = "quad",
    };

    void MeshRenderer(Context cx, UnityObject go, UnityObject renderer, ObjectData o, List<ObjectData> extra)
    {
        UnityObject filter = null;
        bool text = false;
        if (go.Body["m_Component"] is YSeq comps)
            foreach (var c in comps.Items)
                switch (cx.A.Resolve(UnityRef.Of(c["component"])))
                {
                    case { ClassId: 33 } f: filter = f; break;
                    case { ClassId: 114 } m when PackageClass(m.Body) == "TMPro.TextMeshPro": text = true; break;
                }
        if (text)
        {
            // TextMesh Pro's world text draws through its object's renderer, which scripts switch on and off
            var tr = new ComponentData { Type = "MeshRenderer", Id = Id(cx, renderer.FileId, 0) };
            if (renderer.Body["m_Enabled"]?.Int(1) == 0) tr.Fields.Add(new(LiveScene.EnabledKey, Value.False));
            o.Components.Add(tr);
            Report.Count("MeshRenderer (TextMesh Pro's)");
            return;
        }
        if (renderer.Body["m_Enabled"]?.Int(1) == 0) { Report.Skip("MeshRenderer", "switched off"); return; }
        var meshRef = UnityRef.Of(filter?.Body["m_Mesh"]);
        if (meshRef.IsNone) { Report.Skip("MeshRenderer", "no mesh"); return; }
        var mats = new List<UnityRef>();
        if (renderer.Body["m_Materials"] is YSeq ms) foreach (var m in ms.Items) mats.Add(UnityRef.Of(m));
        bool shadows = renderer.Body["m_CastShadows"]?.Int(1) != 0;

        if (meshRef.BuiltIn)
        {
            if (!BuiltInMeshes.TryGetValue(meshRef.FileId, out var shape)) { Report.Skip("MeshRenderer", $"built-in mesh {meshRef.FileId}"); return; }
            var mat = mats.Count > 0 ? Project.Resolve(mats[0], cx.A.File) : null;
            var col = UnityMaterial.SrgbColor(mat);
            var target = o;
            if (shape is "plane" or "quad")
            {
                // Kettle's plane is 1×1 facing up; Unity's plane is 10×10, its quad 1×1 facing -Z
                target = new ObjectData { Id = Id(cx, renderer.FileId, 1), Name = o.Name + " (" + shape + ")", Parent = o.Id };
                var t = new ComponentData { Type = "Transform", Id = Id(cx, renderer.FileId, 2) };
                if (shape == "plane") t.Fields.Add(new("localScale", V(new Vector3(10, 1, 10))));
                else t.Fields.Add(new("localRotation", V(new Vector3(-90, 0, 0))));
                target.Components.Add(t);
                extra.Add(target);
            }
            var s = new ComponentData { Type = "Shape", Id = Id(cx, renderer.FileId, 0) };
            s.Fields.Add(new("mesh", Value.Of(shape == "quad" ? "plane" : shape)));
            s.Fields.Add(new("color", Value.Of(Hex(col))));
            if (!shadows) s.Fields.Add(new("castShadows", Value.False));
            // water on a built-in mesh (lakes and ponds): name the material (Kettle's water draws from it)
            if (mat != null && KettleShader(UnityRef.Of(mat.Body["m_Shader"])) == "Kettle/Water" && !mats[0].BuiltIn
                && Project.PathOf(mats[0].Guid) is string wp && AssetReference(wp, mats[0].FileId) is { } wv)
                s.Fields.Add(new("m_Materials", Value.Array(new[] { wv })));
            target.Components.Add(s);
            Report.Count("Shape (Unity built-in mesh)");
            return;
        }

        string model = Model(cx, meshRef, mats);
        if (model == null) return;
        var mc = new ComponentData { Type = "Model", Id = Id(cx, renderer.FileId, 0) };
        mc.Fields.Add(new("model", Value.Of(model)));
        if (!shadows) mc.Fields.Add(new("castShadows", Value.False));
        // Kettle's own shaders (flat lit, foliage, water) draw from their material's settings, which the model's baked
        // colours can't carry: name the materials (the renderer reads them)
        if (mats.Any(r => Project.Resolve(r, cx.A.File) is { } m && KettleShader(UnityRef.Of(m.Body["m_Shader"])) is "Kettle/Flat Lit" or "Kettle/Foliage" or "Kettle/Water"))
            mc.Fields.Add(new("m_Materials", Value.Array(mats.Select(r =>
                (r.IsNone || r.BuiltIn ? null : Project.PathOf(r.Guid)) is string p && AssetReference(p, r.FileId) is { } v ? v : Value.Null))));
        o.Components.Add(mc);
        Report.Count("Model (mesh asset)");
    }

    /// <summary>The mesh with these materials as a .kmodel under models/ (made once per combination): a Unity mesh
    /// asset, or a mesh inside a model file (with its skin, when it has one).</summary>
    string Model(Context cx, UnityRef meshRef, List<UnityRef> mats) => Model(cx, meshRef, mats, out _);

    string Model(Context cx, UnityRef meshRef, List<UnityRef> mats, out bool skinned)
    {
        skinned = false;
        string key = $"{meshRef.Guid}:{meshRef.FileId}|" + string.Join(",", mats.Select(m => $"{m.Guid}:{m.FileId}"));
        if (models.TryGetValue(key, out var known)) { skinned = known != null && skinnedModels.Contains(known); return known; }
        models[key] = null;
        var mesh = ReadMesh(cx, meshRef, "MeshRenderer");
        if (mesh == null) return null;
        skins.TryGetValue($"{meshRef.Guid}:{meshRef.FileId}", out var skin);

        var data = new ModelData { Name = mesh.Mesh.Name };
        var textures = new UnityMaterial.Textures();
        int subs = Math.Max(1, mesh.Mesh.SubMeshes.Count);
        for (int s = 0; s < subs; s++)
        {
            var matObj = s < mats.Count ? Project.Resolve(mats[s], cx.A.File) : mats.Count > 0 ? Project.Resolve(mats[^1], cx.A.File) : null;
            data.Materials.Add(UnityMaterial.Read(matObj, Project, textures, mesh.SubMeshColor[Math.Min(s, mesh.SubMeshColor.Length - 1)], why => Report.Skip("texture", why)));
        }
        data.Textures.AddRange(textures.List);
        data.Meshes.Add(mesh.Mesh);
        if (skin != null) data.Skins.Add(skin);
        data.Nodes.Add(new ModelNode { Name = mesh.Mesh.Name, Parent = -1, Local = Matrix4x4.Identity, Mesh = 0, Skin = skin != null ? 0 : -1 });
        string file = $"models/{Safe(mesh.Mesh.Name)}-{Hash(key):x16}"[..^8] + ".kmodel";
        Directory.CreateDirectory(Path.Combine(Out, "models"));
        File.WriteAllBytes(Path.Combine(Out, file), ModelFormat.Write(data));
        Report.Count("model written");
        models[key] = file;
        if (skin != null) { skinnedModels.Add(file); skinned = true; }
        return file;
    }

    /// <summary>Where a model file's clips are written: animations/ and its path under Assets, as a .kmodel.</summary>
    public static string ClipsPath(string unityPath)
    {
        string p = unityPath.Replace('\\', '/');
        if (p.StartsWith("Assets/", StringComparison.Ordinal)) p = p["Assets/".Length..];
        return "animations/" + p + ".kmodel";
    }

    /// <summary>Every model file's clips, cut as its meta says, written as a .kmodel of the nodes they move and their
    /// keys (<see cref="ClipsPath"/>), for the Animation module to play.</summary>
    void ConvertModelClips()
    {
        foreach (var (guid, path) in Project.Assets.OrderBy(kv => kv.Value, StringComparer.Ordinal))
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !UnityFbx.Handles(path)) continue;
            string full = Project.FullPath(path);
            if (!UnityFbx.MayAnimate(full)) continue;
            Attempt("animation clips", path, () =>
            {
                var fbx = Project.Loaded(guid)?.Native ?? UnityFbx.Read(Project, path, guid, out _, withMeshes: false);
                if (fbx == null || fbx.Clips.Count == 0) return;
                var data = new ModelData { Name = Path.GetFileNameWithoutExtension(path) };
                data.Nodes.AddRange(fbx.ClipNodes);
                foreach (var c in fbx.Clips)
                {
                    data.Animations.Add(c.Data);
                    for (int e = 0; e < c.Events; e++) Report.Skip("animation event", "clip events aren't brought over yet");
                }
                string target = Path.Combine(Out, ClipsPath(path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, ModelFormat.Write(data));
                Report.Count("animation clip", fbx.Clips.Count);
            });
        }
    }

    /// <summary>A mesh asset, or a mesh inside a model file (its skin kept in <see cref="skins"/>), read once.</summary>
    UnityMesh.Result ReadMesh(Context cx, UnityRef meshRef, string what)
    {
        string meshKey = $"{meshRef.Guid}:{meshRef.FileId}";
        if (meshes.TryGetValue(meshKey, out var mesh)) return mesh;
        string meshPath = Project.PathOf(meshRef.Guid);
        var meshFile = meshRef.Local ? cx.A.File : Project.File(meshRef.Guid);
        if (meshFile == null)
        {
            string ext = Path.GetExtension(meshPath ?? "").ToLowerInvariant();
            Report.Skip(what, ext is ".glb" or ".gltf" or ".blend" ? $"mesh inside a {ext} model file isn't picked out yet"
                : UnityFbx.Handles(meshPath ?? "") ? $"{meshPath} couldn't be read" : "mesh asset isn't text");
            return null;
        }
        if (meshFile.Native is UnityFbx fbx)
        {
            var part = fbx.Mesh(meshRef.FileId);
            if (part == null) { Report.Skip(what, $"mesh {meshRef.FileId} not found in {meshPath}"); return null; }
            mesh = part.Mesh;
            skins[meshKey] = part.Skin;
            Report.Count("mesh read from a model file");
        }
        else
        {
            var meshObj = meshFile.Get(meshRef.FileId);
            if (meshObj == null || meshObj.ClassId != 43) { Report.Skip(what, "mesh not found in its asset"); return null; }
            mesh = UnityMesh.Read(meshObj, out var problem);
            if (mesh == null) Report.Skip("Mesh", problem);
            else Report.Count("mesh read");
        }
        meshes[meshKey] = mesh;
        return mesh;
    }

    readonly Dictionary<string, SkinData> skins = new(StringComparer.Ordinal);
    readonly HashSet<string> skinnedModels = new(StringComparer.Ordinal);

    /// <summary>Unity's SkinnedMeshRenderer: its mesh (with the skin from its model file) as a .kmodel, drawn by
    /// Kettle's SkinnedMeshRenderer with the bones found by name under its root bone.</summary>
    void SkinnedMeshRendererData(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        if (b["m_Enabled"]?.Int(1) == 0) { Report.Skip("SkinnedMeshRenderer", "switched off"); return; }
        var meshRef = UnityRef.Of(b["m_Mesh"]);
        if (meshRef.IsNone) { Report.Skip("SkinnedMeshRenderer", "no mesh"); return; }
        if (meshRef.BuiltIn) { Report.Skip("SkinnedMeshRenderer", "a built-in mesh"); return; }
        var mats = new List<UnityRef>();
        if (b["m_Materials"] is YSeq ms) foreach (var m in ms.Items) mats.Add(UnityRef.Of(m));
        string model = Model(cx, meshRef, mats, out bool skinned);
        if (model == null) return;
        bool shadows = b["m_CastShadows"]?.Int(1) != 0;
        if (!skinned)
        {
            // no bones in its mesh (a mesh asset's skin isn't read): drawn still, where it stands
            var mc = Add(cx, o, co, "Model");
            mc.Fields.Add(new("model", Value.Of(model)));
            if (!shadows) mc.Fields.Add(new("castShadows", Value.False));
            Report.Count("SkinnedMeshRenderer drawn as a still model (no skin in its mesh)");
            return;
        }
        var c = Add(cx, o, co, "SkinnedMeshRenderer");
        c.Fields.Add(new("model", Value.Of(model)));
        if (FieldValue(cx, b["m_RootBone"]) is { IsNull: false } root) c.Fields.Add(new("rootBone", root));
        if (!shadows) c.Fields.Add(new("castShadows", Value.False));
        Report.Count("SkinnedMeshRenderer");
    }

    /// <summary>A Unity terrain as a Kettle terrain: its heightmap written beside a .terrain.json as a 16-bit raw base.</summary>
    void Terrain(Context cx, UnityObject co, ObjectData o)
    {
        var dataRef = UnityRef.Of(co.Body["m_TerrainData"]);
        var td = Project.Resolve(dataRef, cx.A.File);
        var hm = td?.Body["m_Heightmap"];
        if (hm?["m_Heights"] is not YBlob heights || heights.ElementSize != 2)
        {
            Report.Skip("Terrain", td == null ? "its terrain data isn't readable" : "no heightmap in its terrain data");
            return;
        }
        int res = hm["m_Resolution"].Int();
        var scale = Vec3(hm["m_Scale"], Vector3.One);
        if (res < 2 || heights.Count < res * res) { Report.Skip("Terrain", "heightmap size doesn't match its resolution"); return; }
        int step = 1;
        while ((res - 1) / step + 1 > MaxTerrainResolution && (res - 1) % (step * 2) == 0) step *= 2;
        int outRes = (res - 1) / step + 1;
        var raw = new byte[outRes * outRes * 2];
        for (int z = 0; z < outRes; z++)
            for (int x = 0; x < outRes; x++)
            {
                // Unity keeps heights as 0…32766 for 0…the terrain's height; Kettle's raw base runs 0…65535
                int i = (z * step) * res + x * step;
                int h = BitConverter.ToInt16(heights.Bytes, i * 2);
                int v = Math.Clamp((int)MathF.Round(h / 32766f * 65535f), 0, 65535);
                raw[(z * outRes + x) * 2] = (byte)v; raw[(z * outRes + x) * 2 + 1] = (byte)(v >> 8);
            }
        string name = Safe(td.Body["m_Name"]?.Text ?? "terrain");
        Directory.CreateDirectory(Path.Combine(Out, "terrains"));
        File.WriteAllBytes(Path.Combine(Out, "terrains", name + ".r16"), raw);
        var data = new Kettle.Terrain.TerrainData
        {
            Resolution = outRes,
            Size = new Vector3(scale.X * (res - 1), scale.Y, scale.Z * (res - 1)),
            BaseFile = name + ".r16",
        };
        // its terrain layers (in m_SplatDatabase): each one's picture, tiled every tileSize metres (Bards' one: the world map's picture)
        if ((td.Body["m_SplatDatabase"]?["m_TerrainLayers"] ?? td.Body["m_TerrainLayers"]) is YSeq terrainLayers)
            foreach (var item in terrainLayers.Items)
            {
                if (Project.Resolve(UnityRef.Of(item), cx.A.File) is not { } layer) { Report.Skip("terrain layer", "its asset isn't readable"); continue; }
                var lb = layer.Body;
                var tex = UnityRef.Of(lb["m_DiffuseTexture"]);
                string texPath = tex.IsNone || tex.BuiltIn ? null : Project.PathOf(tex.Guid);
                Vector2 Pair(string key, Vector2 fallback) => lb[key] is { } v ? new(v["x"]?.Float(fallback.X) ?? fallback.X, v["y"]?.Float(fallback.Y) ?? fallback.Y) : fallback;
                data.Paint.Add(new Kettle.Terrain.TerrainPaint
                {
                    Name = lb["m_Name"]?.Text,
                    Diffuse = texPath != null && IsPicture(texPath) ? Picture(texPath) : null,
                    TileSize = Pair("m_TileSize", new(15, 15)),
                    TileOffset = Pair("m_TileOffset", Vector2.Zero),
                });
                Report.Count("terrain layer");
            }
        data.Save(Path.Combine(Out, "terrains", name + ".terrain.json"));
        var c = Add(cx, o, co, "Terrain");
        c.Fields.Add(new("data", Value.Of($"terrains/{name}.terrain.json")));
        Report.Count("Terrain");
        if (step > 1) Report.Notes.Add($"Terrain {name}: {res}² samples thinned to {outRes}² (every {step}th) for now.");
    }

    void Light(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        if (b["m_Enabled"]?.Int(1) == 0) { Report.Skip("Light", "switched off"); return; }
        int type = b["m_Type"]?.Int(2) ?? 2;
        if (type is not (0 or 1 or 2)) { Report.Skip("Light", "area lights aren't real-time"); return; }
        var c = Add(cx, o, co, "Light");
        c.Fields.Add(new("kind", Value.Of(type switch { 0 => "spot", 1 => "directional", _ => "point" })));
        c.Fields.Add(new("color", Value.Of(Hex(Col(b["m_Color"])))));
        c.Fields.Add(new("intensity", Value.Of(b["m_Intensity"]?.Float(1) ?? 1)));
        if (type != 1) c.Fields.Add(new("range", Value.Of(b["m_Range"]?.Float(10) ?? 10)));
        if (type == 0)
        {
            c.Fields.Add(new("spotAngle", Value.Of(b["m_SpotAngle"]?.Float(30) ?? 30)));
            if (b["m_InnerSpotAngle"] != null) c.Fields.Add(new("innerSpotAngle", Value.Of(b["m_InnerSpotAngle"].Float(21.8f))));
        }
        if (type == 1)
        {
            var sh = b["m_Shadows"];
            if (sh?["m_Type"]?.Int() == 0) c.Fields.Add(new("shadows", Value.False));
            else c.Fields.Add(new("shadowStrength", Value.Of(sh?["m_Strength"]?.Float(1) ?? 1)));
        }
        Report.Count("Light");
    }

    void Camera(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        var c = Add(cx, o, co, "Camera");
        c.Fields.Add(new("fov", Value.Of(b["field of view"]?.Float(60) ?? b["m_FieldOfView"]?.Float(60) ?? 60)));
        c.Fields.Add(new("near", Value.Of(b["near clip plane"]?.Float(0.3f) ?? 0.3f)));
        c.Fields.Add(new("far", Value.Of(b["far clip plane"]?.Float(1000) ?? 1000)));
        c.Fields.Add(new("background", Value.Of(Hex(Col(b["m_BackGroundColor"])))));
        c.Fields.Add(new("depth", Value.Of(b["m_Depth"]?.Float() ?? 0)));
        // which layers it draws (Bards' Instrument Overlay draws only "Instrument UI"; without this it drew the world
        // a second time) and what it clears first (Unity's 1 skybox, 2 colour, 3 depth, 4 nothing: the overlay's)
        if (b["m_CullingMask"]?["m_Bits"] is YScalar bits && uint.TryParse(bits.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint mask) && mask != uint.MaxValue)
            c.Fields.Add(new("cullingMask", Value.Of(unchecked((int)mask))));
        if ((b["m_ClearFlags"]?.Int(1) ?? 1) is int clear and >= 2 and <= 4)
            c.Fields.Add(new("clearFlags", Value.Of(clear switch { 2 => "SolidColor", 3 => "Depth", _ => "Nothing" })));
        if (b["orthographic"]?.Int() == 1) Report.Skip("Camera", "orthographic (drawn as perspective)");
        Report.Count("Camera");
    }

    void Collider(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        if (b["m_Enabled"]?.Int(1) == 0) { Report.Skip(co.Type, "switched off"); return; }
        var c = Add(cx, o, co, co.ClassId switch { 65 => "BoxCollider", 135 => "SphereCollider", _ => "CapsuleCollider" });
        if (b["m_IsTrigger"]?.Int() == 1) { c.Fields.Add(new("isTrigger", Value.Of(true))); Report.Count("trigger"); }
        var center = Vec3(b["m_Center"], Vector3.Zero);
        switch (co.ClassId)
        {
            case 65:
                c.Fields.Add(new("size", V(Vec3(b["m_Size"], Vector3.One))));
                break;
            case 135:
                float r = b["m_Radius"]?.Float(0.5f) ?? 0.5f;
                c.Fields.Add(new("size", V(new Vector3(2 * r))));
                break;
            default:
                float cr = b["m_Radius"]?.Float(0.5f) ?? 0.5f, h = b["m_Height"]?.Float(2) ?? 2;
                if ((b["m_Direction"]?.Int(1) ?? 1) != 1) Report.Skip("CapsuleCollider", "lying along X or Z (made upright)");
                c.Fields.Add(new("size", V(new Vector3(2 * cr, h, 2 * cr))));
                break;
        }
        if (center != Vector3.Zero) c.Fields.Add(new("center", V(center)));
        Report.Count("Collider");
    }

    /// <summary>A MeshCollider: its mesh written once as a collision mesh file, the collider pointing at it.</summary>
    void MeshCollider(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        if (b["m_Enabled"]?.Int(1) == 0) { Report.Skip("MeshCollider", "switched off"); return; }
        var meshRef = UnityRef.Of(b["m_Mesh"]);
        if (meshRef.IsNone) { Report.Skip("MeshCollider", "no mesh"); return; }
        if (meshRef.BuiltIn) { Report.Skip("MeshCollider", $"built-in mesh {meshRef.FileId}"); return; }
        string path = CollisionMesh(cx, meshRef);
        if (path == null) return;
        var c = Add(cx, o, co, "MeshCollider");
        c.Fields.Add(new("mesh", Value.Of(path)));
        if (b["m_Convex"]?.Int() == 1) c.Fields.Add(new("convex", Value.Of(true)));
        if (b["m_IsTrigger"]?.Int() == 1) { c.Fields.Add(new("isTrigger", Value.Of(true))); Report.Count("trigger"); }
        Report.Count("MeshCollider");
    }

    string CollisionMesh(Context cx, UnityRef meshRef)
    {
        string key = $"{meshRef.Guid}:{meshRef.FileId}";
        if (collisionMeshes.TryGetValue(key, out var known)) return known;
        collisionMeshes[key] = null;
        var mesh = ReadMesh(cx, meshRef, "MeshCollider");
        if (mesh == null) return null;
        var m = mesh.Mesh;
        var data = new Kettle.Physics.CollisionMesh { Positions = new Vector3[m.Vertices.Count], Indices = new int[m.Indices.Count] };
        for (int i = 0; i < data.Positions.Length; i++) data.Positions[i] = m.Vertices[i].Position;
        for (int i = 0; i < data.Indices.Length; i++) data.Indices[i] = (int)m.Indices[i];
        string file = $"collision/{Safe(m.Name)}-{Hash(key):x16}"[..^8] + ".kcol";
        Directory.CreateDirectory(Path.Combine(Out, "collision"));
        File.WriteAllBytes(Path.Combine(Out, file), Kettle.Physics.CollisionMesh.Write(data));
        Report.Count("collision mesh written");
        collisionMeshes[key] = file;
        return file;
    }

    static readonly HashSet<string> UnitySerializedFields = new(StringComparer.Ordinal)
    {
        "m_ObjectHideFlags", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "m_GameObject", "m_Enabled",
        "m_EditorHideFlags", "m_Script", "m_Name", "m_EditorClassIdentifier",
        "ShowTopMostFoldoutHeaderGroup",   // Netcode's NetworkBehaviour: an inspector setting
    };

    void Script(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        var script = UnityRef.Of(b["m_Script"]);
        string path = Project.PathOf(script.Guid);
        if (path == null && PackageScript(cx, co, o)) return;
        if (path == null || !path.EndsWith(".cs", StringComparison.Ordinal))
        {
            Report.Skip("MonoBehaviour", path == null ? "script not in the project (a package's or missing)" : $"script in {Path.GetExtension(path)}");
            return;
        }
        string type = Path.GetFileNameWithoutExtension(path);
        var c = BehaviourData(cx, o, co, type);
        c.Fields.AddRange(SavedFields(cx, type, (YMap)b));
        Report.Script(type);
        Report.Count("script kept as data");
    }

    // a serialized field as Kettle data: vectors and colours by shape, references to objects as references, to assets as
    // paths; `holds` is the declared type of the object it holds (or of each element), for its own packed arrays
    Value FieldValue(Context cx, YNode n, int depth = 0, string holds = null)
    {
        if (depth > 12) return Value.Null;
        switch (n)
        {
            case YScalar s:
                if (holds == "string") return Value.Of(s.Value ?? "");   // declared text that reads as a number ("1")
                if (double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && s.Value.Length > 0 && !s.Value.StartsWith('+')) return Value.Number(s.Value);
                return Value.Of(s.Value);
            case YSeq q:
                return Value.Array(q.Items.Select(i => FieldValue(cx, i, depth + 1, holds)).ToArray());
            case YMap m:
                if (m["fileID"] != null && m.Count <= 3)
                {
                    var r = UnityRef.Of(m);
                    if (r.IsNone) return Value.Null;
                    if (r.Local)
                    {
                        if (cx == null) return Value.Null;   // a data asset's own sub-objects: not brought over
                        var target = cx.A.Resolve(r);
                        if (target == null) return Value.Null;
                        long goId = target.ClassId == 1 ? target.FileId : cx.GameObjectOfComponent.GetValueOrDefault(target.FileId);
                        return cx.ObjectOf.TryGetValue(goId, out var id) ? Value.Ref(id, null) : Value.Null;
                    }
                    string p = Project.PathOf(r.Guid);
                    if (p != null && p.EndsWith(".inputactions", StringComparison.OrdinalIgnoreCase) && InputActionOf(p, r.FileId) is { } action)
                        return Value.Of(action);
                    if (p != null && p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    {
                        if (prefabsAsked.Add(p)) prefabsToWrite.Enqueue(p);
                        return Value.Of(PrefabPath(p));
                    }
                    if (p != null && AssetReference(p, r.FileId) is { } asset) return asset;
                    return Value.Of(p == null ? $"unity:{r.Guid}#{r.FileId}" : p);
                }
                if (m.Count is 2 or 3 or 4 && m["x"] != null && m["y"] != null)
                    return Value.Vector(m.Items.Select(kv => (double)kv.Value.Float()).ToArray());
                if (m["m_Bits"] is YScalar bits && (m.Count == 1 || m.Count == 2 && m["serializedVersion"] != null))   // a LayerMask
                    return Value.Of(uint.TryParse(bits.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint mask) ? unchecked((int)mask) : 0);
                if (m.Count == 4 && m["r"] != null && m["a"] != null)
                    return Value.Of(Hex(Col(m)));
                return Value.Object(SavedFields(cx, holds, m, depth + 1));
        }
        return Value.Null;
    }

    // ---- input actions ----

    readonly Dictionary<string, Dictionary<long, string>> inputActions = new(StringComparer.Ordinal);

    /// <summary>An InputActionReference into a .inputactions asset as Kettle saves it ("Input Actions:Player/Move").
    /// Unity's importer makes one reference per action, its file ID the XxHash64 of "Type:MonoBehaviour->" + the
    /// action's id + "0". The asset is copied into the converted project (input/), where the player loads it.</summary>
    string InputActionOf(string assetPath, long fileId)
    {
        if (!inputActions.TryGetValue(assetPath, out var byId))
        {
            byId = new Dictionary<long, string>();
            string asset = Path.GetFileNameWithoutExtension(assetPath);
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Project.FullPath(assetPath)));
                foreach (var map in doc.RootElement.GetProperty("maps").EnumerateArray())
                    foreach (var a in map.GetProperty("actions").EnumerateArray())
                    {
                        string id = a.GetProperty("id").GetString();
                        long fid = unchecked((long)System.IO.Hashing.XxHash64.HashToUInt64(Encoding.UTF8.GetBytes("Type:MonoBehaviour->" + id + "0")));
                        byId[fid] = $"{asset}:{map.GetProperty("name").GetString()}/{a.GetProperty("name").GetString()}";
                    }
                string dst = Path.Combine(Out, "input", Path.GetFileName(assetPath));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                ProjectFiles.Copy(Project.FullPath(assetPath), dst);
                Report.Count("input actions asset");
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
            {
                Report.Skip("InputActionAsset", $"{assetPath} unreadable ({e.Message})");
            }
            inputActions[assetPath] = byId;
        }
        if (byId.TryGetValue(fileId, out var name)) { Report.Count("input action reference"); return name; }
        Report.Skip("InputActionReference", "not an action of its asset");
        return null;
    }

    void RenderSettings(Context cx, UnityObject rs)
    {
        var b = rs.Body;
        if (b["m_Fog"]?.Int() != 1) return;
        var o = new ObjectData { Id = Id(cx, rs.FileId, 0), Name = "Fog (scene settings)" };
        o.Components.Add(new ComponentData { Type = "Transform", Id = Id(cx, rs.FileId, 1) });
        var v = new ComponentData { Type = "Volume", Id = Id(cx, rs.FileId, 2) };
        v.Fields.Add(new("isGlobal", Value.True));
        o.Components.Add(v);
        var f = new ComponentData { Type = "Fog", Id = Id(cx, rs.FileId, 3) };
        int mode = b["m_FogMode"]?.Int(3) ?? 3;
        f.Fields.Add(new("mode", Value.Of(mode switch { 1 => "Linear", 2 => "Exponential", _ => "ExponentialSquared" })));
        f.Fields.Add(new("color", Value.Of(Hex(Col(b["m_FogColor"])))));
        f.Fields.Add(new("start", Value.Of(b["m_LinearFogStart"]?.Float() ?? 0)));
        f.Fields.Add(new("end", Value.Of(b["m_LinearFogEnd"]?.Float(300) ?? 300)));
        f.Fields.Add(new("density", Value.Of(b["m_FogDensity"]?.Float(0.01f) ?? 0.01f)));
        o.Components.Add(f);
        cx.Scene.Insert(o, -1);
        Report.Count("fog (scene settings)");
    }

    // ---- helpers ----

    static Value V(Vector3 v) => Value.Vector(R(v.X), R(v.Y), R(v.Z));
    static double R(float f) => Math.Round(f, 5);
    static Vector3 Vec3(YNode n, Vector3 fallback) => n == null || n["x"] == null ? fallback : new(n["x"].Float(), n["y"].Float(), n["z"].Float());
    static Quaternion Quat(YNode n) => n == null || n["w"] == null ? Quaternion.Identity : Quaternion.Normalize(new(n["x"].Float(), n["y"].Float(), n["z"].Float(), n["w"].Float(1)));
    static Vector4 Col(YNode n) => n == null || n["r"] == null ? Vector4.One : new(n["r"].Float(), n["g"].Float(), n["b"].Float(), n["a"]?.Float(1) ?? 1);
    static string Hex(Vector4 c)
    {
        static int B(float f) => (int)MathF.Round(Math.Clamp(f, 0, 1) * 255);
        return c.W >= 0.999f ? $"#{B(c.X):X2}{B(c.Y):X2}{B(c.Z):X2}" : $"#{B(c.X):X2}{B(c.Y):X2}{B(c.Z):X2}{B(c.W):X2}";
    }
    static string Safe(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name) sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '-');
        return sb.Length == 0 ? "mesh" : sb.ToString();
    }

    /// <summary>The same Unity object always gets the same Kettle ID, so converting again changes only what changed.</summary>
    static ObjectId Id(Context cx, long fileId, int salt)
    {
        ulong v = Mix(cx.Seed ^ Mix((ulong)fileId + (ulong)salt * 0x9E3779B97F4A7C15UL));
        return new ObjectId(v == 0 ? 1 : v);
    }
    static ulong Mix(ulong z)
    {
        z += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
    static ulong Hash(string s)
    {
        ulong h = 1469598103934665603UL;
        foreach (char ch in s) { h ^= ch; h *= 1099511628211UL; }
        return Mix(h);
    }
}
