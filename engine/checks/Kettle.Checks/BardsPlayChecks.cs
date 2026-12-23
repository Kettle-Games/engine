using System.Numerics;
using System.Reflection;
using Kettle.Pipeline;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 13 end to end: the converted Bards (bards-convert's output) played with its own scripts, as the
/// player runs it: the rewritten scripts compiled, every module registered, the menu scene loaded and stepped. Then
/// Bards' core loop through its own input (keys and mouse as the player reads them): walking, climbing, the caravan
/// screen to take out an instrument, notes on the note wheel and a song's loop, dusk into night, the horse and caravan,
/// and the castle town, where Tab listens to a muse. It reports the list of problems the game hits, so the port's
/// runtime gaps are visible here (with stacks) rather than only in a built player's log; with a GPU here it keeps
/// pictures of the notes, the dusk and the town in the converted project's shots/ folder.</summary>
static partial class BardsPlayChecks
{
    [Check("bards-play", Order = 49, Slow = true)]
    static void BardsPlay()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        var project = Kettle.Project.Load(root);
        Kettle.Render.ShaderMap.Load(root);   // Bards' shader names, before its scenes and scripts use them
        var refs = new[]
        {
            typeof(Behaviour).Assembly, typeof(Shape).Assembly, typeof(Kettle.Physics.Collider).Assembly, typeof(Kettle.Audio.AudioSource).Assembly,
            typeof(InputRecording).Assembly, typeof(Kettle.Platform.PlatformInfo).Assembly, typeof(Kettle.Net.NetworkObject).Assembly, typeof(Kettle.Animation.Animator).Assembly,
            typeof(Kettle.Terrain.Terrain).Assembly, typeof(Kettle.GameUI.Ui).Assembly, typeof(Kettle.GameUI.GameUiModule).Assembly, typeof(Kettle.XR.XrOrigin).Assembly,
        }.Select(a => a.Location);
        using var host = new ScriptHost(project.PathOf(project.Scripts), "Bards.Scripts", refs,
            plugins: project.Plugins == null ? null : project.PathOf(project.Plugins));
        var scripts = host.Load();
        Expect.That(scripts != null, "the converted scripts compile: " + string.Join("; ", host.Errors.Take(5)));

        var log = new List<string>();   // the problems with the stack frames the runtime logs beside them
        Action<string, string> written = (level, line) => { lock (log) log.Add(line); };
        Log.Written += written;
        try { Report(Play(project, root, scripts, log)); }
        finally
        {
            Log.Written -= written;
            lock (log) File.WriteAllLines(Path.Combine(root, "play-problems.txt"), log.Where(l => !l.Contains(": CS0")));   // a failure's steps too
        }
    }

    /// <summary>What a playthrough found.</summary>
    sealed class Played
    {
        public int Types, Objects, WorldObjects, WorldProblems;
        public float Walked, Climbed, Rode;
        public string Music = "", Dusk = "", Town = "", Off = "";
        public IReadOnlyList<string> Problems = [];
    }

    static void Report(Played p)
    {
        var problems = p.Problems;
        var faults = problems.Where(p => p.Contains(" threw in ")).ToList();
        Note.Add($"{p.Types} script types; the menu: {p.Objects} objects; Play Offline: the Overworld, {p.WorldObjects} objects, W walks the bard {p.Walked:F1} m, Shift+W climbs a wall {p.Climbed:F1} m; music: {p.Music}; {p.Off}; {p.Dusk}; E hitches a caravan to a horse and mounts it, W rides it {p.Rode:F1} m with the caravan in tow; off it, the bard {p.Town}; {problems.Count} problems ({p.WorldProblems} in the Overworld; {faults.Count} scripts threw; {problems.Count(p => p.Contains("no public field"))} saved fields with nowhere to go, {problems.Count(p => p.Contains("isn't a field of the script"))} left from older scripts), listed in play-problems.txt");
        foreach (var f in faults.Take(3)) Note.Add(f);
    }

    static Played Play(Kettle.Project project, string root, Assembly scripts, List<string> log)
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        using var physics = Kettle.Physics.PhysicsModule.Register(r, simulate: Kettle.Physics.PhysicsModule.Available, projectRoot: root);
        Kettle.Net.NetModule.Register(r);
        Kettle.Animation.AnimationModule.Register(r);
        Kettle.Terrain.TerrainModule.Register(r, root);
        Kettle.InputSystem.InputActionAsset.LoadAll(root);
        var ui = Kettle.GameUI.GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = 1280; ui.Height = 720;
        using var audio = Kettle.Audio.AudioModule.Register(r, root, offline: true);   // as the headless player does
        using var done = r;   // let go first (scenes unloaded, not Current), then audio and physics
        string streaming = Application.streamingAssetsPath;
        Application.streamingAssetsPath = Path.Combine(root, "StreamingAssets");
        var keep = new List<IDisposable>();
        shoot = Shooter(r, ui, root, keep);
        try { return Run(project, root, scripts, log, r, audio); }
        finally
        {
            shoot = null;
            for (int i = keep.Count - 1; i >= 0; i--) keep[i].Dispose();
            Application.streamingAssetsPath = streaming;
            // the game ends: every scene unloaded, so Bards' scripts take their hooks off the engine's static events
            // (render callbacks, scene events) in OnDisable, as they do when Unity quits, and later checks don't run them
            for (int i = r.Scenes.Count - 1; i >= 0; i--) r.Unload(r.Scenes[i]);
        }
    }

    static Played Run(Kettle.Project project, string root, Assembly scripts, List<string> log, Runtime r, Kettle.Audio.AudioSystem audio)
    {
        var p = new Played { Types = r.Types.Register(scripts) };
        r.ReadFile = path => File.Exists(Path.Combine(root, path)) ? File.ReadAllBytes(Path.Combine(root, path)) : null;
        r.FindPrefab = path => File.Exists(Path.Combine(root, path)) ? SceneFormat.Load(Path.Combine(root, path)) : null;
        Resources.Loader = r.Resource;
        r.FindScene = name =>
        {
            string path = project.Scenes.FirstOrDefault(p => p == name || Runtime.SceneName(p) == name);
            return path == null ? null : (path, SceneFormat.Load(Path.Combine(root, path)));
        };
        r.Boot(null);
        r.InitializeOnLoad(scripts);
        var menu = r.Load(SceneFormat.Load(Path.Combine(root, project.StartScene)), project.StartScene);
        for (int i = 0; i < 120; i++) r.Step();
        p.Objects = menu.Count;
        int menuProblems = r.Problems.Count;
        lock (log) log.Add("---- Play Offline: the Overworld ----");

        // Play Offline, as the menu's button does: the session controller loads the game scene with no session
        var session = r.Scenes.SelectMany(sc => sc.Entities).Select(e => e.GetComponents<Behaviour>().FirstOrDefault(b => b.GetType().Name == "SessionController"))
            .FirstOrDefault(b => b != null);
        Expect.That(session != null, "the menu has a SessionController");
        session.GetType().GetMethod("PlayOffline")!.Invoke(session, [null]);
        for (int i = 0; i < 10 && SceneManager.GetActiveScene()?.name != "Overworld"; i++) r.Step();
        var world = SceneManager.GetActiveScene();
        Expect.Equal("Overworld", world?.name, "Play Offline loads the Overworld");
        for (int i = 0; i < 120; i++) r.Step();
        p.WorldObjects = world.Count;
        // the ground fog's data: its mist map as a picture (rows as Unity keeps them) and the terrain's heights as floats
        var fog = All(r, "GroundFog").FirstOrDefault() ?? throw new CheckFailed("the Overworld has its GroundFog");
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var mist = fog.GetType().GetField("mistMap", Any)?.GetValue(fog) as Texture2D;
        Expect.That(mist is { width: 512, height: 512 }, $"GroundFog's mistMap loads as a Texture2D ({mist?.width}×{mist?.height})");
        var heights = Kettle.Terrain.Terrain.activeTerrain?.terrainData?.heightmapTexture as Kettle.Render.FloatTexture;
        Expect.That(heights != null && heights.values.Max() is > 0 and < 0.5f, $"the terrain's heightmapTexture for the fog (highest {heights?.values.Max()})");
        var ground = Kettle.Terrain.Terrain.activeTerrain?.terrainData?.terrainLayers.FirstOrDefault();
        Expect.That(ground?.diffuseTexture is { width: > 0 } && ground.tileSize.X == 2400,
            $"the terrain's layer, its picture loaded (the world map's picture; {ground?.diffuseTexture?.width}×{ground?.diffuseTexture?.height}, tiled {ground?.tileSize})");

        // walking: W held for two seconds, read as the player reads the keyboard; the bard goes forward on the ground
        var bard = r.Scenes.SelectMany(sc => sc.Entities).Select(e => e.GetComponents<Behaviour>().FirstOrDefault(b => b.GetType().Name == "PlayerController"))
            .FirstOrDefault(b => b != null);
        Expect.That(bard != null, "a PlayerController in the Overworld");
        // the body the controller drives (Bards keeps it on "Player View", beside the controller's object)
        var body = (bard.GetType().GetProperty("Body")?.GetValue(bard) as Kettle.Physics.Rigidbody)?.transform ?? bard.transform;
        var start = body.position;
        Kettle.Platform.Keyboard.Hold(26, true);   // W
        try { for (int i = 0; i < 120; i++) { InputDevices.Read(); r.Step(); } }
        finally { Kettle.Platform.Keyboard.ReleaseHeld(); InputDevices.Read(); }
        var end = body.position;
        float walked = p.Walked = new Vector2(end.X - start.X, end.Z - start.Z).Length();
        lock (log) log.Add($"---- walked {walked:F2} m: {start} → {end} ----");
        Expect.That(walked > 4, $"holding W walks the bard (its pace is 3.5 m/s) ({start} → {end})");
        Expect.That(MathF.Abs(end.Y - start.Y) < 3, $"on the ground, not through it or flung ({start.Y:F2} → {end.Y:F2})");

        p.Climbed = Climb(r, bard, body, log);
        p.Music = Music(r, audio, bard, body, log);
        p.Dusk = Dusk(r, bard, log);
        StopSong(r, bard, log);
        p.Off = OffInBards(r, bard, log);
        p.Rode = Ride(r, bard, body, log);
        p.Town = Town(r, audio, bard, body, log);
        p.Problems = r.Problems.ToList();
        p.WorldProblems = p.Problems.Count - menuProblems;
        return p;
    }

    /// <summary>Riding, as a player does it. The bard stands at the nearest caravan's coupler and presses E (Interact: attach
    /// mode), then at the nearest horse's hitch and presses E (the caravan hitches behind it). Then E beside the horse
    /// mounts it, and W held for three seconds rides it on, the caravan trailing. Returns how far the horse went.</summary>
    static float Ride(Runtime r, Behaviour bard, Transform body, List<string> log)
    {
        var horses = All(r, "Horse");
        Expect.That(horses.Count > 0, "the Overworld has horses");
        var horse = horses.OrderBy(h => Vector3.DistanceSquared(h.transform.position, body.position)).First();
        var root = bard.transform.root;
        var interactor = root.GetComponentsInChildren<Behaviour>(true).FirstOrDefault(b => b.GetType().Name == "PlayerInteractor");
        var rider = root.GetComponentsInChildren<Behaviour>(true).FirstOrDefault(b => b.GetType().Name == "HorseRider");
        Expect.That(rider != null && interactor != null, "the player has a HorseRider and a PlayerInteractor");
        object Get(object o, string name) => o?.GetType().GetProperty(name)?.GetValue(o);
        string Facing() => (Get(interactor, "Current") as Behaviour) is { } c ? $"{c.GetType().Name} on {c.name}" : "nothing";

        // hitching: E at the caravan's coupler, then E at the horse's hitch
        var caravan = All(r, "Caravan").OrderBy(c => Vector3.DistanceSquared(c.transform.position, horse.transform.position)).FirstOrDefault();
        Expect.That(caravan != null, "the Overworld has a caravan");
        var coupler = (Get(caravan, "Coupler") as Behaviour)!.transform;
        StandBy(r, body, coupler.position, caravan.transform.rotation * Vector3.UnitZ, 1.0f);
        string facing = Facing();
        Press(r, 8);   // E
        lock (log) log.Add($"---- E at {caravan.name}'s coupler (facing {facing}): attaching {Get(Get(interactor, "Hitcher"), "Attaching") != null} ----");
        Expect.That(Get(Get(interactor, "Hitcher"), "Attaching") == caravan, $"E at the coupler starts hitching {caravan.name} (facing {facing})");
        var hitch = horse.transform.Find("Hitch");
        StandBy(r, body, hitch.position, -(horse.transform.rotation * Vector3.UnitZ), 1.0f);
        facing = Facing();
        Press(r, 8);
        for (int i = 0; i < 10; i++) r.Step();
        var point = Get(caravan, "AttachedTo") as Behaviour;
        lock (log) log.Add($"---- E at {horse.name}'s hitch (facing {facing}): {caravan.name} on {point?.name ?? "nothing"} at {caravan.transform.position} ----");
        Expect.That(point != null && point.transform.parent == horse.transform, $"E at the horse's hitch hitches {caravan.name} to it (facing {facing})");

        // mounting: E beside the horse
        bool Riding() => Get(rider, "IsRiding") is true;
        StandBy(r, body, horse.transform.position, horse.transform.rotation * -Vector3.UnitX, 1.6f);
        facing = Facing();
        Press(r, 8);
        // the camera never goes into the caravan (Bards lets the horse and caravan not block the rider's view, so
        // nothing pulls it out): the caravan's drawn box, shrunk 10 cm, against the camera each frame
        int inside = 0; string firstInside = null;
        string Box()
        {
            var rs = caravan.GetComponentsInChildren<Renderer>(false);
            if (rs.Length == 0) return "none";
            var b = rs[0].bounds;
            foreach (var mr in rs) { b.Encapsulate(mr.bounds); }
            return $"{b.min}..{b.max} ({rs.Length} renderers)";
        }
        void CameraOutside(string when)
        {
            if (Camera.main is not { } cam) return;
            var p = cam.transform.position;
            foreach (var mr in caravan.GetComponentsInChildren<Renderer>(false))
            {
                var b = mr.bounds;
                if (p.X > b.min.X + 0.1f && p.Y > b.min.Y + 0.1f && p.Z > b.min.Z + 0.1f && p.X < b.max.X - 0.1f && p.Y < b.max.Y - 0.1f && p.Z < b.max.Z - 0.1f)
                {
                    inside++;
                    firstInside ??= $"{when} frame {r.Frame}: camera at {p} inside {mr.name} {b.min}..{b.max}; bard at {body.position}, horse {horse.transform.position}, riding {Riding()}, busy {Get(rider, "IsBusy")}";
                    return;
                }
            }
        }
        for (int i = 0; i < 120 && !Riding(); i++) { InputDevices.Read(); r.Step(); CameraOutside("mounting"); }
        for (int i = 0; i < 60; i++) { InputDevices.Read(); r.Step(); CameraOutside("mounted"); }
        lock (log) log.Add($"---- E by {horse.name} (facing {facing}): riding {Riding()}, bard at {body.position}, horse at {horse.transform.position} ----");
        Expect.That(Riding(), $"E beside {horse.name} mounts it (facing {facing})");

        // riding: W, the caravan trailing
        var start = horse.transform.position;
        var cartStart = caravan.transform.position;
        float Reach() { var d = hitch.position - caravan.transform.position; return new Vector2(d.X, d.Z).Length(); }
        float reachStart = Reach();
        Kettle.Platform.Keyboard.Hold(26, true);   // W
        try { for (int i = 0; i < 180; i++) { InputDevices.Read(); r.Step(); CameraOutside("riding"); } }
        finally { Kettle.Platform.Keyboard.ReleaseHeld(); InputDevices.Read(); }
        var end = horse.transform.position;
        var cartEnd = caravan.transform.position;
        float rode = new Vector2(end.X - start.X, end.Z - start.Z).Length();
        float pulled = new Vector2(cartEnd.X - cartStart.X, cartEnd.Z - cartStart.Z).Length();
        lock (log) log.Add($"---- rode {rode:F2} m: {start} → {end}; bard at {body.position}; {caravan.name} pulled {pulled:F2} m to {cartEnd}, {Reach():F2} m behind the hitch (was {reachStart:F2}) ----");
        Expect.That(rode > 4, $"holding W rides the horse on ({start} → {end})");
        Expect.That(Vector3.Distance(body.position, end) < 4, $"the bard stays in the saddle (bard {body.position}, horse {end})");
        Expect.That(pulled > rode * 0.7f, $"the caravan trails the horse ({pulled:F2} m for the horse's {rode:F2} m)");
        lock (log) log.Add($"---- camera at {Camera.main?.transform.position}, looking {Camera.main?.transform.forward}; {caravan.name}'s box {Box()}; camera inside {caravan.name} in {inside} frames{(firstInside != null ? ": first " + firstInside : "")} ----");
        Expect.That(inside == 0, $"the camera stays out of the caravan (in it {inside} frames; first {firstInside})");
        Expect.That(MathF.Abs(Reach() - reachStart) < 0.2f, $"the caravan keeps its tongue's reach behind the hitch ({reachStart:F2} → {Reach():F2} m)");
        return rode;
    }

    /// <summary>Climbing, as a player does it: the bard stands before the nearest wall that faces the camera, then holds
    /// Shift (Dash, which is also Climb) and W (into the wall, as the camera sees it) for three seconds. Bards' climbing
    /// grabs on and goes up. Returns how high the bard got; it lets go and drops after.</summary>
    static float Climb(Runtime r, Behaviour bard, Transform body, List<string> log)
    {
        var cam = Camera.main;
        Expect.That(cam != null, "the Overworld has a main camera");
        var camForward = cam.transform.rotation * Vector3.UnitZ;
        camForward.Y = 0;
        camForward = Vector3.Normalize(camForward);
        // walls: tall boxes and meshes named as Bards' walls; the face the camera looks at, found with a ray along its forward
        var hits = new Kettle.Physics.RaycastHit[16];
        (Kettle.Physics.Collider wall, Vector3 point)? best = null;
        float bestDistance = float.MaxValue;
        foreach (var c in r.Scenes.SelectMany(sc => sc.Entities).Where(e => e.name is "Tower Wall" or "Ruin Wall" or "Wall")
                     .SelectMany(e => e.GetComponents<Kettle.Physics.Collider>()))
        {
            if (!c.enabled || c.isTrigger) continue;
            var b = c.bounds;
            if (b.size.Y < 3f) continue;
            var aim = new Vector3(b.center.X, b.min.Y + 1.2f, b.center.Z) - camForward * (b.extents.Length() + 2);
            int n = Kettle.Physics.Physics.RaycastNonAlloc(aim, camForward, hits, b.extents.Length() * 2 + 4);
            var hit = hits.Take(n).Where(h => h.collider == c).OrderBy(h => h.distance).FirstOrDefault();
            if (hit.collider == null || Vector3.Dot(hit.normal, camForward) > -0.9f) continue;
            float d = Vector3.Distance(hit.point, body.position);
            if (d < bestDistance) { bestDistance = d; best = (c, hit.point); }
        }
        Expect.That(best != null, "a wall facing the camera");
        var (wallCollider, face) = best!.Value;
        StandBy(r, body, face, -camForward, 0.6f);
        var climb = bard.transform.root.GetComponentsInChildren<Behaviour>(true).FirstOrDefault(b => b.GetType().Name == "ClimbState");
        Expect.That(climb != null, "the player has a ClimbState");
        bool Climbing() => climb!.GetType().GetProperty("IsClimbing")!.GetValue(climb) is true;
        var start = body.position;
        float top = start.Y;
        bool grabbed = false;
        Kettle.Platform.Keyboard.Hold(225, true);   // left Shift
        Kettle.Platform.Keyboard.Hold(26, true);    // W
        try
        {
            for (int i = 0; i < 180; i++)
            {
                InputDevices.Read(); r.Step();
                grabbed |= Climbing();
                top = MathF.Max(top, body.position.Y);
            }
        }
        finally { Kettle.Platform.Keyboard.ReleaseHeld(); InputDevices.Read(); }
        float climbed = top - start.Y;
        lock (log) log.Add($"---- climbing {wallCollider.name} ({wallCollider.bounds.size.Y:F1} m tall) from {start}: grabbed {grabbed}, {climbed:F2} m up, now at {body.position}, climbing {Climbing()} ----");
        for (int i = 0; i < 90; i++) { InputDevices.Read(); r.Step(); }   // let go: it drops or stands on top
        Expect.That(grabbed, $"Shift+W into {wallCollider.name} grabs on");
        Expect.That(climbed > 2f, $"and climbs it ({climbed:F2} m in 3 s)");
        return climbed;
    }

    static List<Behaviour> All(Runtime r, string type) =>
        r.Scenes.SelectMany(sc => sc.Entities).SelectMany(e => e.GetComponents<Behaviour>()).Where(b => b.GetType().Name == type).ToList();

    /// <summary>Puts the bard <paramref name="distance"/> from <paramref name="target"/> along <paramref name="from"/> (flat),
    /// facing it, dropped onto the ground there, and lets it settle.</summary>
    static void StandBy(Runtime r, Transform body, Vector3 target, Vector3 from, float distance)
    {
        from.Y = 0;
        from = Vector3.Normalize(from);
        var stand = target + from * distance;
        var hits = new Kettle.Physics.RaycastHit[16];
        int n = Kettle.Physics.Physics.RaycastNonAlloc(new Vector3(stand.X, target.Y + 5, stand.Z), -Vector3.UnitY, hits, 20f);
        float ground = hits.Take(n).Where(h => h.collider != null && h.collider.name.Contains("Terrain")).Select(h => h.point.Y).DefaultIfEmpty(target.Y).Max();
        stand.Y = ground + 0.3f;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-from.X, -from.Z));
        if (body.GetComponent<Kettle.Physics.Rigidbody>() is { } rb) { rb.position = stand; rb.rotation = turn; rb.linearVelocity = Vector3.Zero; }
        body.SetPositionAndRotation(stand, turn);
        for (int i = 0; i < 30; i++) { InputDevices.Read(); r.Step(); }
    }

    /// <summary>A key pressed for a few frames, then let go, as the player's keyboard reads it.</summary>
    static void Press(Runtime r, int scancode)
    {
        Kettle.Platform.Keyboard.Hold(scancode, true);
        try { for (int i = 0; i < 4; i++) { InputDevices.Read(); r.Step(); } }
        finally { Kettle.Platform.Keyboard.ReleaseHeld(); InputDevices.Read(); }
        r.Step();
    }
}
