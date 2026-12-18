using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using ImGuiNET;
using Kettle;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using Kettle.Editor;
using UnityEngine;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Bards.Host
{
    /// <summary>
    /// docs/TerrainEditor.md T4, plan handles: every region, site, muse, flower field and the spawn of Bards' world plan
    /// (Overworld.json) shows a handle on the ground in the editor's scene view; dragging one rewrites its bearing and
    /// distance, and the World plan window edits any place's knobs (its numbers, flags and words). Edits change the plan
    /// text in place (comments and layout kept, <see cref="JsoncText"/>), go through the editor's undo, save into the edit
    /// layer (edits/bards/Assets/World/Overworld.json, never into Bards), and regenerate the world in the background with
    /// Bards' own generator (<see cref="WorldRegen"/>). When the new world swaps in, the scene objects the plan placed
    /// (landmarks, muses, flower fields, lakes, music zones, the spawn) move to their new places, and a landmark whose
    /// knobs changed is rebuilt with Bards' LandmarkBuilder.
    /// </summary>
    static partial class PlanEditor
    {
        const string PlanAsset = "Assets/World/Overworld.json";
        static string original, text;
        static bool dirty, loaded, showWindow, showHandles = true, startRegen;
        static WorldPlan plan;
        static WorldOps ops;
        static string layoutError;
        static Vector2 spawnAt;
        static readonly List<Place> places = new List<Place>();
        static Place selected, hover, dragging;
        static string dragFrom;
        static NV2 pressAt;
        static bool pressed;

        sealed class Place
        {
            public string Section, Name, Label, Kind, Near;
            public bool Movable;
            public Vector2 At;           // world x, z as laid out
            public string Shape;         // "circle", "ellipse", null
            public float Radius, Yaw;
            public Vector2 Size;
        }

        public static void Install(EngineOptions o)
        {
            WaterLevels.Install();
            if (!WorldRegen.Ready) return;
            EditorApp.HostWindows += Window;
            EditorApp.HostViewMenu += () => { if (ImGui.MenuItem("World plan", null, showWindow)) showWindow = !showWindow; };
            var previousTool = EditorApp.HostSceneTool;
            EditorApp.HostSceneTool = overUi => SceneTool(overUi) || (previousTool?.Invoke(overUi) ?? false);
            WorldRegen.PlanText = () => loaded ? text : null;
            WorldRegen.BeforeSwap += BeforeSwap;
            WorldRegen.AfterSwap += AfterSwap;
            EditCommands.Savers.Add(new Saver());
            InstallFeatures();
            InstallChecks();
            var previous = EditScript.Extension;
            EditScript.Extension = (op, c) => Command(op, c) || (previous?.Invoke(op, c) ?? false);
            PlayerLoop.EarlyUpdate += Startup;
        }

        // ------------------------------------------------------------------ the plan text

        static bool Load()
        {
            if (loaded) return true;
            var db = AssetLoader.Db;
            if (db == null) return false;
            string own = Path.Combine(db.ProjectRoot, PlanAsset);
            if (!File.Exists(own)) return false;
            original = File.ReadAllText(own);
            text = File.ReadAllText(WorldRegen.PlanPath());
            loaded = true;
            Relayout();
            return true;
        }

        /// <summary>The scene was built from Bards' own plan: an edited copy from an earlier session regenerates the world
        /// once the terrain is up.</summary>
        static void Startup()
        {
            if (!Terrain.activeTerrain || TerrainEdits.Instance == null) return;
            PlayerLoop.EarlyUpdate -= Startup;
            if (!Load()) return;
            if (text != original) { Log.Info("world plan: the edit layer's plan differs from Bards', regenerating"); startRegen = true; WorldRegen.Request(); }
        }

        static void SetText(string t, bool regenerate)
        {
            if (t == text) return;
            text = t; dirty = true;
            Relayout();
            if (regenerate) WorldRegen.Request();
        }

        /// <summary>Changes the plan as one undo step and regenerates.</summary>
        static void Change(string label, string newText)
        {
            string old = text;
            if (newText == old) return;
            SetText(newText, true);
            EditCommands.Push("plan: " + label, () => SetText(old, true), () => SetText(newText, true));
        }

        static void Relayout()
        {
            places.Clear();
            try
            {
                plan = WorldPlan.Parse(text);
                ops = new WorldOps();
                WorldCompiler.Layout(plan, ops, new List<string>());
                layoutError = null;
            }
            catch (Exception e) { layoutError = e.Message; return; }
            var root = JsoncText.Root(text);
            AddSection("regions", "Region", root);
            AddSection("sites", "Site", root);
            AddSection("muses", "Muse", root);
            AddSection("flowerFields", "Flower field", root);
            var spawn = JsoncText.Key(text, root, "spawn");
            if (spawn.Ok)
            {
                // the generator places the spawn (Layout leaves it); the plan's bearing and distance say where
                JsoncText.TryNumber(text, JsoncText.Key(text, spawn, "bearing"), out double b);
                JsoncText.TryNumber(text, JsoncText.Key(text, spawn, "distance"), out double d);
                spawnAt = new Vector2((float)(Math.Sin(b * Math.PI / 180) * d), (float)(Math.Cos(b * Math.PI / 180) * d));
                places.Add(new Place { Section = "spawn", Label = "Spawn", Kind = "spawn", Movable = true, At = spawnAt });
            }
            // flower fields near the spawn were placed before it was known
            foreach (var p in places) if (p.Section == "flowerFields" && p.Near == "spawn") Locate(p);
            if (selected != null) selected = Find(selected.Section, selected.Name);
        }

        static void AddSection(string section, string kind, JsoncText.Span root)
        {
            var sec = JsoncText.Key(text, root, section);
            foreach (var e in JsoncText.Entries(text, sec))
            {
                if (text[e.Start] != '{') continue;
                var n = JsoncText.Key(text, e, "name");
                if (!n.Ok || text[n.Start] != '"') continue;
                string name = JsoncText.Unquote(text, n.Start, n.End);
                var t = JsoncText.Key(text, e, "type");
                var near = JsoncText.Key(text, e, "near");
                var shore = JsoncText.Key(text, e, "shore");
                var p = new Place
                {
                    Section = section, Name = name, Label = name,
                    Kind = t.Ok ? JsoncText.Unquote(text, t.Start, t.End) : kind,
                    Near = near.Ok ? JsoncText.Unquote(text, near.Start, near.End) : null,
                    Movable = JsoncText.Key(text, e, "bearing").Ok && !(shore.Ok && JsoncText.Text(text, shore) == "true"),
                };
                if (!Locate(p)) continue;
                places.Add(p);
            }
        }

        /// <summary>Where the layout put a place (zones for regions, landmarks for the rest).</summary>
        static bool Locate(Place p)
        {
            if (p.Section == "regions")
            {
                foreach (var z in ops.zones)
                    if (z.name == p.Name && z.at != null)
                    {
                        p.At = new Vector2(z.at[0], z.at[1]); p.Yaw = z.yaw; p.Shape = z.shape;
                        p.Radius = z.radius; p.Size = z.size != null && z.size.Length >= 2 ? new Vector2(z.size[0], z.size[1]) : Vector2.zero;
                        return true;
                    }
            }
            foreach (var l in ops.landmarks)
                if (l.name == p.Name && l.at != null) { p.At = new Vector2(l.at[0], l.at[1]); p.Yaw = l.yaw; return true; }
            // a place laid out later by the generator (flower fields are found a spot while generating): its anchor
            if (p.Near != null && AnchorOf(p.Near, out var a) && TryPolar(p, out float b, out float d))
            {
                p.At = a + new Vector2(Mathf.Sin(b * Mathf.Deg2Rad), Mathf.Cos(b * Mathf.Deg2Rad)) * d;
                return true;
            }
            return false;
        }

        static bool TryPolar(Place p, out float bearing, out float distance)
        {
            bearing = distance = 0;
            var e = Entry(p);
            if (!e.Ok) return false;
            bool ok = JsoncText.TryNumber(text, JsoncText.Key(text, e, "bearing"), out double b);
            ok &= JsoncText.TryNumber(text, JsoncText.Key(text, e, "distance"), out double d);
            bearing = (float)b; distance = (float)d;
            return ok;
        }

        /// <summary>The point a place's bearing and distance are measured from: the castle, or the place it is near.</summary>
        static bool AnchorOf(string near, out Vector2 at)
        {
            at = Vector2.zero;
            if (string.IsNullOrEmpty(near)) return true;
            if (near == "spawn") { at = spawnAt; return true; }
            if (near == "hub") return true;
            foreach (var z in ops.zones) if (z.name == near && z.at != null) { at = new Vector2(z.at[0], z.at[1]); return true; }
            foreach (var l in ops.landmarks) if (l.name == near && l.at != null) { at = new Vector2(l.at[0], l.at[1]); return true; }
            foreach (var w in ops.water) if (w.name == near && w.at != null) { at = new Vector2(w.at[0], w.at[1]); return true; }
            return false;
        }

        static JsoncText.Span Entry(Place p) => JsoncText.Entry(text, p.Section, p.Section == "spawn" ? null : p.Name);

        static Place Find(string section, string name)
        {
            foreach (var p in places) if (p.Section == section && p.Name == name) return p;
            return null;
        }

        static Place FindByName(string name)
        {
            if (string.Equals(name, "spawn", StringComparison.OrdinalIgnoreCase)) return Find("spawn", null);
            foreach (var p in places) if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        /// <summary>The plan text with a place moved to world (x, z): its bearing and distance from its anchor.</summary>
        static string Moved(Place p, Vector2 world)
        {
            if (!AnchorOf(p.Near, out var a)) a = Vector2.zero;
            var d = world - a;
            double bearing = Math.Round((Math.Atan2(d.x, d.y) * 180 / Math.PI + 360) % 360, 1);
            double distance = Math.Round(d.magnitude * 2) / 2;
            var e = Entry(p);
            string t = JsoncText.Set(text, e, "bearing", JsoncText.Number(bearing));
            return JsoncText.Set(t, JsoncText.Entry(t, p.Section, p.Section == "spawn" ? null : p.Name), "distance", JsoncText.Number(distance));
        }

        static string WithValue(Place p, string key, string json)
        {
            var e = Entry(p);
            return e.Ok ? JsoncText.Set(text, e, key, json) : text;
        }

        // ------------------------------------------------------------------ the window

        static readonly string[] SectionTitles = { "regions", "Regions", "sites", "Sites", "muses", "Muses", "flowerFields", "Flower fields", "spawn", "Spawn" };

        static void Window()
        {
            if (!showWindow || !Load()) return;
            float s = EditorApp.Scale;
            var io = ImGui.GetIO();
            ImGui.SetNextWindowPos(new NV2(330 * s, Math.Max(60 * s, io.DisplaySize.Y - 570 * s)), ImGuiCond.FirstUseEver);   // bottom left of the scene, by the hierarchy
            ImGui.SetNextWindowSize(new NV2(330 * s, 560 * s), ImGuiCond.FirstUseEver);
            if (!ImGui.Begin("World plan", ref showWindow)) { ImGui.End(); return; }
            ImGui.TextDisabled(text == original ? "Bards' plan (unchanged)" : dirty ? "Edited (not saved: Ctrl+S)" : "Edited copy in the edit layer");
            if (WorldRegen.Busy) { ImGui.SameLine(); ImGui.TextColored(new NV4(1f, 0.8f, 0.3f, 1f), "regenerating…"); }
            ImGui.Checkbox("Handles in the scene", ref showHandles);
            ImGui.SameLine();
            if (ImGui.SmallButton("Regenerate")) WorldRegen.Request();
            ImGui.BeginDisabled(text == original);
            ImGui.SameLine();
            if (ImGui.SmallButton("Revert")) Change("revert to Bards' plan", original);
            ImGui.EndDisabled();
            if (layoutError != null) ImGui.TextColored(new NV4(1f, 0.4f, 0.4f, 1f), "Plan error: " + layoutError);
            ImGui.Separator();

            ImGui.BeginChild("places", new NV2(0, 190 * s), ImGuiChildFlags.Borders);
            for (int k = 0; k < SectionTitles.Length; k += 2)
            {
                string sec = SectionTitles[k];
                if (!ImGui.TreeNodeEx(SectionTitles[k + 1], ImGuiTreeNodeFlags.DefaultOpen)) continue;
                foreach (var p in places)
                {
                    if (p.Section != sec) continue;
                    bool sel = selected == p;
                    if (ImGui.Selectable($"{p.Label}  ##{p.Section}/{p.Name}", sel)) Select(p);
                    if (sel && ImGui.IsWindowAppearing()) ImGui.SetScrollHereY();
                    ImGui.SameLine(); ImGui.TextDisabled(p.Kind);
                }
                ImGui.TreePop();
            }
            ImGui.EndChild();

            if (selected != null) Knobs(selected);
            FeaturesSection();
            ChecksSection();
            ImGui.End();
        }

        static void Select(Place p)
        {
            selected = p;
            // the landmark it built, if there is one, is selected in the hierarchy too
            var go = p != null ? SceneObject(p) : null;
            if (go) EditorApp.Select(go);
        }

        static GameObject SceneObject(Place p)
        {
            if (p.Section == "spawn") { var sp = UnityEngine.Object.FindAnyObjectByType<PlayerSpawnPoint>(); return sp ? sp.gameObject : null; }
            var lm = GameObject.Find("Generated World/Landmarks/" + p.Name);
            if (lm) return lm;
            foreach (var z in UnityEngine.Object.FindObjectsByType<MusicZone>(FindObjectsSortMode.None)) if (z.zoneName == p.Name) return z.gameObject;
            return null;
        }

        static readonly Dictionary<string, string> editing = new Dictionary<string, string>();

        /// <summary>A place's knobs, read from its entry in the plan: numbers, number pairs, flags and words.</summary>
        static void Knobs(Place p)
        {
            var e = Entry(p);
            if (!e.Ok) return;
            ImGui.Separator();
            ImGui.Text(p.Label); ImGui.SameLine(); ImGui.TextDisabled(p.Kind);
            JsonDocument doc;
            try { doc = JsonDocument.Parse(JsoncText.Text(text, e), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
            catch (Exception ex) { ImGui.TextColored(new NV4(1f, 0.4f, 0.4f, 1f), ex.Message); return; }
            using (doc)
            {
                ImGui.PushItemWidth(-120 * EditorApp.Scale);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    string key = prop.Name, id = $"{key}##{p.Section}/{p.Name}";
                    var v = prop.Value;
                    switch (v.ValueKind)
                    {
                        case JsonValueKind.Number:
                        {
                            float f = (float)v.GetDouble();
                            float speed = Math.Max(0.01f, Math.Abs(f) * 0.01f);
                            if (key == "bearing") speed = 0.5f;
                            ImGui.DragFloat(id, ref f, speed, 0, 0, Math.Abs(f - MathF.Round(f)) < 1e-4f && speed >= 0.5f ? "%.0f" : "%.2f");
                            if (ImGui.IsItemActive()) editing[id] = JsoncText.Number(f);
                            if (ImGui.IsItemDeactivatedAfterEdit() && editing.Remove(id, out var nv)) Change($"{p.Label} {key}", WithValue(p, key, nv));
                            else if (!ImGui.IsItemActive()) editing.Remove(id);
                            break;
                        }
                        case JsonValueKind.True:
                        case JsonValueKind.False:
                        {
                            bool b = v.GetBoolean();
                            if (ImGui.Checkbox(id, ref b)) Change($"{p.Label} {key}", WithValue(p, key, b ? "true" : "false"));
                            break;
                        }
                        case JsonValueKind.String:
                        {
                            if (key == "name") { ImGui.TextDisabled($"{key}: {v.GetString()}"); break; }   // other places refer to it by name
                            string str = v.GetString() ?? "";
                            if (ImGui.InputText(id, ref str, 256, ImGuiInputTextFlags.EnterReturnsTrue)) Change($"{p.Label} {key}", WithValue(p, key, JsoncText.Quote(str)));
                            break;
                        }
                        case JsonValueKind.Array when IsNumbers(v, out var nums) && nums.Length is >= 2 and <= 4:
                        {
                            var f = new float[nums.Length];
                            for (int i = 0; i < f.Length; i++) f[i] = (float)nums[i];
                            float speed = Math.Max(0.01f, Math.Abs(f[0]) * 0.01f);
                            bool active = nums.Length switch
                            {
                                2 => DragN(id, f, speed, 2),
                                3 => DragN(id, f, speed, 3),
                                _ => DragN(id, f, speed, 4),
                            };
                            if (active) editing[id] = JsoncText.Numbers(Array.ConvertAll(f, x => (double)x));
                            if (ImGui.IsItemDeactivatedAfterEdit() && editing.Remove(id, out var nv)) Change($"{p.Label} {key}", WithValue(p, key, nv));
                            else if (!ImGui.IsItemActive()) editing.Remove(id);
                            break;
                        }
                        default:
                            ImGui.TextDisabled($"{key}: {Short(v.GetRawText())}");
                            break;
                    }
                }
                ImGui.PopItemWidth();
            }
        }

        static bool DragN(string id, float[] f, float speed, int n)
        {
            bool changed;
            if (n == 2) { var v = new NV2(f[0], f[1]); changed = ImGui.DragFloat2(id, ref v, speed); f[0] = v.X; f[1] = v.Y; }
            else if (n == 3) { var v = new System.Numerics.Vector3(f[0], f[1], f[2]); changed = ImGui.DragFloat3(id, ref v, speed); f[0] = v.X; f[1] = v.Y; f[2] = v.Z; }
            else { var v = new NV4(f[0], f[1], f[2], f[3]); changed = ImGui.DragFloat4(id, ref v, speed); f[0] = v.X; f[1] = v.Y; f[2] = v.Z; f[3] = v.W; }
            return ImGui.IsItemActive() || changed;
        }

        static bool IsNumbers(JsonElement v, out double[] nums)
        {
            nums = null;
            var list = new List<double>();
            foreach (var x in v.EnumerateArray()) { if (x.ValueKind != JsonValueKind.Number) return false; list.Add(x.GetDouble()); }
            nums = list.ToArray();
            return true;
        }

        static string Short(string s)
        {
            s = s.Replace("\n", " ").Replace("  ", " ");
            return s.Length > 48 ? s.Substring(0, 45) + "…" : s;
        }

        // ------------------------------------------------------------------ handles in the scene

        static readonly NV2[] outline = new NV2[72];

        /// <summary>Draws the handles; picks and drags them. True while the mouse is on a handle or dragging one.</summary>
        static bool SceneTool(bool overUi)
        {
            if (!showWindow || !showHandles || !Load() || layoutError != null) return false;
            var dl = ImGui.GetBackgroundDrawList();
            DrawGrades(dl);
            if (FeatureSceneTool(overUi)) return true;
            var io = ImGui.GetIO();
            float s = EditorApp.Scale;
            var mouse = io.MousePos;
            hover = null;
            float best = 11 * s;
            foreach (var p in places)
            {
                var at = Ground(p.At);
                if (p.Section == "regions") DrawZone(dl, p, p == selected || p == dragging);
                if (!EditorApp.WorldToScreen(at, out var sp)) continue;
                if (sp.X < -50 || sp.Y < -50 || sp.X > io.DisplaySize.X + 50 || sp.Y > io.DisplaySize.Y + 50) continue;
                float dist = (sp - mouse).Length();
                if (!overUi && dragging == null && dist < best) { best = dist; hover = p; }
            }
            foreach (var p in places)
            {
                if (!EditorApp.WorldToScreen(Ground(p.At), out var sp)) continue;
                bool sel = p == selected, hot = p == hover || p == dragging;
                uint fill = p.Section switch
                {
                    "regions" => 0xFF4FA8FFu, "sites" => 0xFF5AD2F0u, "muses" => 0xFFE08CD8u, "flowerFields" => 0xFF8CE08Cu, _ => 0xFF60E0FFu,
                };
                if (!p.Movable) fill = (fill & 0x00FFFFFFu) | 0x90000000u;
                float r = (sel || hot ? 7.5f : 5.5f) * s;
                dl.AddCircleFilled(sp, r + 2 * s, 0xC0000000u);
                dl.AddCircleFilled(sp, r, fill);
                if (sel) dl.AddCircle(sp, r + 4 * s, 0xFFFFFFFFu, 0, 2 * s);
                if (sel || hot || p.Section == "regions")
                {
                    var tp = sp + new NV2(10 * s, -8 * s);
                    dl.AddText(tp + new NV2(1, 1), 0xC0000000u, p.Label);
                    dl.AddText(tp, 0xFFFFFFFFu, p.Label);
                }
            }

            // press on a handle selects it; dragging a movable one moves it over the ground
            if (!overUi && hover != null && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                Select(hover); selectedFeature = null; pressed = true; pressAt = mouse;
            }
            if (pressed && dragging == null && selected != null && selected.Movable && ImGui.IsMouseDown(ImGuiMouseButton.Left) && (mouse - pressAt).Length() > 4 * s)
            {
                dragging = selected; dragFrom = text;
            }
            if (dragging != null)
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    if (GroundUnder(EditorApp.ScreenRay(mouse), out var hit))
                    {
                        string t = Moved(dragging, new Vector2(hit.x, hit.z));
                        if (t != text) SetText(t, false);
                        dragging = Find(dragging.Section, dragging.Name) ?? dragging;
                    }
                    EditorApp.Status($"{dragging.Label}: {Describe(dragging)} (let go to regenerate)");
                }
                else
                {
                    var moved = dragging; dragging = null; pressed = false;
                    string done = text;
                    if (done != dragFrom)
                    {
                        text = dragFrom;
                        Change($"move {moved.Label}", done);
                    }
                }
                return true;
            }
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) pressed = false;
            return hover != null || pressed;
        }

        static string Describe(Place p)
        {
            var e = Entry(p);
            JsoncText.TryNumber(text, JsoncText.Key(text, e, "bearing"), out double b);
            JsoncText.TryNumber(text, JsoncText.Key(text, e, "distance"), out double d);
            return $"bearing {b:0.#}°, {d:0.#} m from {(p.Near ?? "the castle")}";
        }

        static void DrawZone(ImDrawListPtr dl, Place p, bool strong)
        {
            float rx, rz;
            if (p.Shape == "circle" || p.Size == Vector2.zero) rx = rz = p.Radius;
            else { rx = p.Size.x * 0.5f; rz = p.Size.y * 0.5f; }
            if (rx <= 0 || rz <= 0) return;
            var rot = Quaternion.Euler(0, p.Yaw, 0);
            int n = 0; bool any = false;
            for (int k = 0; k < outline.Length; k++)
            {
                float a = k / (float)outline.Length * Mathf.PI * 2;
                var off = rot * new Vector3(Mathf.Sin(a) * rx, 0, Mathf.Cos(a) * rz);
                if (!EditorApp.WorldToScreen(Ground(p.At + new Vector2(off.x, off.z)) + Vector3.up * 0.5f, out outline[n])) { if (n > 1) Flush(dl, n, strong); n = 0; continue; }
                n++; any = true;
            }
            if (any && n > 1) Flush(dl, n, strong, closed: n == outline.Length);
        }

        static void Flush(ImDrawListPtr dl, int n, bool strong, bool closed = false)
        {
            unsafe { fixed (NV2* pts = outline) dl.AddPolyline(ref pts[0], n, strong ? 0xE0FFC060u : 0x80FFC060u, closed ? ImDrawFlags.Closed : ImDrawFlags.None, (strong ? 2.5f : 1.5f) * EditorApp.Scale); }
        }

        static Vector3 Ground(Vector2 xz)
        {
            var t = Terrain.activeTerrain;
            float y = t ? t.SampleHeight(new Vector3(xz.x, 0, xz.y)) + t.GetPosition().y : 0;
            return new Vector3(xz.x, y, xz.y);
        }

        /// <summary>Where a ray meets the terrain: marched in 2 m steps, then halved down to a centimetre.</summary>
        static bool GroundUnder(Ray ray, out Vector3 hit)
        {
            hit = default;
            var t = Terrain.activeTerrain;
            if (!t) return false;
            float Above(Vector3 p) => p.y - (t.SampleHeight(p) + t.GetPosition().y);
            float prev = 0, step = 2f;
            if (Above(ray.origin) < 0) return false;
            for (float d = step; d < 4000; d += step)
            {
                var p = ray.GetPoint(d);
                if (Above(p) >= 0) { prev = d; continue; }
                float lo = prev, hi = d;
                for (int i = 0; i < 12; i++) { float m = (lo + hi) * 0.5f; if (Above(ray.GetPoint(m)) >= 0) lo = m; else hi = m; }
                hit = ray.GetPoint(hi);
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ the regenerated world: move what the plan placed

        static readonly Dictionary<Transform, float> groundBefore = new Dictionary<Transform, float>();
        static readonly List<(Transform T, Vector3 At, float Yaw, LandmarkSpec Spec)> moves = new List<(Transform, Vector3, float, LandmarkSpec)>();
        static bool firstSwap = true;

        /// <summary>Before the new heights: which plan-placed objects stand somewhere else in the new world, and how high
        /// they stood over the ground where they were.</summary>
        static void BeforeSwap(WorldResult r, TerrainSculptor s)
        {
            moves.Clear(); groundBefore.Clear();
            // knob changes: the plan this world was made from against the one the scene shows, both laid out
            var newKnobs = Knobs(r.plan);
            appliedKnobs ??= Knobs(WorldPlan.Parse(original));
            var t = s.Terrain; var o = t ? t.GetPosition() : Vector3.zero;
            float GroundNow(Vector3 p) => s.HeightAt(p.x - o.x, p.z - o.z) + o.y;
            var root = GameObject.Find("Generated World/Landmarks");
            if (root)
            {
                // the landmarks were built in ops.landmarks order (caves' mouths come from the caves list); same names queue up
                var byName = new Dictionary<string, Queue<Transform>>();
                for (int i = 0; i < root.transform.childCount; i++)
                {
                    var c = root.transform.GetChild(i);
                    if (!byName.TryGetValue(c.name, out var q)) byName[c.name] = q = new Queue<Transform>();
                    q.Enqueue(c);
                }
                int mismatched = 0;
                foreach (var spec in r.ops.landmarks)
                {
                    if (spec.type == "caveMouth" || spec.at == null || spec.at.Length < 2) continue;
                    string name = string.IsNullOrEmpty(spec.name) ? spec.type : spec.name;
                    if (!byName.TryGetValue(name, out var q) || q.Count == 0) continue;
                    var tr = q.Dequeue();
                    if (spec.type == "bridge") continue;   // laid over the river crossing the roads found: rebuilt with them, not moved
                    var at = new Vector3(spec.at[0], 0, spec.at[1]);
                    var p = tr.position;
                    float yawNow = tr.eulerAngles.y;
                    bool moved = (new Vector2(p.x - at.x, p.z - at.z)).sqrMagnitude > 1e-4f || Mathf.Abs(Mathf.DeltaAngle(yawNow, spec.yaw)) > 0.05f;
                    string key = name + "#" + spec.type;
                    bool knobs = appliedKnobs.TryGetValue(key, out var was) && newKnobs.TryGetValue(key, out var now) && was != now;
                    if (!moved && !knobs) continue;
                    if (firstSwap && moved) mismatched++;
                    groundBefore[tr] = p.y - GroundNow(p);
                    moves.Add((tr, at, spec.yaw, spec));   // rebuilt too: a landmark's foundations reach down to the ground it stands on
                }
                foreach (var cave in r.caves)
                {
                    string name = cave.spec?.name ?? "Cave";
                    if (!byName.TryGetValue(name, out var q) || q.Count == 0) continue;
                    var tr = q.Dequeue();
                    var p = tr.position;
                    if ((new Vector2(p.x - cave.x, p.z - cave.z)).sqrMagnitude <= 1e-4f && Mathf.Abs(Mathf.DeltaAngle(tr.eulerAngles.y, cave.yaw)) <= 0.05f) continue;
                    groundBefore[tr] = float.NaN;   // a cave sits at its floor, not on the ground
                    moves.Add((tr, new Vector3(cave.x, cave.floor, cave.z), cave.yaw, null));
                }
                if (firstSwap && mismatched > 0) Log.Info($"world plan: {mismatched} landmark(s) stand away from where this plan puts them (moved)");
            }
            appliedKnobs = newKnobs;
            firstSwap = false;
        }

        static Dictionary<string, string> appliedKnobs;

        /// <summary>Each laid-out landmark's knobs (everything but where it stands), by name and type.</summary>
        static Dictionary<string, string> Knobs(WorldPlan p)
        {
            var d = new Dictionary<string, string>();
            var o = new WorldOps();
            try { WorldCompiler.Layout(p, o, new List<string>()); } catch { return d; }
            foreach (var spec in o.landmarks)
            {
                var at = spec.at; float yaw = spec.yaw;
                spec.at = null; spec.yaw = 0;
                // Newtonsoft, as Bards reads the plan: the knobs are its JToken extension data
                try { d[(string.IsNullOrEmpty(spec.name) ? spec.type : spec.name) + "#" + spec.type] = Newtonsoft.Json.JsonConvert.SerializeObject(spec); }
                catch { }
                spec.at = at; spec.yaw = yaw;
            }
            return d;
        }

        /// <summary>After the new heights: the landmarks to their new places (at the same height over the ground), rebuilt
        /// where their knobs changed; lakes, music zones and the spawn to theirs.</summary>
        static void AfterSwap(WorldResult r, TerrainSculptor s)
        {
            var t = s.Terrain; var o = t ? t.GetPosition() : Vector3.zero;
            float GroundNow(float x, float z) => s.HeightAt(x - o.x, z - o.z) + o.y;
            int movedCount = 0, rebuiltCount = 0;
            var names = new List<string>();
            foreach (var (tr, at, yaw, spec) in moves)
            {
                if (!tr) continue;
                float over = groundBefore.TryGetValue(tr, out var g) ? g : 0;
                var pos = float.IsNaN(over) ? at : new Vector3(at.x, GroundNow(at.x, at.z) + over, at.z);
                tr.rotation = Quaternion.Euler(0, yaw, 0);
                s.Relocate(tr, pos);
                movedCount++; names.Add(tr.name);
                if (spec != null && Rebuild(tr, spec, (x, z) => GroundNow(x, z))) rebuiltCount++;
            }
            int water = MoveWater(r, GroundNow), zones = MoveZones(r, GroundNow);
            bool spawn = MoveSpawn(r, s, GroundNow);
            if (movedCount + water + zones > 0 || spawn || rebuiltCount > 0)
                Log.Info($"world plan: moved {movedCount} landmark(s) ({rebuiltCount} rebuilt{(names.Count > 0 ? ": " + string.Join(", ", names) : "")}), {water} water, {zones} music zone(s){(spawn ? ", the spawn" : "")}");
            if (startRegen) { startRegen = false; Log.Info("world plan: the edited plan is in"); }
        }

        static int MoveWater(WorldResult r, Func<float, float, float> ground)
        {
            int n = 0;
            var bodies = UnityEngine.Object.FindObjectsByType<WaterBody>(FindObjectsSortMode.None);
            foreach (var w in r.ops.water)
            {
                if (w.at == null || w.at.Length < 2) continue;
                WaterBody body = null;
                foreach (var b in bodies) if (b && b.kind != "river" && (b.name == w.name || b.waterName == w.name)) { body = b; break; }
                if (!body) continue;
                var tr = body.transform;
                bool circle = w.geometry == "circle";
                var pos = new Vector3(w.at[0], circle ? w.level - 0.01f : w.level, w.at[1]);
                var scale = circle ? new Vector3(w.radius * 2f, 0.005f, w.radius * 2f)
                                   : new Vector3((w.size != null && w.size.Length > 0 ? w.size[0] : 10f) / 10f, 1f, (w.size != null && w.size.Length > 1 ? w.size[1] : w.size != null && w.size.Length > 0 ? w.size[0] : 10f) / 10f);
                if ((tr.position - pos).sqrMagnitude < 1e-4f && (tr.localScale - scale).sqrMagnitude < 1e-6f) continue;
                tr.position = pos; tr.localScale = scale;
                if (!circle) tr.rotation = Quaternion.Euler(0, w.yaw, 0);
                body.centre = new Vector2(w.at[0], w.at[1]); body.radius = w.radius; body.yaw = w.yaw; body.surface = w.level;
                if (w.size != null && w.size.Length >= 2) body.size = new Vector2(w.size[0], w.size[1]);
                n++;
            }
            return n;
        }

        static int MoveZones(WorldResult r, Func<float, float, float> ground)
        {
            int n = 0;
            var zones = UnityEngine.Object.FindObjectsByType<MusicZone>(FindObjectsSortMode.None);
            foreach (var z in r.ops.zones)
            {
                if (z.at == null || z.at.Length < 2) continue;
                foreach (var mz in zones)
                {
                    if (!mz || mz.zoneName != z.name) continue;
                    var p = mz.transform.position;
                    var size = z.size != null && z.size.Length >= 2 ? new Vector2(z.size[0], z.size[1]) : mz.size;
                    if ((new Vector2(p.x - z.at[0], p.z - z.at[1])).sqrMagnitude < 1e-4f && Mathf.Abs(mz.radius - z.radius) < 1e-3f && mz.size == size) break;
                    mz.transform.SetPositionAndRotation(new Vector3(z.at[0], ground(z.at[0], z.at[1]), z.at[1]), Quaternion.Euler(0, z.yaw, 0));
                    mz.radius = z.radius; mz.size = size;
                    n++;
                    break;
                }
            }
            return n;
        }

        static bool MoveSpawn(WorldResult r, TerrainSculptor s, Func<float, float, float> ground)
        {
            var sp = UnityEngine.Object.FindAnyObjectByType<PlayerSpawnPoint>();
            if (!sp) return false;
            var p = sp.transform.position;
            if ((new Vector2(p.x - r.ops.spawnX, p.z - r.ops.spawnZ)).sqrMagnitude < 1e-4f) return false;
            var pos = new Vector3(r.ops.spawnX, ground(r.ops.spawnX, r.ops.spawnZ) + 0.6f, r.ops.spawnZ);
            sp.transform.rotation = Quaternion.Euler(0, r.ops.spawnYaw, 0);
            s.Relocate(sp.transform, pos);
            return true;
        }

        /// <summary>A landmark's meshes again from Bards' LandmarkBuilder (its knobs changed): each part's mesh replaced in
        /// the part of that name (materials kept), box colliders resized. Parts the old build didn't have are noted.</summary>
        static bool Rebuild(Transform root, LandmarkSpec spec, Func<float, float, float> ground)
        {
            BuiltLandmark built;
            // the ivy and moss as Generate Open World grows them (its Landmark Foliage profile)
            if (LandmarkBuilder.FoliageProfile == null)
                LandmarkBuilder.FoliageProfile = AssetLoader.LoadMain("Assets/Tuning/World/Landmark Foliage.asset", typeof(LandmarkFoliageProfile)) as LandmarkFoliageProfile;
            try { built = LandmarkBuilder.Build(spec, ground); }
            catch (Exception e) { Log.Warn($"world plan: rebuilding {spec.name}: {e.Message}"); return false; }
            if (built == null) return false;
            var parts = SurfaceFinish.Apply(built.geometry, built.surface);
            // only a build that matches what's there (a muse's model or a prefab is not LandmarkBuilder's: left alone)
            int matching = 0;
            foreach (var part in parts) if (part.triangles.Count > 0 && root.Find(part.name) && root.Find(part.name).GetComponent<MeshFilter>()) matching++;
            if (matching == 0) return false;
            var seen = new HashSet<string>();
            var missing = new List<string>();
            foreach (var part in parts)
            {
                if (part.triangles.Count == 0) continue;
                seen.Add(part.name);
                var go = root.Find(part.name);
                var mf = go ? go.GetComponent<MeshFilter>() : null;
                if (!mf) { missing.Add(part.name); continue; }
                var mesh = new Mesh { name = "Part " + part.name };
                if (part.vertices.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.SetVertices(part.vertices);
                mesh.SetTriangles(part.triangles, 0);
                if (part.normals != null && part.normals.Count == part.vertices.Count) mesh.SetNormals(part.normals); else mesh.RecalculateNormals();
                if (part.colors != null && part.colors.Count == part.vertices.Count) mesh.SetColors(part.colors);
                if (part.uvs != null && part.uvs.Count == part.vertices.Count) mesh.SetUVs(0, part.uvs);
                mesh.RecalculateBounds();
                mf.sharedMesh = mesh;
                var mc = go.GetComponent<MeshCollider>();
                if (mc) mc.sharedMesh = mesh;
                go.gameObject.SetActive(true);
            }
            if (built.foliage != null && built.foliage.leaves.Count > 0)
            {
                seen.Add("Foliage");
                var go = root.Find("Foliage");
                var mf = go ? go.GetComponent<MeshFilter>() : null;
                if (mf)
                {
                    var f = built.foliage;
                    var mesh = new Mesh { name = "Foliage" };
                    mesh.indexFormat = f.vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                    mesh.SetVertices(f.vertices); mesh.SetNormals(f.normals); mesh.SetUVs(0, f.uvs); mesh.SetColors(f.colors);
                    mesh.SetUVs(1, f.cardCentres); mesh.SetUVs(2, f.cardCorners);
                    mesh.SetTriangles(f.leaves, 0);
                    mesh.RecalculateBounds();
                    mf.sharedMesh = mesh;
                    go.gameObject.SetActive(true);
                }
                else missing.Add("Foliage");
            }
            // parts the new build doesn't have any more
            for (int i = 0; i < root.childCount; i++)
            {
                var c = root.GetChild(i);
                if (c.GetComponent<MeshFilter>() && !seen.Contains(c.name)) c.gameObject.SetActive(false);
            }
            // box colliders by name, in order
            var holder = root.Find("Colliders");
            if (holder)
            {
                int k = 0;
                foreach (var c in built.colliders)
                {
                    if (!c.isBox) { k++; continue; }
                    if (k >= holder.childCount) break;
                    var ct = holder.GetChild(k++);
                    var box = ct.GetComponent<BoxCollider>();
                    if (!box) continue;
                    ct.localPosition = c.centre; ct.localRotation = c.rotation; box.size = c.size;
                }
            }
            if (missing.Count > 0) Log.Info($"world plan: {spec.name} has parts its first build didn't ({string.Join(", ", missing)}): they appear after Generate Open World in Unity");
            return true;
        }

        // ------------------------------------------------------------------ saving, scripts

        sealed class Saver : EditCommands.ISaver
        {
            public bool Dirty => dirty;
            public string Save()
            {
                var db = AssetLoader.Db;
                if (db?.EditRoot == null) { Log.Warn("world plan: no edit layer (--edits none), not saved"); return null; }
                string path = Path.Combine(db.EditRoot, PlanAsset);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, text);
                dirty = false;
                Log.Info($"world plan: saved {path}");
                return path;
            }
        }

        static bool Command(string op, JsonElement c)
        {
            if (op == null) return false;
            if (op.StartsWith("feature-", StringComparison.Ordinal)) return FeatureCommand(op, c);
            if (!op.StartsWith("plan-", StringComparison.Ordinal)) return false;
            if (!Load()) { Log.Warn("world plan: no plan"); return true; }
            string S(string k) => c.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;
            bool F(string k, out float f) { f = 0; return c.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out f); }
            string placeName = S("place") ?? S("select");
            var place = placeName != null ? FindByName(placeName) : null;
            if (placeName != null && place == null) { Log.Warn($"world plan: no place '{placeName}'"); return true; }
            switch (op)
            {
                case "plan-window":
                    // { "do": "plan-window", "open": "true", "select": "North Watchtower", "handles": "true" }
                    showWindow = S("open") != "false";
                    if (S("handles") is string h) showHandles = h != "false";
                    if (S("grades") is string gr) showGrades = gr != "false";
                    if (S("checks") is string ck) openChecks = ck != "false";
                    if (S("shapes") is string sh) openShapes = sh != "false";
                    if (place != null) Select(place);
                    return true;
                case "plan-move":
                    // { "do": "plan-move", "place": "The Old Oak", "bearing": 60, "distance": 250 } or "x"/"z" in the world
                    if (place == null || !place.Movable) { Log.Warn("world plan: plan-move needs a place that moves"); return true; }
                    string t = text;
                    if (F("x", out float x) && F("z", out float z)) t = Moved(place, new Vector2(x, z));
                    if (F("bearing", out float b)) t = JsoncText.Set(t, JsoncText.Entry(t, place.Section, place.Section == "spawn" ? null : place.Name), "bearing", JsoncText.Number(b));
                    if (F("distance", out float d)) t = JsoncText.Set(t, JsoncText.Entry(t, place.Section, place.Section == "spawn" ? null : place.Name), "distance", JsoncText.Number(d));
                    Change("move " + place.Label, t);
                    Log.Info($"world plan: {place.Label} now {Describe(FindByName(place.Name ?? "spawn") ?? place)}");
                    return true;
                case "plan-set":
                    // { "do": "plan-set", "place": "North Watchtower", "key": "height", "value": 24 }
                    if (place == null || S("key") == null || !c.TryGetProperty("value", out var val)) { Log.Warn("world plan: plan-set needs place, key and value"); return true; }
                    Change($"{place.Label} {S("key")}", WithValue(place, S("key"), val.GetRawText()));
                    Log.Info($"world plan: {place.Label} {S("key")} = {val.GetRawText()}");
                    return true;
                case "plan-save":
                    new Saver().Save();
                    return true;
                case "plan-report":
                    foreach (var p in places)
                    {
                        string screen = EditorApp.Open && EditorApp.WorldToScreen(Ground(p.At), out var sp) ? $", on screen ({sp.X:0}, {sp.Y:0})" : "";
                        Log.Info($"world plan: {p.Section}/{p.Label} ({p.Kind}) at ({p.At.x:0.#}, {p.At.y:0.#}){(p.Movable ? "" : " fixed")}{screen}");
                    }
                    return true;
            }
            return false;
        }
    }
}
