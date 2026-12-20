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
static partial class EditorChecks
{
    [Check("editor-bards-pass", Order = 56)]
    static void BardsPass()
    {
        string dir = Paths.Scratch("bards-pass");
        KernelChecks.CopyMeadow(dir);
        File.WriteAllText(Path.Combine(dir, "scenes", "far.scene.json"), """
            {"kettle": "scene", "version": 2, "name": "Far", "objects": [
              {"$id": "4661720000000001", "name": "Overworld Terrain", "components": [{"$type": "Transform", "$id": "4661720000000011", "localPosition": [-1200, 0, -1200]}, {"$type": "Terrain", "$id": "4661720000000012"}]},
              {"$id": "4661720000000002", "name": "Player Spawn", "components": [{"$type": "Transform", "$id": "4661720000000021", "localPosition": [300, 40, -200]}, {"$type": "PlayerSpawnPoint", "$id": "4661720000000022"}]}
            ]}
            """);
        using var k = Kernel.Kernel.Open(dir);
        var runtime = new Runtime { Deterministic = true };
        runtime.Types.Register(typeof(Kettle.Render.Shape).Assembly);   // Shape's castShadows is a bool
        new LiveBridge(k, runtime).Start();
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus };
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

        // ---- a switch Unity saved as 0 or 1 is a switch; an asset by its name; "set to" for a field the file hadn't set ----
        k.Run("set World/Oak.Shape.castShadows 1", Who.Script);
        k.Run("set World/Oak.Shape.landSound \"sounds/jump.wav\"", Who.Script);
        k.Run("select World/Oak", Who.Script);
        Run(10);
        if (!Shown("field Shape.castShadows")) Click("card Shape");
        Click("field Shape.castShadows");
        Expect.Equal("false", k.Run("get World/Oak.Shape.castShadows", Who.Check).Text, "castShadows saved as 1 is a switch: a click turns it off (a number field would take the focus)");
        Click("field Shape.landSound");
        Type("land");
        Expect.Equal("\"sounds/land.wav\"", k.Run("get World/Oak.Shape.landSound", Who.Check).Text, "an asset field takes a name: the project's file with that name");
        k.Run("set World/Oak.Transform.localScale (2, 2, 2)", Who.Mouse);
        Run(2);
        Expect.Equal("Oak - scale set to 2, 2, 2", studio.Toasts.Latest, "a field the file hadn't set: \"set to\", not \"nothing ->\"");
        k.Run("set World/Oak.Shape.fogGroundHeight 3", Who.Mouse);
        Run(2);
        Expect.Equal("Oak - fog ground height set to 3", studio.Toasts.Latest, "a field's name in words");
        studio.Dispose();
        Note.Add("Bards' Overworld in the studio: opened where its game starts, no grid over its own ground, 0/1 switches as switches, assets by name, field names in words");
    }
}
