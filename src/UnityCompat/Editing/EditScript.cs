using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Kettle.Compat.Loading;
using UnityEngine;
using Kettle.World;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>Runs editor commands from a JSON script at given frames (`--edit-script file.json`), for tests and for
    /// checking live editing headless:
    /// { "commands": [ { "f": 120, "do": "set", "asset": "Assets/…/Player Movement.asset", "field": "jumpHeight", "value": "3" },
    ///                 { "f": 121, "do": "save" }, { "f": 122, "do": "undo" }, { "f": 123, "do": "log", "asset": …, "field": … },
    ///                 { "f": 130, "do": "track", "component": "PlayerController" }, { "f": 200, "do": "report" } ] }
    /// "track" follows the height of the first object with that component (or the GameObject named by "object");
    /// "report" logs the highest and lowest height since then.</summary>
    public static class EditScript
    {
        sealed class Command { public int F; public string Do, Asset, Field, Value, Component, Object, Method; public string[] Args; public JsonElement Raw; }
        /// <summary>Commands this file doesn't know go here first (the in-game editor adds "editor" commands); true = handled.</summary>
        public static Func<string, JsonElement, bool> Extension;
        static readonly List<Command> commands = new List<Command>();
        static int next;
        static Transform tracked;
        static float minY, maxY;

        public static void Start(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var c in doc.RootElement.GetProperty("commands").EnumerateArray())
                {
                    string S(string k) => c.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;
                    commands.Add(new Command
                    {
                        F = c.GetProperty("f").GetInt32(), Do = S("do"), Asset = S("asset"), Field = S("field"), Value = S("value"),
                        Component = S("component"), Object = S("object"), Method = S("method"), Raw = c.Clone(),
                        Args = c.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array ? Array.ConvertAll(ToArray(a), x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText()) : Array.Empty<string>(),
                    });
                }
                commands.Sort((a, b) => a.F.CompareTo(b.F));
                PlayerLoop.EarlyUpdate += Tick;
                Log.Info($"edit script: {commands.Count} commands from {path}");
            }
            catch (Exception e) { Log.Exception(e, "edit script " + path); }
        }

        static JsonElement[] ToArray(JsonElement a) { var l = new List<JsonElement>(); foreach (var x in a.EnumerateArray()) l.Add(x); return l.ToArray(); }

        static void Tick()
        {
            if (tracked != null)
            {
                float y = tracked.position.y;
                if (y > maxY) maxY = y;
                if (y < minY) minY = y;
            }
            while (next < commands.Count && commands[next].F <= Time.frameCount) Run(commands[next++]);
        }

        static void Run(Command c)
        {
            using var who = EditCommands.As(c.Raw.TryGetProperty("who", out var wv) ? wv.GetString() : "script");
            try
            {
                switch (c.Do)
                {
                    // M12: a command line (any client: an agent, a script), the jobs folder
                    case "run": Commands.Run(c.Raw.GetProperty("line").GetString(), EditCommands.Who); break;
                    case "write":
                    {
                        // tests only, as if from outside: a file into the agents' inbox ("to": "inbox"), or an asset's copy
                        // in the edit layer with one field's line changed ("asset", "field", "value") for the file watcher
                        if (c.Raw.TryGetProperty("to", out var to) && to.GetString() == "inbox")
                        {
                            var dir = Commands.InboxFolder;
                            if (dir == null) { Log.Warn("edit script: no inbox (--inbox)"); return; }
                            var name = c.Raw.GetProperty("name").GetString();
                            File.WriteAllText(Path.Combine(dir, Path.GetFileName(name) + ".part"), c.Raw.GetProperty("text").GetString());
                            File.Move(Path.Combine(dir, Path.GetFileName(name) + ".part"), Path.Combine(dir, Path.GetFileName(name)), true);
                            Log.Info($"edit script: wrote {name} into the inbox");
                        }
                        else if (c.Asset != null)
                        {
                            var db = AssetLoader.Db;
                            if (db?.EditRoot == null || !db.TryGetGuid(c.Asset, out var guid)) { Log.Warn("edit script: write needs an edit layer and an asset"); return; }
                            var text = File.ReadAllText(db.GetFullPath(guid));
                            text = System.Text.RegularExpressions.Regex.Replace(text, @"(?m)^(\s*" + System.Text.RegularExpressions.Regex.Escape(c.Field) + @":).*$", "$1 " + c.Value);
                            var dest = Path.Combine(db.EditRoot, c.Asset);
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));
                            File.WriteAllText(dest, text);
                            Log.Info($"edit script: wrote {c.Asset} ({c.Field}: {c.Value}) into the edit layer, as from outside");
                        }
                        break;
                    }
                    case "jobs": Jobs.Use(c.Raw.GetProperty("folder").GetString()); Log.Info($"edit script: jobs from {Jobs.Folder}: {Jobs.List.Count}"); break;
                    case "static":
                    {
                        // tests only: a game type's static field, in memory (e.g. Bards' debug mode without its PlayerPrefs)
                        var tn = c.Raw.TryGetProperty("type", out var tv) ? tv.GetString() : null;
                        var type = tn != null ? TypeCache.FindType(tn) : null;
                        var f = type?.GetField(c.Field ?? "", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                        if (f == null) { Log.Warn($"edit script: no static {tn}.{c.Field}"); return; }
                        f.SetValue(null, Convert.ChangeType(c.Value, f.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                        Log.Info($"edit script: {tn}.{c.Field} = {f.GetValue(null)}");
                        break;
                    }
                    case "set":
                    {
                        var o = Target(c);
                        if (o == null) { Log.Warn($"edit script: no {c.Asset ?? c.Object} {c.Component}"); return; }
                        if (EditCommands.Set(o, c.Field, c.Value)) Log.Info($"edit script: {o.name}.{c.Field} = {EditCommands.Get(o, c.Field)}");
                        break;
                    }
                    case "create":
                    {
                        // {"do":"create","parent":"Path/To/Parent","name":"Lamp","at":"x,y,z"} (no parent: a scene root)
                        var parentPath = c.Raw.TryGetProperty("parent", out var pv) ? pv.GetString() : null;
                        var parent = parentPath != null ? GameObject.Find(parentPath)?.transform : null;
                        if (parentPath != null && parent == null) { Log.Warn($"edit script: no {parentPath}"); return; }
                        var go = Structure.CreateEmpty(parent, c.Raw.TryGetProperty("name", out var nv) ? nv.GetString() : "GameObject");
                        if (go != null && c.Raw.TryGetProperty("at", out var av) && EditCommands.TryParse(av.GetString(), typeof(Vector3), out var at)) go.transform.position = (Vector3)at;
                        Log.Info($"edit script: created {(go != null ? go.name : "(refused)")}");
                        break;
                    }
                    case "duplicate":
                    case "delete":
                    {
                        var go = c.Object != null ? GameObject.Find(c.Object) : null;
                        if (go == null) { Log.Warn($"edit script: no {c.Object}"); return; }
                        if (c.Do == "delete") Log.Info($"edit script: delete {c.Object}: {(Structure.Delete(go) ? "done" : "refused")}");
                        else { var d = Structure.Duplicate(go); Log.Info($"edit script: duplicated {c.Object} as {(d != null ? d.name : "(refused)")}"); }
                        break;
                    }
                    case "add-component":
                    case "remove-component":
                    {
                        var go = c.Object != null ? GameObject.Find(c.Object) : null;
                        if (go == null) { Log.Warn($"edit script: no {c.Object}"); return; }
                        string tn = c.Raw.TryGetProperty("type", out var tv) ? tv.GetString() : c.Component;
                        if (c.Do == "add-component")
                        {
                            var type = TypeCache.FindType(tn) ?? typeof(Object).Assembly.GetType("UnityEngine." + tn);
                            if (type == null) { Log.Warn($"edit script: no component type {tn}"); return; }
                            Log.Info($"edit script: add {tn} to {go.name}: {(Structure.AddComponent(go, type) != null ? "done" : "refused")}");
                        }
                        else
                        {
                            var comp = Array.Find(go.GetComponents<Component>(), x => x != null && x.GetType().Name == tn);
                            Log.Info($"edit script: remove {tn} from {go.name}: {(comp != null && Structure.RemoveComponent(comp) ? "done" : "refused")}");
                        }
                        break;
                    }
                    case "list-add":
                    case "list-remove":
                    {
                        // {"do":"list-add","asset":...,"field":"growsOn","index":3} (index defaults to the end / the last item)
                        var o = Target(c);
                        if (o == null) { Log.Warn($"edit script: no {c.Asset ?? c.Object} {c.Component}"); return; }
                        int count = EditCommands.Get(o, c.Field) is System.Collections.IList l ? l.Count : 0;
                        int index = c.Raw.TryGetProperty("index", out var iv) ? iv.GetInt32() : c.Do == "list-add" ? count : count - 1;
                        bool ok = c.Do == "list-add" ? EditCommands.ListInsert(o, c.Field, index) : EditCommands.ListRemove(o, c.Field, index);
                        int now = EditCommands.Get(o, c.Field) is System.Collections.IList l2 ? l2.Count : 0;
                        Log.Info($"edit script: {c.Do} {o.name}.{c.Field}[{index}]: {(ok ? "done" : "failed")}, {count} -> {now} items");
                        break;
                    }
                    case "set-ref":
                    {
                        // {"do":"set-ref", ..., "field":"shape", "ref":"Assets/....asset" | "scene:Object/Path[:Component]" | "none"}
                        var o = Target(c);
                        if (o == null) { Log.Warn($"edit script: no {c.Asset ?? c.Object} {c.Component}"); return; }
                        var type = EditCommands.TypeOf(o, c.Field);
                        string r = c.Raw.TryGetProperty("ref", out var rv) ? rv.GetString() : "none";
                        Object value = null;
                        if (r.StartsWith("scene:", StringComparison.Ordinal))
                        {
                            var parts = r.Substring(6).Split(':');
                            var go = GameObject.Find(parts[0]);
                            value = go == null ? null : parts.Length > 1 ? (Object)Array.Find(go.GetComponents<Component>(), x => x.GetType().Name == parts[1]) : go;
                        }
                        else if (r != "none") value = AssetLoader.LoadMain(r, type ?? typeof(Object));
                        if (r != "none" && !value) { Log.Warn($"edit script: no object {r}"); return; }
                        if (value && type != null && !type.IsInstanceOfType(value)) { Log.Warn($"edit script: {r} isn't a {type.Name}"); return; }
                        EditCommands.Set(o, c.Field, value);
                        var now = EditCommands.Get(o, c.Field) as Object;
                        Log.Info($"edit script: {o.name}.{c.Field} = {(now ? now.name : "None")}");
                        break;
                    }
                    case "edit-layer-file":
                    {
                        // tests of live reload: {"asset":A, "from":B} copies B's file as A's edit-layer copy;
                        // {"asset":A, "find":x, "with":y} writes A's text with x replaced
                        var db = AssetLoader.Db;
                        if (db?.EditRoot == null || !db.TryGetGuid(c.Asset ?? "", out var ag)) { Log.Warn("edit script: no edit layer or asset " + c.Asset); return; }
                        var target = System.IO.Path.Combine(db.EditRoot, c.Asset);
                        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                        if (c.Raw.TryGetProperty("from", out var fv) && db.TryGetGuid(fv.GetString(), out var fg))
                            System.IO.File.Copy(db.GetFullPath(fg), target, true);
                        else
                        {
                            var text = System.IO.File.ReadAllText(db.GetFullPath(ag));
                            string find = c.Raw.GetProperty("find").GetString(), with = c.Raw.GetProperty("with").GetString();
                            if (!text.Contains(find)) { Log.Warn($"edit script: '{find}' isn't in {c.Asset}"); return; }
                            System.IO.File.WriteAllText(target, text.Replace(find, with));
                        }
                        Log.Info($"edit script: wrote {target}");
                        break;
                    }
                    case "log":
                    {
                        var o = Target(c);
                        Log.Info($"edit script: frame {Time.frameCount}: {o?.name}.{c.Field} is {(o != null ? EditCommands.Get(o, c.Field) : null)}");
                        break;
                    }
                    case "save": { var w = EditCommands.SaveAll(); Log.Info($"edit script: saved {w.Count} file(s)"); break; }
                    case "undo": Log.Info($"edit script: undo {(EditCommands.Undo() ? "done" : "(nothing)")}"); break;
                    case "redo": Log.Info($"edit script: redo {(EditCommands.Redo() ? "done" : "(nothing)")}"); break;
                    case "track":
                        tracked = Find(c);
                        if (tracked != null) { minY = maxY = tracked.position.y; Log.Info($"edit script: tracking '{tracked.name}' from {tracked.position}"); }
                        else Log.Warn("edit script: nothing to track");
                        break;
                    case "report":
                        if (tracked != null) Log.Info($"edit script: frame {Time.frameCount}: '{tracked.name}' rose {maxY - minY:0.000} m (y {minY:0.000} .. {maxY:0.000}), now at {tracked.position}");
                        if (tracked != null) minY = maxY = tracked.position.y;
                        break;
                    case "call": Call(c); break;
                    case "import": Import(c); break;
                    case "sculpt": Sculpt(c); break;
                    case "terrain-layer": TerrainLayer(c); break;
                    case "terrain-overlay":
                    {
                        var m = TerrainOverlayMode.Off;
                        var spec = c.Raw.TryGetProperty("mode", out var mv) ? mv.GetString() ?? "" : "";
                        foreach (var part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            if (Enum.TryParse<TerrainOverlayMode>(part, true, out var one)) m |= one;
                        if (c.Raw.TryGetProperty("contour", out var cs)) TerrainOverlay.ContourStep = cs.GetSingle();
                        if (c.Raw.TryGetProperty("at", out var at) && at.GetArrayLength() >= 3)
                            TerrainOverlay.Focus = new Vector3(at[0].GetSingle(), at[1].GetSingle(), at[2].GetSingle());
                        TerrainOverlay.Mode = m;
                        Log.Info($"edit script: frame {c.F}: terrain overlay {m}");
                        break;
                    }
                    default: if (Extension == null || !Extension(c.Do, c.Raw)) Log.Warn($"edit script: unknown command '{c.Do}'"); break;
                }
            }
            catch (Exception e) { Log.Exception(e, "edit script " + c.Do); }
        }

        // "call": a public method of the first script of type `component`, with simple arguments (tests: play a note)
        // "import": a glTF/glb model (path from the working folder) into the scene: "near" an object (its position plus
        // "offset" in its facing frame, "x,y,z"; the model faces back toward it) or "at" a world position; "name" renames
        // the root; "play" starts a clip on its animator; "root-motion": true
        static void Import(Command c)
        {
            string S(string k) => c.Raw.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;
            static Vector3 V(string s) { var p = s.Split(','); return new Vector3(float.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)); }
            string path = S("path");
            if (path == null || !File.Exists(path)) { Log.Warn($"edit script: import: no file '{path}'"); return; }
            var r = Kettle.Compat.Loading.GltfImport.Instantiate(path);
            if (S("name") is string nm) r.Root.name = nm;
            var t = r.Root.transform;
            if (S("near") is string near && GameObject.Find(near) is GameObject anchor)
            {
                var a = anchor.transform;
                var flat = Vector3.ProjectOnPlane(a.forward, Vector3.up).normalized;
                if (flat.sqrMagnitude < 0.5f) flat = Vector3.forward;
                var right = Vector3.Cross(Vector3.up, flat);
                var o = S("offset") is string os ? V(os) : new Vector3(0, 0, 3);
                t.position = a.position + right * o.x + Vector3.up * o.y + flat * o.z;
                t.rotation = Quaternion.LookRotation(-flat, Vector3.up);
            }
            else if (S("at") is string at) t.position = V(at);
            if (S("yaw") is string yw) t.rotation = Quaternion.Euler(0, float.Parse(yw, System.Globalization.CultureInfo.InvariantCulture), 0) * t.rotation;
            var anim = r.Root.GetComponent<Kettle.Compat.Loading.ModelAnimator>();
            if (anim != null && S("root-motion") == "true") anim.SetRootMotion(true);
            if (anim != null && S("play") is string clip) anim.Play(clip);
            Log.Info($"edit script: frame {Time.frameCount}: imported '{r.Root.name}' at {t.position}");
        }

        static void Call(Command c)
        {
            MonoBehaviour target = null;
            foreach (var mb in PlayerLoop.AllScripts) if (mb != null && mb.GetType().Name == c.Component && mb.isActiveAndEnabled) { target = mb; break; }
            if (target == null) { Log.Warn($"edit script: no active {c.Component}"); return; }
            foreach (var mi in target.GetType().GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
            {
                var ps = mi.GetParameters();
                if (mi.Name != c.Method || ps.Length < c.Args.Length) continue;
                bool ok = true;
                for (int i = c.Args.Length; i < ps.Length; i++) ok &= ps[i].HasDefaultValue;
                if (!ok) continue;
                var args = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                    args[i] = i < c.Args.Length ? Arg(c.Args[i], ps[i].ParameterType) : ps[i].DefaultValue;
                var r = mi.Invoke(target, args);
                Log.Info($"edit script: frame {Time.frameCount}: {c.Component}.{c.Method}({string.Join(", ", c.Args)}){(r != null ? " = " + r : "")} on '{target.name}'");
                return;
            }
            Log.Warn($"edit script: no {c.Component}.{c.Method} taking {c.Args.Length} argument(s)");
        }

        // "sculpt": a brush stroke along "path" ([[x, z], ...], world metres; relative to the tracked/"component" object
        // with "relative": true), straight down onto the terrain; "tool", "radius", "strength", "hardness", "layer",
        // "repeat" (the path drawn that many times as one stroke); "step" (terrace), "scale" (roughen), "source" ([x, z], clone)
        static void Sculpt(Command c)
        {
            var te = TerrainEdits.Instance;
            if (te == null) { Log.Warn("edit script: terrain edits are off"); return; }
            var r = c.Raw;
            float F(string k, float d) => r.TryGetProperty(k, out var v) ? v.GetSingle() : d;
            var b = te.Brush;
            if (r.TryGetProperty("tool", out var tool)) b.Tool = Enum.Parse<TerrainTool>(tool.GetString(), true);
            b.Radius = F("radius", b.Radius); b.Strength = F("strength", b.Strength); b.Hardness = F("hardness", b.Hardness);
            b.LayerIndex = (int)F("layer", b.LayerIndex);
            if (r.TryGetProperty("paint", out var pn))
            {
                var name = pn.GetString();
                foreach (var e in TerrainEdits.Palette) if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) { b.Color = e.Hex; b.ColorName = e.Name; }
            }
            if (r.TryGetProperty("color", out var col)) { b.Color = col.GetString(); b.ColorName = null; }
            if (r.TryGetProperty("kind", out var kd)) b.Kind = kd.GetString() ?? "";
            else if (b.Tool == TerrainTool.Erase) b.Kind = "";   // an erase that names no kind takes everything
            b.Density = F("density", b.Density);
            b.TerraceStep = F("step", b.TerraceStep); b.RoughScale = F("scale", b.RoughScale);
            Vector3 origin = default;
            if (r.TryGetProperty("relative", out var rel) && rel.GetBoolean())
            {
                var t = c.Component != null || c.Object != null ? Find(c) : tracked;
                if (t == null) { Log.Warn("edit script: sculpt relative to nothing"); return; }
                origin = t.position;
            }
            var pts = new List<Vector3>();
            foreach (var p in r.GetProperty("path").EnumerateArray())
            {
                var a = ToArray(p);
                pts.Add(new Vector3(origin.x + a[0].GetSingle(), 0, origin.z + a[1].GetSingle()));
            }
            if (!r.TryGetProperty("plane", out var planeE)) b.PlanePoints.Clear();
            else
            {
                // three points [x, z] (relative like the path) on the ground: flatten to the plane through them
                b.PlanePoints.Clear();
                foreach (var p in planeE.EnumerateArray())
                {
                    var a = ToArray(p);
                    float px = origin.x + a[0].GetSingle(), pz = origin.z + a[1].GetSingle();
                    if (TerrainBrush.Hit(new Ray(new Vector3(px, 5000f, pz), Vector3.down), out _, out var ph, 10000f)) b.PlanePoints.Add(ph);
                }
            }
            if (r.TryGetProperty("source", out var srcE)) { var a = ToArray(srcE); b.CloneSource = new Vector3(origin.x + a[0].GetSingle(), 0, origin.z + a[1].GetSingle()); }
            int repeat = Math.Max(1, (int)F("repeat", 1));
            bool started = false; Terrain terrain = null;
            for (int k = 0; k < repeat; k++)
                for (int i = 0; i < pts.Count; i++)
                {
                    var ray = new Ray(new Vector3(pts[i].x, 5000f, pts[i].z), Vector3.down);
                    if (!TerrainBrush.Hit(ray, out var t, out var hit, 10000f)) continue;
                    if (!started) { b.Begin(t, hit); started = true; terrain = t; }
                    else b.Move(t, hit);
                }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            b.End();
            if (!started) { Log.Warn("edit script: sculpt path missed every terrain"); return; }
            Log.Info($"edit script: frame {Time.frameCount}: {b.Tool} stroke on '{terrain.name}' ({te.Brush.Active?.StrokeCount} strokes on it now)");
        }

        // "terrain-layer": "layer" index, "visible" / "opacity" / "add" (a name)
        static void TerrainLayer(Command c)
        {
            var te = TerrainEdits.Instance;
            var t = Terrain.activeTerrain;
            if (te == null || t == null) { Log.Warn("edit script: no terrain to edit"); return; }
            var s = te.For(t.terrainData);
            var r = c.Raw;
            if (r.TryGetProperty("add", out var add)) { te.AddLayer(s, add.GetString()); Log.Info($"edit script: added terrain layer '{add.GetString()}'"); return; }
            int i = r.TryGetProperty("layer", out var li) ? li.GetInt32() : 0;
            if (i < 0 || i >= s.Set.Layers.Count) { Log.Warn($"edit script: no terrain layer {i}"); return; }
            var l = s.Set.Layers[i];
            if (r.TryGetProperty("visible", out var vis)) te.SetLayerVisible(s, l, vis.GetBoolean());
            if (r.TryGetProperty("opacity", out var op)) te.SetLayerOpacity(s, l, l.Opacity, op.GetSingle());
            Log.Info($"edit script: terrain layer '{l.Name}' visible {l.Visible}, opacity {l.Opacity}");
        }

        // an "Assets/…" argument for an Object parameter loads that asset; enums by name; the rest by Convert
        static object Arg(string text, Type type)
        {
            // "*": the first active scene component of that type (e.g. the local player's PlayerInteractor)
            if (text == "*" && typeof(MonoBehaviour).IsAssignableFrom(type))
            {
                foreach (var mb in PlayerLoop.AllScripts) if (mb != null && type.IsInstanceOfType(mb) && mb.isActiveAndEnabled) return mb;
                return null;
            }
            if (typeof(Object).IsAssignableFrom(type)) return AssetLoader.LoadMain(text, type);
            if (type.IsEnum) return Enum.Parse(type, text, true);
            return Convert.ChangeType(text, type, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>The object a set/log names: an asset ("asset"), or a scene object ("object": a GameObject.Find path) and
        /// optionally one of its components ("component": a type name; "Transform", "GameObject").</summary>
        static Object Target(Command c)
        {
            if (c.Asset != null) return AssetLoader.LoadMain(c.Asset, typeof(Object));
            var go = c.Object != null ? GameObject.Find(c.Object) : null;
            if (go == null) return null;
            if (c.Component == null || c.Component == "GameObject") return go;
            foreach (var comp in go.GetComponents<Component>()) if (comp.GetType().Name == c.Component) return comp;
            return null;
        }

        static Transform Find(Command c)
        {
            if (c.Object != null) return GameObject.Find(c.Object)?.transform;
            foreach (var mb in PlayerLoop.AllScripts)
            {
                if (mb == null || mb.GetType().Name != c.Component) continue;
                // a controller that moves a body elsewhere (Bards' PlayerController drives its Rigidbody): follow the body
                for (var t = mb.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                        if (f.FieldType == typeof(Rigidbody) && f.GetValue(mb) is Rigidbody rb && rb != null) return rb.transform;
                return mb.transform;
            }
            return null;
        }
    }
}
