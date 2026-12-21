using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>Presence in the new shell (docs/EditorLook.md "The shell (decided 2026-12-19)"), through a real session:
/// three people (one an agent) share one Meadow; the studio is one of them.</summary>
static partial class EditorChecks
{
    [Check("editor-presence", Order = 56)]
    static void Presence()
    {
        using var room = new SessionChecks.Room("presence");
        var me = room.Join("Andrew", Role.Editor);
        var mira = room.Join("Mira", Role.Editor);
        var agent = room.Join("Helper", Role.Agent);
        var k = me.Kernel;
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus };
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames, ShellInput? input = null) { for (int i = 0; i < frames; i++) { studio.Frame(input ?? rest, c, null); room.Settle(); } }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        bool Shown(string id) => studio.Find(id) != null;
        void Click(string id) { d.Click(At(id).Center); room.Settle(); Run(20); }
        var people = studio.People;
        people.ShareEveryMs = 0;

        // ---- who's here: the pill at the top right, everyone in the menu ----
        Run(10);
        Expect.Equal(3, people.All.Count, "you, Mira and the agent");
        var miraP = people.Find("Mira");
        var helper = people.Find("Helper");
        Expect.That(miraP != null && !miraP.Agent && helper is { Agent: true, Initials: "AI" }, "Mira, and the agent marked as one");
        Expect.That(miraP.Colour != people.You.Colour && helper.Colour == Versions.AgentBlue, "each in their own colour; agents blue");
        var faces = At("people");
        float m = FocusChrome.Margin;
        Expect.That(faces.X > At("session panel").Right && faces.Right < At("history").X && faces.Y < m + FocusChrome.Head && !Shown("invite"),
            $"the faces in the session corner, between its toggle and History; no invite circle with others here ({faces})");
        Click("people");
        Expect.That(Shown("person Mira") && Shown("person Helper") && Shown("copy link"), "the menu: Follow for Mira, Watch for the agent, the link");
        var menu = At("people menu");
        Expect.That(menu.W == 300 && At("copy link").X < At("invite by name").X && At("invite by name").Right < At("follow someone").X
                    && At("copy link").Y > At("person Helper").Bottom && menu.Right <= 1280 - m,
            $"People and sharing: 300 wide, a row a person, then Copy invite link, Invite by name, Follow… ({menu})");
        Click("invite by name");
        Expect.That(Shown("invite name") && !Shown("invite by name"), "Invite by name asks for the name");
        studio.Frame(rest with { Typed = "Bo" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        Expect.That(studio.Toasts.Latest?.Contains("takes no invites", StringComparison.Ordinal) == true,
            $"the session's answer comes back as a toast: this room isn't a kettle serve session (\"{studio.Toasts.Latest}\")");
        Click("follow someone");
        Expect.That(people.Following == people.Find("Mira"), "Follow…: the one other person here (the agent is watched, not followed)");
        people.Following = null;
        Run(5);
        Click("people");

        // ---- their presence comes in: selection, pointer, what they're doing, the value being edited ----
        mira.Kernel.Run("select World/Oak", Who.Check);
        var oak = mira.Kernel.Selection.Selected[0];
        var transform = mira.Kernel.Scene.Get(oak).GetComponent("Transform").Id;
        mira.Present(Value.Object(("pivot", Value.Of(new Vector3(3, 0, 2))), ("yaw", Value.Of(120)), ("pitch", Value.Of(40)), ("distance", Value.Of(9)),
            ("pointer", Value.Of(new Vector3(2, 0, 4))), ("doing", Value.Of("moving")), ("scene", Value.Of(k.ActiveScene)),
            ("editing", Value.Object(("object", Value.Of(oak.ToString())), ("component", Value.Of(transform.ToString())), ("field", Value.Of("localPosition"))))));
        room.Settle();
        Run(5);
        Expect.That(miraP.Selection.Contains(oak) && miraP.Pointer == new Vector3(2, 0, 2 + 2) && miraP.Doing == "moving", "Mira's selection, pointer and doing");
        Expect.That(people.SelectedBy(oak) == miraP && people.EditingAt(oak, transform, "localPosition") == miraP, "who has the Oak, who's editing its position");
        Expect.Equal("Oak · Mira", miraP.SelectionTag(oak, "Oak"), "her tag in the world");
        Expect.That(people.LineOf(miraP).EndsWith("· moving", StringComparison.Ordinal), $"her line in the menu ({people.LineOf(miraP)})");
        // the same through Present's own members (an older editor's, above, ride inside "camera"); an agent may name the
        // component by its type
        mira.Present(Value.Object(("pivot", Value.Of(new Vector3(3, 0, 2))), ("yaw", Value.Of(120)), ("pitch", Value.Of(40)), ("distance", Value.Of(9))),
            pointer: Value.Of(new Vector3(1, 0, 1)), editing: SessionClient.Editing(oak, "Transform", "localScale"), scene: k.ActiveScene, mode: "edit", doing: "scaling");
        room.Settle();
        Run(5);
        Expect.That(miraP.Pointer == new Vector3(1, 0, 1) && miraP.Doing == "scaling" && !miraP.Playing && people.EditingAt(oak, transform, "localScale") == miraP && miraP.HasView,
            "Present's pointer, editing (by type), mode and doing");
        mira.Present(Value.Object(("pivot", Value.Of(new Vector3(3, 0, 2))), ("yaw", Value.Of(120)), ("pitch", Value.Of(40)), ("distance", Value.Of(9))),
            pointer: Value.Of(new Vector3(2, 0, 4)), editing: SessionClient.Editing(oak, transform.ToString(), "localPosition"), scene: k.ActiveScene, mode: "edit", doing: "moving");
        room.Settle();
        Run(5);

        // ---- follow: your camera takes hers until you stop (Stop, Esc or moving it yourself) ----
        Click("person Mira");
        Expect.That(people.Following == miraP && Shown("stop following"), "Follow: the bar at the top centre");
        Expect.That(Vector3.Distance(studio.Camera.Pivot, new Vector3(3, 0, 2)) < 0.01f && MathF.Abs(studio.Camera.Yaw - 120) < 0.01f, $"the camera is hers ({studio.Camera.Pivot}, {studio.Camera.Yaw}, {studio.Camera.Pitch})");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(5);
        Expect.That(people.Following == null && !Shown("stop following"), "Esc stops following");

        // ---- your presence goes out ----
        k.Run("select World/Ground", Who.Check);
        Run(20);
        var mine = mira.Presence["Andrew"];
        Expect.That(mine.Get("selection").Items.Any(v => v.AsString == k.Selection.Selected[0].ToString()), "Mira sees your selection");
        Expect.That(mine.Get("camera").Get("pivot") is { Kind: ValueKind.Array }, "and your camera: " + mine.ToJson());
        Expect.That(mine.Get("mode")?.AsString == "edit" && mine.Get("scene")?.AsString == k.ActiveScene && mine.Get("camera").Get("pointer") == null,
            "through Present's own members (mode, scene), not inside the camera: " + mine.ToJson());
        // the docked layout (every panel: a headless script's default) shares where you look, as the focus one does
        studio.Panels = PanelMode.All;
        var pivotWas = studio.Camera.Pivot;
        studio.Camera.Pivot = new Vector3(7, 1, -5);
        Run(20);
        Expect.That(mira.Presence["Andrew"].Get("camera")?.Get("pivot") is { Kind: ValueKind.Array } dockedPivot && dockedPivot.TryVector3(out var dp) && Vector3.Distance(dp, new Vector3(7, 1, -5)) < 0.1f,
            "docked: Mira sees where you look: " + mira.Presence["Andrew"].ToJson());
        studio.Camera.Pivot = pivotWas;
        studio.Panels = PanelMode.Focus;
        Run(20);

        // ---- her change comes with Put back; History names her ----
        var before = Pos(k, oak);
        room.Ok("Mira", "set World/Oak.Transform.localPosition [7, 0, 2]");
        Run(5);
        Expect.That(Pos(k, oak) == new Vector3(7, 0, 2) && Shown("put back"), "her move arrives, with Put back");
        Click("history");
        Expect.That(studio.Versions.Rows.Any(r => r.Who1 == "Mira" && r.What.StartsWith("moved Oak", StringComparison.Ordinal)), "History: \"Mira moved Oak …\"");
        Click("history");
        Click("put back");
        room.Settle();
        Run(5);
        Expect.That(Pos(k, oak) == before, $"Put back reverts her move ({Pos(k, oak)})");

        // ---- the agent's area: what it has in hand, dashed, with what it's doing ----
        agent.Kernel.Run("select World/Oak World/Ground", Who.Check);
        agent.Present(Value.Object(("doing", Value.Of("scattering flowers")), ("progress", Value.Of(0.62)), ("scene", Value.Of(k.ActiveScene))));
        room.Settle();
        Run(5);
        Expect.That(helper.Selection.Count == 2 && helper.Doing == "scattering flowers" && Shown("stop agent"), "the agent's area and its bar");
        agent.Kernel.Run("select none", Who.Check);
        agent.Present(area: Value.Object(("min", Value.Vector(-2, 0, -2)), ("max", Value.Vector(2, 2, 2))), scene: k.ActiveScene, mode: "edit",
            doing: "scattering flowers", progress: 0.62);
        room.Settle();
        Run(5);
        Expect.That(helper.HasBox && helper.BoxMax == new Vector3(2, 2, 2) && helper.Selection.Count == 0 && MathF.Abs(helper.Progress - 0.62f) < 1e-4f && Shown("stop agent"),
            "an agent's area as a box in the world, with its bar");
        agent.Present(area: Value.Array(Value.Of(oak.ToString())), scene: k.ActiveScene, doing: "scattering flowers", progress: 0.7);
        room.Settle();
        Run(5);
        Expect.That(!helper.HasBox && helper.Area.Count == 1 && helper.Area[0] == oak && Shown("stop agent"), "or as the objects it works on");
        Click("stop agent");
        room.Settle();
        Run(5);
        Expect.That(!helper.Online && !Shown("stop agent"), $"Stop sends the agent away (you're {k.Session.Role})");

        // ---- someone leaving drops their marks ----
        mira.Leave();
        room.People.Remove("Mira");
        mira.Kernel.Dispose();
        mira.Dispose();
        room.Settle();
        Run(5);
        Expect.That(!miraP.Online && people.SelectedBy(oak) != miraP, "gone: no more marks");

        // a steady frame in a session allocates nothing much
        long bytes = Steady(studio, c, rest);
        Expect.That(bytes < 512, $"in a session: {bytes} B a frame");
        studio.Dispose();
        Note.Add("faces in the session corner and the menu, others' selections, pointers and edits, follow, Put back, an agent's area; through a real session");
    }

    static Vector3 Pos(Kernel.Kernel k, ObjectId id)
    {
        k.Scene.Get(id).GetComponent("Transform").Get("localPosition").TryVector3(out var p);
        return p;
    }
}
