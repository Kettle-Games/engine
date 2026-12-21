using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;

namespace Kettle.Checks;

/// <summary>A checks-only spawner for Meadow (the shipped Meadow has none): a bow on the Oak looses an Arrow, a cube
/// that an Arrow Flight script moves along +X.</summary>
public sealed class Bow : Behaviour
{
    protected override void Start()
    {
        var arrow = scene.Spawn("Arrow");
        arrow.transform.position = transform.position + new Vector3(0, 1, 0);
        var shape = arrow.AddComponent<Kettle.Render.Shape>();
        shape.mesh = "cube";
        arrow.transform.localScale = new Vector3(1.2f, 0.08f, 0.08f);
        arrow.AddComponent<ArrowFlight>();
    }
}

public sealed class ArrowFlight : Behaviour
{
    public float speed = 1.5f;
    protected override void Update() => transform.position += new Vector3(speed * Time.deltaTime, 0, 0);
}

static partial class EditorChecks
{
    /// <summary>R10Spawned in a running Meadow: a spawned Arrow selected has its tag and a dashed box that follows it as
    /// it flies, the inspector says who spawned it, and Position says what drives it.</summary>
    [Check("editor-spawned", Order = 57)]
    static void SpawnedArrow()
    {
        string dir = Paths.Scratch("editor-spawned");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        var live = new LiveBridge(k, r) { LiveObjectEvery = 0 };
        live.Start();
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus, SaveEditsByDefault = true };
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) studio.Frame(rest, c, null); }

        r.Paused = true;
        k.Run("add World/Oak Bow", Who.Script);
        r.Step(1);
        Entity arrow = null;
        foreach (var e in live.Active.roots) if (e.name == "Arrow") arrow = e;
        Expect.That(arrow != null && arrow.spawnedAt >= 0, "the Bow on the Oak spawned an Arrow");
        k.Run("select #" + arrow.id, Who.Script);
        studio.Frame(rest with { Down = ViewKeys.H, Hit = ViewKeys.H }, c, null);
        Run(5);
        var first = studio.SpawnedShown;
        Expect.That(first is { tag: "Arrow · spawned" }, $"the selected Arrow: its tag in the view ({first?.tag})");
        Expect.That(studio.InspectorSubtitle?.StartsWith("spawned at ") == true && studio.InspectorSubtitle.EndsWith(" by Oak"),
            $"the inspector: who spawned it (\"{studio.InspectorSubtitle}\")");
        var x0 = arrow.transform.position.X;
        r.Step(30);
        Run(5);
        var second = studio.SpawnedShown;
        Expect.That(arrow.transform.position.X > x0 + 0.5f && second != null && Vector2.Distance(second.Value.box.Center, first.Value.box.Center) > 2
                    && studio.ScreenOf(arrow.transform.position) is { } at && second.Value.box.Contains(at),
            $"flying: the dashed box follows it ({first?.box} → {second?.box})");
        var t = live.LiveObject(arrow.id)?.GetComponent("Transform");
        var driven = t == null ? null : studio.NowFields.GetValueOrDefault((t.Id, "localPosition"));
        Expect.That(driven?.Driver == "Arrow Flight", $"Position: driven by Arrow Flight ({driven?.Driver})");
        studio.Dispose();
        Note.Add($"a spawned Arrow: \"{first?.tag}\", \"{studio.InspectorSubtitle}\", its box moving with it, Position driven by {driven?.Driver}");
    }
}
