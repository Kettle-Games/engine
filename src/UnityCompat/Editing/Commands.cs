using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// The named commands every client edits through (M12): the editor's panels, VR, edit scripts, the command bar, voice
    /// and agents send the same lines ("set Horse Rigidbody.m_Mass 300", "move this 0,2,0", "checkpoint before fog") with a
    /// who, and get a one-line answer back. Each edit lands in <see cref="EditCommands"/>: one undo step, one feed entry,
    /// saved with the rest. Hosts and the editor add their own (pause, play, frame…) with <see cref="Register"/>.
    /// Objects can be named ("Horse", "Parent/Child") or be "this" / "it" (the selection), "pointed" or "looked" (see
    /// <see cref="EditContext"/>); points can be "x,y,z", "here" or "there".
    /// </summary>
    public static class Commands
    {
        public delegate string Handler(string[] args);
        sealed class Entry { public string Name, Usage, Help; public Handler Run; }
        static readonly Dictionary<string, Entry> all = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Raised after every command: who, the line, the answer, whether it worked.</summary>
        public static event Action<string, string, string, bool> Ran;

        public static void Register(string name, string usage, string help, Handler run) => all[name] = new Entry { Name = name, Usage = usage, Help = help, Run = run };
        public static bool Has(string name) { EnsureBuiltins(); return all.ContainsKey(name); }
        public static IEnumerable<(string name, string usage, string help)> List()
        {
            var l = new List<Entry>(all.Values);
            l.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var e in l) yield return (e.Name, e.Usage, e.Help);
        }

        /// <summary>A failed command's answer starts with this.</summary>
        public const string No = "no: ";

        /// <summary>Runs one command line as <paramref name="who"/>. Returns the answer (starting "no: " when refused).</summary>
        public static string Run(string line, string who = "script")
        {
            EnsureBuiltins();
            var args = Split(line);
            string answer;
            if (args.Count == 0) answer = No + "empty command";
            else if (!all.TryGetValue(args[0], out var e)) answer = No + $"no command '{args[0]}' (try 'help')";
            else
            {
                using (EditCommands.As(who))
                {
                    try { answer = e.Run(args.GetRange(1, args.Count - 1).ToArray()) ?? "done"; }
                    // a wrong name or a malformed value is an answer, not a crash
                    catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException) { answer = No + ex.Message; }
                    catch (Exception ex) { answer = No + ex.Message; Log.Exception(ex, "command: " + line); }
                }
            }
            bool ok = !answer.StartsWith(No, StringComparison.Ordinal);
            Log.Info($"command [{who}] {line} → {answer}");
            try { Ran?.Invoke(who, line, answer, ok); } catch (Exception ex) { Log.Exception(ex, "command listener"); }
            return answer;
        }

        /// <summary>Splits on spaces, keeping "quoted words" together.</summary>
        public static List<string> Split(string line)
        {
            var l = new List<string>();
            if (string.IsNullOrWhiteSpace(line)) return l;
            var sb = new StringBuilder(); bool q = false;
            foreach (char ch in line.Trim())
            {
                if (ch == '"') { q = !q; continue; }
                if (char.IsWhiteSpace(ch) && !q) { if (sb.Length > 0) { l.Add(sb.ToString()); sb.Clear(); } continue; }
                sb.Append(ch);
            }
            if (sb.Length > 0) l.Add(sb.ToString());
            return l;
        }

        // ------------------------------------------------------------------ helpers

        static GameObject Obj(string word)
        {
            var go = EditContext.ResolveObject(word);
            if (go == null) throw new ArgumentException($"nothing called '{word}'" + (word is "this" or "it" ? " (nothing is selected)" : ""));
            return go;
        }

        static Vector3 Vec(string s)
        {
            var p = s.Split(',');
            if (p.Length != 3) throw new ArgumentException($"'{s}' isn't x,y,z");
            return new Vector3(F(p[0]), F(p[1]), F(p[2]));
        }

        static float F(string s) => float.Parse(s.Trim().TrimEnd('m', '°', 'x'), NumberStyles.Float, CultureInfo.InvariantCulture);

        static string Need(string[] a, int n, string usage) { if (a.Length < n) throw new ArgumentException("usage: " + usage); return null; }

        /// <summary>"Component.field.sub" on an object → (target, path): a component by its type name, else the GameObject
        /// itself (m_Name, m_IsActive); Transform paths take "position" / "rotation" / "scale" too.</summary>
        static (Object target, string path) Target(GameObject go, string path)
        {
            int dot = path.IndexOf('.');
            if (dot > 0)
            {
                string cn = path.Substring(0, dot);
                foreach (var c in go.GetComponents<Component>())
                    if (c != null && string.Equals(c.GetType().Name, cn, StringComparison.OrdinalIgnoreCase))
                        return (c, TransformPath(c, path.Substring(dot + 1)));
            }
            if (path.StartsWith("m_", StringComparison.Ordinal)) return (go, path);
            // a bare field: the first component that has it
            foreach (var c in go.GetComponents<Component>())
                if (c != null && EditCommands.TypeOf(c, TransformPath(c, path)) != null) return (c, TransformPath(c, path));
            throw new ArgumentException($"{go.name} has no '{path}'");
        }

        static string TransformPath(Component c, string p) => c is Transform ? p.ToLowerInvariant() switch
        {
            "position" or "localposition" => "m_LocalPosition", "rotation" or "localrotation" => "m_LocalRotation", "scale" or "localscale" => "m_LocalScale", _ => p,
        } : p;

        static string Done(string what) => what;

        // ------------------------------------------------------------------ built-ins

        static bool builtins;
        static void EnsureBuiltins()
        {
            if (builtins) return;
            builtins = true;
            Register("help", "help [command]", "lists the commands", a =>
            {
                var sb = new StringBuilder();
                foreach (var (n, u, h) in List()) if (a.Length == 0 || string.Equals(n, a[0], StringComparison.OrdinalIgnoreCase)) sb.Append(u).Append(" — ").Append(h).Append('\n');
                return sb.ToString().TrimEnd();
            });
            Register("set", "set <object> <Component.field> <value>", "sets a saved value", a =>
            {
                Need(a, 3, "set <object> <Component.field> <value>");
                var go = Obj(a[0]); var (t, p) = Target(go, a[1]);
                string v = string.Join(" ", a, 2, a.Length - 2);
                return EditCommands.Set(t, p, v) ? $"{go.name} {a[1]} = {EditCommands.Get(t, p)}" : No + $"can't set {a[1]} to '{v}'";
            });
            Register("get", "get <object> <Component.field>", "reads a value", a =>
            {
                Need(a, 2, "get <object> <Component.field>");
                var go = Obj(a[0]); var (t, p) = Target(go, a[1]);
                return $"{go.name} {a[1]} = {Format(EditCommands.Get(t, p))}";
            });
            Register("move", "move <object> <dx,dy,dz> | move <object> to <point>", "moves an object (world metres)", a =>
            {
                Need(a, 2, "move <object> <dx,dy,dz>");
                var go = Obj(a[0]); var t = go.transform;
                Vector3 world;
                if (a[1] == "to") { Need(a, 3, "move <object> to <point>"); if (!EditContext.ResolvePoint(a[2], out world)) return No + "no point there"; }
                else world = t.position + Vec(a[1]);
                var local = t.parent != null ? t.parent.InverseTransformPoint(world) : world;
                EditCommands.Set(t, "m_LocalPosition", local);
                return $"{go.name} at {EditContext.V(t.position)}";
            });
            Register("turn", "turn <object> <degrees>", "turns an object about the up axis", a =>
            {
                Need(a, 2, "turn <object> <degrees>");
                var go = Obj(a[0]); var t = go.transform;
                var world = Quaternion.AngleAxis(F(a[1]), Vector3.up) * t.rotation;
                EditCommands.Set(t, "m_LocalRotation", t.parent != null ? Quaternion.Inverse(t.parent.rotation) * world : world);
                return $"{go.name} turned {a[1]}°";
            });
            Register("scale", "scale <object> <factor>", "scales an object", a =>
            {
                Need(a, 2, "scale <object> <factor>");
                var go = Obj(a[0]);
                EditCommands.Set(go.transform, "m_LocalScale", go.transform.localScale * F(a[1]));
                return $"{go.name} scaled ×{a[1]}";
            });
            Register("rename", "rename <object> <name>", "renames an object", a =>
            {
                Need(a, 2, "rename <object> <name>");
                var go = Obj(a[0]); string old = go.name;
                EditCommands.Set(go, "m_Name", (object)string.Join(" ", a, 1, a.Length - 1));
                return $"{old} is now {go.name}";
            });
            Register("enable", "enable <object> [Component]", "turns an object or one of its behaviours on", a => Toggle(a, true));
            Register("disable", "disable <object> [Component]", "turns an object or one of its behaviours off", a => Toggle(a, false));
            Register("create", "create <name> [at <point>]", "makes an empty object", a =>
            {
                Need(a, 1, "create <name> [at <point>]");
                var go = Structure.CreateEmpty(null, a[0]);
                if (go == null) return No + "refused";
                if (a.Length >= 3 && a[1] == "at" && EditContext.ResolvePoint(a[2], out var p)) go.transform.position = p;
                return $"made {go.name} at {EditContext.V(go.transform.position)}";
            });
            Register("duplicate", "duplicate <object>", "copies an object", a =>
            {
                Need(a, 1, "duplicate <object>");
                var go = Structure.Duplicate(Obj(a[0]));
                return go != null ? $"made {go.name}" : No + "refused";
            });
            Register("delete", "delete <object>", "deletes an object (hidden until saved)", a =>
            {
                Need(a, 1, "delete <object>");
                var go = Obj(a[0]); string n = go.name;
                return Structure.Delete(go) ? $"deleted {n}" : No + (Structure.Refusal(go, false) ?? "refused");
            });
            Register("add", "add <Component> to <object>", "adds a behaviour", a =>
            {
                Need(a, 3, "add <Component> to <object>");
                var type = TypeCache.FindType(a[0]) ?? typeof(Object).Assembly.GetType("UnityEngine." + a[0]);
                if (type == null || !typeof(Component).IsAssignableFrom(type)) return No + $"no component '{a[0]}'";
                var go = Obj(a[2]);
                return Structure.AddComponent(go, type) != null ? $"added {type.Name} to {go.name}" : No + "refused";
            });
            Register("remove", "remove <Component> from <object>", "removes a behaviour", a =>
            {
                Need(a, 3, "remove <Component> from <object>");
                var go = Obj(a[2]);
                var c = Array.Find(go.GetComponents<Component>(), x => x != null && string.Equals(x.GetType().Name, a[0], StringComparison.OrdinalIgnoreCase));
                if (c == null) return No + $"{go.name} has no {a[0]}";
                return Structure.RemoveComponent(c) ? $"removed {a[0]} from {go.name}" : No + "refused";
            });
            Register("select", "select <object>|none", "selects an object", a =>
            {
                if (a.Length == 0 || a[0] == "none") { EditContext.Select(null); return "nothing selected"; }
                var go = Obj(a[0]); EditContext.Select(go);
                return $"selected {EditContext.Path(go.transform)}";
            });
            Register("authored", "authored <object> <Component.field>", "the saved (authored) value beside the live one", a =>
            {
                Need(a, 2, "authored <object> <Component.field>");
                var go = Obj(a[0]); var (t, p) = Target(go, a[1]);
                string live = Format(EditCommands.Get(t, p));
                if (!EditCommands.TryGetAuthored(t, p, out var av)) return $"{go.name} {a[1]}: live {live}, authored not known";
                return EditCommands.LiveDiffers(t, p) ? $"{go.name} {a[1]}: authored {Format(av)}, live {live}" : $"{go.name} {a[1]} = {live} (authored and live)";
            });
            Register("live", "live <object>", "the values game code has changed from the authored ones", a =>
            {
                Need(a, 1, "live <object>");
                var go = Obj(a[0]);
                var diffs = new List<(UnityEngine.Object, string)>();
                EditCommands.LiveDifferences(go, diffs);
                if (diffs.Count == 0) return $"{go.name}: live matches authored";
                var sb = new StringBuilder();
                foreach (var (t, p) in diffs)
                {
                    EditCommands.TryGetAuthored(t, p, out var av);
                    sb.Append(go.name).Append(' ').Append(t is GameObject ? "" : t.GetType().Name + ".").Append(p).Append(": authored ").Append(Format(av)).Append(", live ").Append(Format(EditCommands.Get(t, p))).Append('\n');
                }
                return sb.ToString().TrimEnd();
            });
            Register("reset", "reset <object> [Component.field] | reset scene", "puts live values back to the authored ones (not an edit: nothing to save)", a =>
            {
                Need(a, 1, "reset <object> [Component.field] | reset scene");
                if (a.Length == 1 && string.Equals(a[0], "scene", StringComparison.OrdinalIgnoreCase))
                {
                    int total = 0;
                    foreach (var root in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects()) total += EditCommands.ResetObjectToAuthored(root, children: true);
                    EditCommands.Note($"reset the scene to authored ({total} values)");
                    return $"scene: {total} values back to authored";
                }
                var go = Obj(a[0]);
                if (a.Length >= 2)
                {
                    var (t, p) = Target(go, a[1]);
                    if (!EditCommands.TryGetAuthored(t, p, out _)) return No + $"the authored value of {a[1]} isn't known";
                    EditCommands.ResetToAuthored(t, p);
                    return $"{go.name} {a[1]} = {Format(EditCommands.Get(t, p))} (authored)";
                }
                int n = EditCommands.ResetObjectToAuthored(go);
                EditCommands.Note($"reset {go.name} to authored ({n} values)");
                return $"{go.name}: {n} values back to authored";
            });
            Register("undo", "undo", "undoes the last edit", a => EditCommands.Undo() ? "undone: " + (EditCommands.RedoLabel ?? "") : No + "nothing to undo");
            Register("redo", "redo", "redoes", a => EditCommands.Redo() ? "redone: " + (EditCommands.UndoLabel ?? "") : No + "nothing to redo");
            Register("save", "save", "saves every changed file into the edit layer", a => { var w = EditCommands.SaveAll(); return w.Count > 0 ? "saved " + string.Join(", ", w.ConvertAll(Path.GetFileName)) : "nothing to save"; });
            Register("checkpoint", "checkpoint <name>", "names this point in the history", a => { Need(a, 1, "checkpoint <name>"); var n = string.Join(" ", a); EditCommands.MarkCheckpoint(n); return $"checkpoint '{n}'"; });
            Register("goto", "goto <checkpoint>", "goes back (or forward) to a checkpoint", a => { Need(a, 1, "goto <checkpoint>"); var n = string.Join(" ", a); return EditCommands.GoToCheckpoint(n, out var why) ? $"back at '{n}'" : No + why; });
            Register("revert", "revert <id>", "reverts one edit from the feed, keeping later ones", a =>
            {
                Need(a, 1, "revert <id>");
                int id = int.Parse(a[0].TrimStart('#'), CultureInfo.InvariantCulture);
                return EditCommands.Revert(id, out var why) ? $"reverted #{id}" : No + why;
            });
            Register("feed", "feed [count]", "the latest changes", a =>
            {
                int n = a.Length > 0 ? int.Parse(a[0], CultureInfo.InvariantCulture) : 10;
                var f = EditCommands.Feed; var sb = new StringBuilder();
                for (int i = Math.Max(0, f.Count - n); i < f.Count; i++) sb.Append(f[i]).Append('\n');
                return sb.Length > 0 ? sb.ToString().TrimEnd() : "no changes yet";
            });
            Register("context", "context", "what is selected, pointed at and looked at", a => EditContext.Describe());
            Register("query", "query near <point> [radius] | zone <point> | values <object> [Component] | frame", "asks the running world", a => WorldQuery.Run(a));
            Register("safe", "safe [ms-limit] <command…>", "runs a command and rolls it back if it throws or slows the frame", a =>
            {
                Need(a, 1, "safe <command…>");
                float limit = 0; int start = 0;
                if (float.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var l)) { limit = l; start = 1; }
                return SafeEdits.Run(string.Join(" ", a, start, a.Length - start), EditCommands.Who, limit);
            });
        }

        static string Toggle(string[] a, bool on)
        {
            Need(a, 1, (on ? "enable" : "disable") + " <object> [Component]");
            var go = Obj(a[0]);
            if (a.Length > 1)
            {
                var c = Array.Find(go.GetComponents<Behaviour>(), x => x != null && string.Equals(x.GetType().Name, a[1], StringComparison.OrdinalIgnoreCase));
                if (c == null) return No + $"{go.name} has no {a[1]}";
                EditCommands.Set(c, "m_Enabled", (object)on);
                return $"{go.name} {a[1]} {(on ? "on" : "off")}";
            }
            EditCommands.Set(go, "m_IsActive", (object)on);
            return $"{go.name} {(on ? "on" : "off")}";
        }

        internal static string Format(object v) => v switch
        {
            null => "none",
            float f => f.ToString("0.###", CultureInfo.InvariantCulture),
            Vector3 p => EditContext.V(p),
            Quaternion q => EditContext.V(q.eulerAngles) + "°",
            Object o => o ? o.name : "none",
            System.Collections.IList l => $"[{l.Count} items]",
            _ => Convert.ToString(v, CultureInfo.InvariantCulture),
        };

        // ------------------------------------------------------------------ an inbox for agents

        static string inbox;
        static float nextPoll;
        /// <summary>The inbox folder being watched, or null.</summary>
        public static string InboxFolder => inbox;

        /// <summary>Watches a folder (KETTLE_INBOX): each <c>*.txt</c> dropped there is run line by line as "agent" (or the
        /// who on a first line "who: name"), and the answers are written beside it as <c>*.out</c>; the .txt is then
        /// renamed <c>*.done</c>. Lets an agent drive and query a running game without a screenshot.</summary>
        public static void WatchInbox(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return;
            Directory.CreateDirectory(folder);
            inbox = folder;
            PlayerLoop.EarlyUpdate += PollInbox;
            Log.Info("commands: inbox " + folder);
        }

        static void PollInbox()
        {
            if (Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + 0.25f;
            foreach (var f in Directory.GetFiles(inbox, "*.txt"))
            {
                string[] lines;
                try { lines = File.ReadAllLines(f); } catch (IOException) { continue; }   // still being written
                string who = "agent"; var outp = new StringBuilder();
                foreach (var raw in lines)
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith('#')) continue;
                    if (line.StartsWith("who:", StringComparison.OrdinalIgnoreCase)) { who = line.Substring(4).Trim(); continue; }
                    outp.Append("> ").Append(line).Append('\n').Append(Run(line, who)).Append('\n');
                }
                File.WriteAllText(Path.ChangeExtension(f, ".out"), outp.ToString());
                File.Move(f, Path.ChangeExtension(f, ".done"), true);
            }
        }
    }
}
