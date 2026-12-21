using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>What a pass over the converted Bards in the studio found wrong, fixed (notes/editor.md, "Bards in the
/// studio"), on Meadow and a made-up scene shaped like Bards' Overworld: its ground (a Terrain) 40 m up and its
/// spawn point far from the origin.</summary>
/// <summary>A field of placed trees shaped like Bards' ScatterField: kinds with meshes, instances placing them.</summary>
public sealed class ScatterProbe : Behaviour
{
    [System.Serializable] public sealed class Kind { public string name; public Kettle.Render.Mesh[] lods; public Kettle.Render.Material[] materials; }
    [System.Serializable] public struct Instance { public int kind; public Vector3 position; public Quaternion rotation; public float scale; }
    public List<Kind> kinds = new();
    public List<Instance> instances = new();
}

static partial class EditorChecks
{
    [Check("editor-bards-pass", Order = 56)]
    static void BardsPass()
    {
        string dir = Paths.Scratch("bards-pass");
        KernelChecks.CopyMeadow(dir);
        // the project names its prop field (kettle.project.json "scatter"): the Studio picks that component's items
        string projectFile = Path.Combine(dir, "kettle.project.json");
        var projectJson = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(projectFile))!;
        projectJson["scatter"] = System.Text.Json.Nodes.JsonNode.Parse("""{"type": "ScatterProbe"}""");
        File.WriteAllText(projectFile, projectJson.ToJsonString());
        File.WriteAllText(Path.Combine(dir, "scenes", "far.scene.json"), """
            {"kettle": "scene", "version": 2, "name": "Far", "objects": [
              {"$id": "4661720000000001", "name": "Overworld Terrain", "components": [{"$type": "Transform", "$id": "4661720000000011", "localPosition": [-1200, 0, -1200]}, {"$type": "Terrain", "$id": "4661720000000012"}]},
              {"$id": "4661720000000002", "name": "Player Spawn", "components": [{"$type": "Transform", "$id": "4661720000000021", "localPosition": [300, 40, -200]}, {"$type": "PlayerSpawnPoint", "$id": "4661720000000022"}]}
            ]}
            """);
        // an asset shaped like Bards' Day Cycle: its hour looks, a list of rows naming other assets
        File.WriteAllText(Path.Combine(dir, "prefabs", "Noon.asset"), "{ \"kettle\": \"asset\", \"type\": \"AtmosphereProfile\", \"fields\": { \"fogEnd\": 900 } }\n");
        File.WriteAllText(Path.Combine(dir, "prefabs", "Dawn.asset"), "{ \"kettle\": \"asset\", \"type\": \"AtmosphereProfile\", \"fields\": { \"fogEnd\": 300 } }\n");
        File.WriteAllText(Path.Combine(dir, "prefabs", "Day Cycle.asset"), """
            { "kettle": "asset", "type": "DayCycle", "fields": { "startHour": 10, "keys": [
              { "hour": 6, "look": "prefabs/Dawn.asset" }, { "hour": 12.5, "look": "prefabs/Noon.asset" } ] } }
            """);
        using var k = Kernel.Kernel.Open(dir);
        var runtime = new Runtime { Deterministic = true };
        runtime.Types.Register(typeof(Kettle.Render.Shape).Assembly);   // Shape's castShadows is a bool
        runtime.Types.Register(typeof(ScatterProbe).Assembly);          // a field of placed trees shaped like Bards' ScatterField
        new LiveBridge(k, runtime).Start();
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus, SaveEditsByDefault = true };   // running: its edits reach the scene
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) studio.Frame(rest, c, null); }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        bool Shown(string id) => studio.Find(id) != null;
        void Click(string id) { d.Click(At(id).Center); Run(30); }
        void Type(string text)
        {
            studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
            studio.Frame(rest with { Typed = text }, c, null);
            studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
            Run(10);
        }
        string meadow = k.ActiveScene;
        Run(10);
        Expect.That(!studio.OwnGround, "Meadow has no terrain: the grid is drawn");
        var meadowPivot = studio.Camera.Pivot;

        // ---- a scene opened far from where the view looks is looked at where its game starts; no grid over its own ground ----
        var opened = k.Run("open scenes/far.scene.json", Who.Mouse);
        Expect.That(opened.Ok, "the far scene opens: " + opened.Text);
        Run(5);
        Expect.That(Vector3.Distance(studio.Camera.Pivot, new Vector3(300, 41.5f, -200)) < 0.5f, $"the view looks at the spawn point ({studio.Camera.Pivot})");
        Expect.That(studio.OwnGround, "a scene with a Terrain has its own ground: no grid at height 0 over it");
        k.Run("open " + meadow, Who.Mouse);
        Run(5);
        Expect.That(Vector3.Distance(studio.Camera.Pivot, meadowPivot) < 0.01f && !studio.OwnGround, "back in Meadow, its own view and its grid");

        // the game runs with Live edit on, where your edits get no toast; this check reads the toasts' words
        studio.Toasts.Quiet = null;
        // ---- a switch Unity saved as 0 or 1 is a switch; an asset by its name; "set to" for a field the file hadn't set ----
        k.Run("set World/Oak.Shape.castShadows 1", Who.Script);
        // fields a converted file carries that Shape lacks (the command line refuses those; the file keeps them)
        void Extra(string field, Value v) { var o = k.Scene.FindPath("World/Oak"); k.Do(new SetField(k.ActiveScene, o.Id, o.GetComponent("Shape").Id, field, v), Who.Script); }
        Extra("landSound", Value.Of("sounds/jump.wav"));
        k.Run("select World/Oak", Who.Script);
        Run(10);
        if (!Shown("field Shape.castShadows")) Click("card Shape");
        Click("field Shape.castShadows");
        Expect.Equal("false", k.Run("get World/Oak.Shape.castShadows", Who.Check).Text, "castShadows saved as 1 is a switch: a click turns it off (a number field would take the focus)");
        Click("field Shape.landSound");
        Type("land");
        Expect.Equal("\"sounds/land.wav\"", k.Run("get World/Oak.Shape.landSound", Who.Check).Text, "an asset field takes a name: the project's file with that name");
        k.Run("set World/Oak.Transform.localScale (2, 2, 2)", Who.Script);   // yours would be quiet: running with Live edit on
        Run(2);
        Expect.Equal("Oak · scale set to 2, 2, 2", studio.Toasts.Latest, "a field the file hadn't set: \"set to\", not \"nothing →\"");
        Extra("fogGroundHeight", Value.Of(3));
        Run(2);
        Expect.Equal("Oak · fog ground height set to 3", studio.Toasts.Latest, "a field's name in words");

        // ---- an asset's list (the hour looks) opens large from the library's pane: rows, names, one file set each ----
        studio.LibraryAsset = "prefabs/Day Cycle.asset";
        studio.PinBottom = true;
        Run(5);
        Click("open large pane keys");
        Expect.That(studio.LargeAddress != null && Shown("large 1.hour") && Shown("large 1.look"), "the Day Cycle's keys open large as a table");
        Click("large 0.hour");
        Type("7");
        string Cycle() => File.ReadAllText(Path.Combine(dir, "prefabs", "Day Cycle.asset")).Replace(" ", "").Replace("\n", "").Replace("\r", "");
        Expect.That(Cycle().Contains("\"hour\":7,"), "an hour typed in its cell is set in the file: " + Cycle());
        Expect.Equal("Day Cycle · Keys: row 0 · Hour 6 → 7", studio.Toasts.Latest, "the toast says the row's change in words");
        Click("large 1.look");
        Type("Dawn");
        Expect.That(Cycle().Contains("{\"hour\":12.5,\"look\":\"prefabs/Dawn.asset\"}"), "a look typed by its name is the project's file with that name: " + Cycle());
        Expect.Equal("Day Cycle · Keys: row 1 · Look Noon → Dawn", studio.Toasts.Latest, "assets in the toast by their names");
        k.Run("undo", Who.Mouse);
        Run(5);
        Expect.That(Cycle().Contains("prefabs/Noon.asset"), "undo puts the look back");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null); Run(3);
        Expect.That(studio.LargeAddress == null && studio.PinBottom && studio.LibraryAsset == "prefabs/Day Cycle.asset", "Esc goes back to the asset's pane");

        // ---- a scattered item (a tree of a ScatterField: an item of its list, not an object) picked and moved alone ----
        Expect.That(k.Run("add World/Oak ScatterProbe", Who.Script).Ok, "a field of trees added");
        k.Run("set World/Oak.ScatterProbe.kinds [{\"name\": \"pine\"}]", Who.Script);   // no look yet: a 1 × 2 × 1 m box
        k.Run("set World/Oak.ScatterProbe.instances [{\"kind\": 0, \"position\": [0, 0, 30], \"rotation\": [0, 0, 0, 1], \"scale\": 1}, {\"kind\": 0, \"position\": [40, 0, 0], \"rotation\": [0, 0, 0, 1], \"scale\": 2}]", Who.Script);
        k.Run("select none", Who.Script);
        studio.PinBottom = false;   // the library closed: the view in front
        var oak = k.Scene.FindPath("World/Oak");
        var oakWorld = Placement.World(k.Scene, oak.Id);
        var tree = Vector3.Transform(new Vector3(40, 2, 0), oakWorld);   // item 1's middle (scale 2)
        studio.Camera.Pivot = tree - new Vector3(0, 1.5f, 0); studio.Camera.Distance = 14; studio.Camera.Yaw = 35; studio.Camera.Pitch = 20;
        Run(40);   // the library slides away
        var onScreen = studio.ScreenOf(tree) ?? throw new CheckFailed("the tree is behind the camera");
        d.Click(onScreen); Run(5);
        Expect.Equal("pine 1 in Oak", studio.PickedItemLabel, "a click on a scattered tree picks that one item");
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == oak.Id, "and selects its field's object (its card has the list)");
        var handle = studio.HandleOnScreen() ?? throw new CheckFailed("no handles on the picked tree");
        Expect.That(Vector2.Distance(handle, studio.ScreenOf(Vector3.Transform(new Vector3(40, 0, 0), oakWorld)) ?? default) < 3, "the handles stand on the tree's foot");
        studio.Frame(rest with { Pointer = handle }, c, null);
        studio.Frame(rest with { Pointer = handle, Pressed = true, Held = true }, c, null);
        for (int i = 1; i <= 10; i++) studio.Frame(rest with { Pointer = handle + new Vector2(8 * i, 0), Held = true }, c, null);
        studio.Frame(rest with { Pointer = handle + new Vector2(80, 0), Released = true }, c, null);
        Run(3);
        string items = k.Run("get World/Oak.ScatterProbe.instances", Who.Check).Text.Replace(" ", "");
        Expect.That(items.StartsWith("[{\"kind\":0,\"position\":[0,0,30],") && !items.Contains("\"position\":[40,0,0]"), "the drag moved item 1 and only it: " + items);
        var last = k.History.Timeline[^1].Label;
        Expect.That(last.Contains("instances[1].position"), "one set of the item, not of the list: " + last);
        Expect.That(studio.Toasts.Latest?.StartsWith("Oak · Instances: row 1 · Position 40, 0, 0 →", StringComparison.Ordinal) == true, "the toast: " + studio.Toasts.Latest);
        k.Run("undo", Who.Mouse); Run(3);
        Expect.That(k.Run("get World/Oak.ScatterProbe.instances", Who.Check).Text.Replace(" ", "").Contains("\"position\":[40,0,0]"), "undo puts the tree back");
        Expect.Equal("pine 1 in Oak", studio.PickedItemLabel, "and it stays picked");

        // ---- the picked tree in the inspector: "pine 1 in Oak", its kind, place, turn and size, typed in ----
        Expect.That(Shown("item position x") && Shown("item rotation y") && Shown("item scale") && !Shown("card Transform"),
            "the inspector shows the picked tree, not its field's object");
        Click("item rotation y");
        Type("90");
        string turned = k.Run("get World/Oak.ScatterProbe.instances", Who.Check).Text.Replace(" ", "");
        Expect.That(turned.Contains("\"rotation\":[0,0.707107,0,0.707107]"), "a turn typed in degrees is saved as the tree's quaternion: " + turned);
        Click("item scale");
        Type("3");
        Expect.That(k.Run("get World/Oak.ScatterProbe.instances", Who.Check).Text.Replace(" ", "").Contains("\"scale\":3}"), "its size typed in");
        Click("item back");
        Run(3);
        Expect.Equal(null, studio.PickedItemLabel, "Show Oak lets the tree go");
        Expect.That(!Shown("item position x"), "and the inspector goes back to the field's object");

        // ---- a tree picked by its look (trunk and crown: its mesh's bounds in the running game), not its collider ----
        var setKinds = k.Run("set World/Oak.ScatterProbe.kinds [{\"name\": \"oak\"}]", Who.Script);
        Expect.That(setKinds.Ok, "its kinds: " + setKinds.Text);
        k.Run("set World/Oak.ScatterProbe.instances [{\"kind\": 0, \"position\": [-40, 0, 0], \"rotation\": [0, 0, 0, 1], \"scale\": 1}]", Who.Script);
        Run(3);
        var probe = (ScatterProbe)k.Live.Active.Find(oak.Id).GetComponent(k.Scene.Get(oak.Id).GetComponent("ScatterProbe").Id);
        // a crown 2 to 6 m up, its points a thin spindle (a wide box round a narrow tree, as Bards' birches)
        var spindle = new Kettle.Render.Mesh { vertices = [new(0, 2, 0), new(0, 6, 0), new(-0.2f, 4, 0), new(0.2f, 4, 0), new(0, 4, -0.2f), new(0, 4, 0.2f)] };
        spindle.bounds = new Bounds(new Vector3(0, 4, 0), new Vector3(4, 4, 4));
        probe.kinds[0].lods = new[] { spindle };
        k.Run("select none", Who.Script); Run(3);
        var crown = Vector3.Transform(new Vector3(-40, 5.5f, 0), oakWorld);
        studio.Camera.Pivot = crown - new Vector3(0, 1.5f, 0); studio.Camera.Distance = 14;
        Run(5);
        d.Click(studio.ScreenOf(crown) ?? throw new CheckFailed("the crown is behind the camera")); Run(5);
        Expect.Equal("oak 0 in Oak", studio.PickedItemLabel, "a click on the crown, 5.5 m up, picks the tree (its look's box), where its 1 m collider stops at 2");
        var hug = studio.PickedItemBox ?? throw new CheckFailed("no box on screen for the picked tree");
        Expect.That(hug.W < hug.H * 0.3f, $"its box hugs the mesh's points, not its 4 m bounds: {hug.W:0} × {hug.H:0} px");
        studio.Dispose();
        Note.Add("Bards' Overworld in the studio: opened where its game starts, no grid over its own ground, 0/1 switches as switches, assets by name, field names in words, an asset's list open large, a scattered tree picked by its look, moved, and in the inspector");
    }
}
