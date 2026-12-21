using System.Globalization;

namespace Kettle.Kernel;

/// <summary>
/// The open scenes (the hierarchy shows every one, as Unity's does with scenes loaded additively): the kernel keeps the
/// set (<see cref="Workspace.OpenScenes"/>, in the order they opened) and which one is active (<see cref="Kernel.ActiveScene"/>,
/// where plain commands edit). <c>open "path"</c> opens a scene alone, as Unity's single-mode load does: it becomes the
/// active one and the others close (written first if they changed, as <c>close</c> does); a scene that's open already
/// just becomes the active one, the set kept. <c>open "path" additive</c> opens it beside the others; <c>close "path"</c> takes one out (never the active one; a changed project is saved first, as the
/// editor has no Save step); <c>scenes</c> lists them. Opening and closing are in the feed (who looked at what), not in
/// the undo timeline: they change no data. In a session each person has their own set; a scene an edit names is opened
/// wherever it's applied.
/// <c>move &lt;obj&gt; to scene "path" [under &lt;obj&gt;] [at i]</c> moves an object, with its children, to another
/// open scene: one undoable step (taken out of one, made in the other with every ID kept), both files changed, shared in
/// sessions as any edit is. References to it from the scene it left break, as Unity's cross-scene ones do.
/// </summary>
public sealed partial class CommandText
{
    Answer OpenScene(Scanner s, Who who)
    {
        string path = s.Text();
        bool additive = false;
        if (s.Peek() == "additive") { s.Word(); additive = true; }
        s.End();
        bool was = k.Workspace.Scenes.ContainsKey(path);
        if (!was && k.Workspace.Root != null && !System.IO.File.Exists(k.Workspace.Abs(path)))
        {
            var scenes = k.Workspace.Files.All.Select(e => e.Path).Where(p => p.EndsWith(".scene.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
            throw new CommandError($"no scene {path}{Nearest(path, scenes)}; the project's scenes: {(scenes.Count == 0 ? "none" : string.Join(", ", scenes))}");
        }
        if (!additive && !was && k.Workspace.Root == null)
            foreach (var other in k.Workspace.OpenScenes)
                if (k.Workspace.Scenes[other].Dirty) throw new CommandError($"{other} has changes and this workspace has no folder to keep them in: open {path} additive");
        var doc = k.Workspace.Open(path);
        if (!additive || k.ActiveScene == null) k.ActiveScene = doc.Path;
        if (!was) k.Context(who, "open " + path);
        if (additive) return Answer.Yes($"opened {path} beside {k.ActiveScene}");
        if (was) return Answer.Yes($"{path} is the active scene");
        int closed = 0, saved = 0;
        foreach (var other in k.Workspace.OpenScenes.ToArray())
        {
            if (other == doc.Path) continue;
            saved += Close(other, who);
            closed++;
        }
        return Answer.Yes("opened " + path + (closed == 0 ? "" : $", closed {closed} other scene{(closed == 1 ? "" : "s")}")
            + (saved > 0 ? $" (saved {saved} file{(saved == 1 ? "" : "s")} first)" : ""));
    }

    /// <summary>Takes an open scene out of the set, writing the project first if it changed; returns the files written.</summary>
    int Close(string path, Who who)
    {
        var doc = k.Workspace.Scenes[path];
        int saved = 0;
        if (doc.Dirty)
        {
            if (k.Workspace.Root == null) throw new CommandError($"{path} has changes and this workspace has no folder to keep them in");
            saved = k.Save();   // the project as a whole: the command log empties with it
        }
        k.Workspace.Close(path);
        k.Selection.Selected.RemoveAll(id => doc.Data.Get(id) != null);
        k.Context(who, "close " + path);
        return saved;
    }

    Answer CloseScene(Scanner s, Who who)
    {
        string path = s.Text();
        s.End();
        if (!k.Workspace.Scenes.TryGetValue(path, out var doc)) throw new CommandError($"scene {path} isn't open");
        if (path == k.ActiveScene) throw new CommandError($"{path} is the active scene: make another active first (open it)");
        int saved = Close(path, who);
        return Answer.Yes($"closed {path}" + (saved > 0 ? $" (saved {saved} file{(saved == 1 ? "" : "s")} first)" : ""));
    }

    Answer MoveToScene(Scanner s, Who who)
    {
        var (from, o) = AnyScene(s);
        if (s.Word() != "to" || s.Word() != "scene") throw new CommandError("move <obj> to scene \"path\" [under <obj>] [at i]");
        string to = s.Text();
        if (!k.Workspace.Scenes.TryGetValue(to, out var target)) throw new CommandError($"scene {to} isn't open (open it additive first)");
        if (to == from) throw new CommandError($"{o.Name} is in {to} already (reparent moves it within a scene)");
        var parent = ObjectId.None;
        if (s.Peek() == "under")
        {
            s.Word();
            string token = s.ObjectToken();
            var p = token.StartsWith('#') && ObjectId.TryParse(token.AsSpan(1), out var pid) ? target.Data.Get(pid) : target.Data.FindPath(token);
            parent = (p ?? throw new CommandError($"no object \"{token}\" in {to}")).Id;
        }
        int index = -1;
        if (s.Peek() == "at") { s.Word(); index = int.Parse(s.Word(), CultureInfo.InvariantCulture); }
        s.End();
        var snap = Snapshot.Take(k.Workspace.Scene(from).Data, o.Id);
        string label = $"move {o.Name} to {System.IO.Path.GetFileNameWithoutExtension(to).Replace(".scene", "")}";
        k.Do(new Group(label, [new DeleteObject(from, o.Id), new CreateObject(to, snap, parent, index)]), who, label);
        k.Selection.Selected.Remove(o.Id);
        return Answer.Yes($"moved {o.Name} from {from} to {to}");
    }

    /// <summary>An object by <c>#id</c> in any open scene (the active one first), or by path in the active scene.</summary>
    (string scene, ObjectData o) AnyScene(Scanner s)
    {
        string token = s.ObjectToken();
        if (token == "this") token = k.Selection.Selected.Count > 0 ? "#" + k.Selection.Selected[0] : throw new CommandError("nothing is selected");
        if (token.StartsWith('#') && ObjectId.TryParse(token.AsSpan(1), out var id))
        {
            if (k.ActiveScene != null && k.Scene.Get(id) is { } here) return (k.ActiveScene, here);
            foreach (var path in k.Workspace.OpenScenes)
                if (k.Workspace.Scenes[path].Data.Get(id) is { } o) return (path, o);
            throw new CommandError($"no object {token} in any open scene");
        }
        return (k.ActiveScene, k.Scene.FindPath(token) ?? throw new CommandError($"no object \"{token}\" in {k.ActiveScene}"));
    }
}
