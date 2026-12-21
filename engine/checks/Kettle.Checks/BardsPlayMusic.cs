using System.Numerics;
using System.Reflection;
using Kettle.Audio;
using Kettle.GameUI;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>bards-play's music, evening and town: Bards' core loop played through its own input.</summary>
static partial class BardsPlayChecks
{
    const BindingFlags AnyMember = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static object Member(object o, string name) =>
        o == null ? null : (object)o.GetType().GetProperty(name, AnyMember)?.GetValue(o) ?? o.GetType().GetField(name, AnyMember)?.GetValue(o);
    static Behaviour Under(Transform root, string type) =>
        root.GetComponentsInChildren<Behaviour>(true).FirstOrDefault(b => b.GetType().Name == type);

    /// <summary>Pictures of the playthrough as the player draws it (the HUD and wheels on top), into the converted project's
    /// shots/ folder: set by bards-play when a GPU is here, else nothing is drawn.</summary>
    static Action<string> shoot;

    /// <summary>Draws the active scene from its camera, as the player's frames do, and keeps the last as a picture.</summary>
    static Action<string> Shooter(Runtime r, Kettle.GameUI.GameUiSystem ui, string root, List<IDisposable> keep)
    {
        SceneRenderer renderer;
        try { renderer = RenderChecks.NewRenderer(1280, 720, root); }   // the project's shaders too (its surface details)
        catch (SkipCheck) { return null; }
        var overlay = new Kettle.GameUI.GameUiOverlay(renderer.Device, renderer.Shaders, ui.Text, ui.Canvas);
        renderer.Overlay = overlay;
        ui.Drawer.Textures = overlay.Resolve;
        keep.Add(overlay); keep.Add(renderer);
        Directory.CreateDirectory(Path.Combine(root, "shots"));
        return name =>
        {
            for (int i = 0; i < 6; i++) { renderer.Render(r.ActiveScene); r.Step(); }   // a few frames for the temporal passes
            Kettle.Platform.GpuDevice.WritePng(Path.Combine(root, "shots", name + ".png"), renderer.RenderAndRead(r.ActiveScene), 1280, 720);
        };
    }

    /// <summary>The loudness (RMS) of what the mixer made since the capture was last cleared.</summary>
    static float Loudness(AudioSystem audio)
    {
        var s = audio.Captured;
        if (s.Length == 0) return 0;
        double sum = 0;
        foreach (float v in s) sum += v * v;
        return (float)Math.Sqrt(sum / s.Length);
    }

    static void Frames(Runtime r, int n) { for (int i = 0; i < n; i++) { InputDevices.Read(); r.Step(); } }

    /// <summary>Music, as a player makes it. E at the caravan's wardrobe opens the caravan screen; a click on an
    /// instrument equips it, BACK closes the screen. Holding the left button raises the instrument and the note wheel
    /// (on the Instrument Overlay camera); moving the mouse round crosses wedges, each a note. With the wheel up, 2 picks
    /// the first song on the bar, whose loop wheel then starts a loop as the mouse crosses onto a wedge.</summary>
    static string Music(Runtime r, AudioSystem audio, Behaviour bard, Transform body, List<string> log)
    {
        var root = bard.transform.root;
        var caravan = All(r, "Caravan").OrderBy(c => Vector3.DistanceSquared(c.transform.position, body.position)).First();
        var wardrobe = Under(caravan.transform.root, "CaravanWardrobe") ?? throw new CheckFailed("the caravan has its wardrobe");
        // the door is at the back: stand a step behind the caravan's body
        var size = caravan.GetComponentsInChildren<Kettle.Physics.Collider>(true).Where(k => !k.isTrigger).Select(k => k.bounds.size).DefaultIfEmpty(new Vector3(4)).MaxBy(v => v.X * v.Z);
        StandBy(r, body, caravan.transform.position, -(caravan.transform.rotation * Vector3.UnitZ), MathF.Max(size.X, size.Z) / 2 + 0.8f);
        var interactor = Under(root, "PlayerInteractor");
        string facing = (Member(interactor, "Current") as Behaviour) is { } c ? $"{c.GetType().Name} on {c.name}" : "nothing";
        Press(r, 8);   // E
        var screenType = bard.GetType().Assembly.GetType("CaravanScreen") ?? throw new CheckFailed("Bards has its CaravanScreen");
        bool ScreenUp() => screenType?.GetProperty("AnyOpen")?.GetValue(null) is true;
        for (int i = 0; i < 240 && !ScreenUp(); i++) Frames(r, 1);
        Frames(r, 60);
        var caravanType = caravan.GetType();
        object side = caravanType.GetMethod("SideOf")?.Invoke(caravan, [body.position]);
        lock (log) log.Add($"---- E at the wardrobe (facing {facing}, at its {side}): caravan screen up {ScreenUp()}; mover on {bard.enabled}, suspended {Member(bard, "Suspended")}, climbing {Member(Under(root, "ClimbState"), "IsClimbing")}, wheel up {Member(Under(root, "PlayerStateController"), "IsMenuOpen")} ----");
        Expect.That(ScreenUp(), $"E at the caravan's wardrobe opens the caravan screen (facing {facing})");

        var labels = Kettle.GameUI.Selectable.allSelectablesArray.SelectMany(s => s.GetComponentsInChildren<TMP_Text>(false)).Select(t => t.text.Trim()).Where(t => t.Length > 0).ToList();
        lock (log) log.Add($"---- the screen's buttons: {string.Join(", ", labels)} ----");
        var equipment = Under(root, "InstrumentEquipment");
        string instrument = new[] { "Lute", "LUTE" }.FirstOrDefault(Kettle.GameUI.Selectable.ClickLabelled);
        Frames(r, 10);
        string held = (Member(Member(equipment, "Held"), "name") as string) ?? "nothing";
        lock (log) log.Add($"---- clicked {instrument ?? "no instrument"}: holding {held} ----");
        Expect.That(Member(equipment, "Held") != null, $"a click on an instrument equips it (clicked {instrument ?? "none"})");
        Kettle.GameUI.Selectable.ClickLabelled("BACK");
        for (int i = 0; i < 120 && ScreenUp(); i++) Frames(r, 1);
        Expect.That(!ScreenUp(), "BACK closes the caravan screen");
        Frames(r, 30);

        // the notes: the wheel up on the left button, the mouse round in a circle
        audio.ReserveCapture(30);
        audio.ClearCapture();
        Frames(r, 60);
        float quiet = Loudness(audio);
        var state = Under(root, "PlayerStateController");
        var overlay = root.GetComponentsInChildren<Camera>(true).FirstOrDefault(cam => cam.name == "Instrument Overlay");
        var wheel = root.GetComponentsInChildren<Behaviour>(true).FirstOrDefault(b => b.GetType().Name == "RadialInstrument");
        var selector = wheel?.GetComponents<Behaviour>().FirstOrDefault(b => b.GetType().Name == "RadialMenuSelector");
        int notes = 0;
        var changed = selector?.GetType().GetEvent("SelectionChanged");
        Action<int> count = _ => notes++;
        changed?.AddEventHandler(selector, count);
        audio.ClearCapture();
        Kettle.Platform.Mouse.Hold(Kettle.Platform.Mouse.Button.Left, true);
        bool up = false, holding = false, overlayOn = false;
        try
        {
            for (int i = 0; i < 240; i++)
            {
                float a = i * 0.12f;
                Kettle.Platform.Mouse.Move(i < 10 ? new Vector2(0, -40) : new Vector2(-MathF.Sin(a), MathF.Cos(a)) * 40);
                InputDevices.Read(); r.Step();
                if (i == 200 && shoot != null)
                {
                    shoot("notes");
                    // the glass wheel's look, set as globals each drawn frame by the stand-in for GlassBackdropFeature
                    var look = Shader.GetGlobalVector(Shader.PropertyToID("_BardsGlassLook"));
                    float ready = Shader.GetGlobalFloat(Shader.PropertyToID("_BardsGlassReady"));
                    Expect.That(look != Vector4.Zero && ready == 1, $"the frosted wheel's look is set for the glass shaders (_BardsGlassLook {look}, ready {ready})");
                }
                up |= wheel != null && wheel.isActiveAndEnabled;
                holding |= Member(state, "IsHolding") is true;
                overlayOn |= overlay != null && overlay.isActiveAndEnabled;
            }
        }
        finally { Kettle.Platform.Mouse.ReleaseHeld(); changed?.RemoveEventHandler(selector, count); InputDevices.Read(); }
        float played = Loudness(audio);
        audio.WriteWav(Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-notes.wav"), 16);
        lock (log) log.Add($"---- the note wheel: up {up}, instrument raised {holding}, overlay camera {overlayOn}; {notes} wedges crossed; loudness {quiet:F4} before, {played:F4} playing ----");
        Expect.That(up && holding && overlayOn, $"the left button raises the {held} and the note wheel on the Instrument Overlay camera (wheel {up}, raised {holding}, overlay {overlayOn})");
        Expect.That(notes >= 8, $"the mouse round the wheel crosses its wedges ({notes})");
        Expect.That(played > 0.002f && played > quiet * 2, $"and they sound (loudness {quiet:F4} before, {played:F4} playing)");
        Frames(r, 30);

        // a song: the wheel up again, 2 picks the bar's first song, the mouse crosses onto a loop
        var loops = Under(root, "LoopPlayer");
        bool Looping() => Member(loops, "IsPlaying") is true;
        Kettle.Platform.Mouse.Hold(Kettle.Platform.Mouse.Button.Left, true);
        string song = "none";
        try
        {
            Frames(r, 10);
            Kettle.Platform.Keyboard.Hold(32, true);   // 3: the first song (2 is My Phrases, empty until the bard captures some)
            Frames(r, 4);
            Kettle.Platform.Keyboard.Hold(32, false);
            Frames(r, 10);
            for (int i = 0; i < 120 && !Looping(); i++)
            {
                float a = i * 0.12f;
                Kettle.Platform.Mouse.Move(i < 10 ? new Vector2(0, -40) : new Vector2(-MathF.Sin(a), MathF.Cos(a)) * 40);
                InputDevices.Read(); r.Step();
            }
            var playing = Member(loops, "Song");
            song = Member(playing, "displayName") as string ?? Member(playing, "name") as string ?? "none";
        }
        finally { Kettle.Platform.Mouse.ReleaseHeld(); Kettle.Platform.Keyboard.ReleaseHeld(); InputDevices.Read(); }
        audio.ClearCapture();
        Frames(r, 120);
        float loop = Loudness(audio);
        lock (log) log.Add($"---- 3 and the loop wheel: playing {song} (loop {Member(loops, "LoopIndex")}), {(Looping() ? "still playing" : "stopped")} after the button's let go; loudness {loop:F4} ----");
        Expect.That(Looping(), $"3 with the wheel up picks a song and the mouse starts one of its loops ({song})");
        Expect.That(loop > 0.002f, $"the loop sounds on after the button is let go (loudness {loop:F4})");
        return $"{held}: {notes} notes (loudness {played:F3}), then {song} looping ({loop:F3})";
    }

    /// <summary>The song stopped as a player stops it: the wheel up (the song's slot still picked) and the mouse swept
    /// round until it crosses the Stop wedge. Nothing is targeted for E while a loop plays.</summary>
    static void StopSong(Runtime r, Behaviour bard, List<string> log)
    {
        var loops = Under(bard.transform.root, "LoopPlayer");
        bool Looping() => Member(loops, "IsPlaying") is true;
        int frames = 0;
        Kettle.Platform.Mouse.Hold(Kettle.Platform.Mouse.Button.Left, true);
        try
        {
            Frames(r, 10);
            for (; frames < 300 && Looping(); frames++)
            {
                float a = frames * 0.08f;
                Kettle.Platform.Mouse.Move(frames < 10 ? new Vector2(0, -40) : new Vector2(-MathF.Sin(a), MathF.Cos(a)) * 40);
                InputDevices.Read(); r.Step();
            }
        }
        finally { Kettle.Platform.Mouse.ReleaseHeld(); InputDevices.Read(); }
        Frames(r, 10);
        lock (log) log.Add($"---- the Stop wedge: {(Looping() ? "still playing" : "the song stopped")} after {frames} frames of sweeping ----");
        Expect.That(!Looping(), "sweeping the loop wheel onto Stop stops the song");
    }

    /// <summary>Writing a song (L, Compose) and the songbirds (R, Summon Birds) are switched off in Bards: its player
    /// prefab keeps the Composer's and the Songbirds' objects off, so L and R do nothing there. They do nothing here
    /// either: the objects stay off and the keys open nothing.</summary>
    static string OffInBards(Runtime r, Behaviour bard, List<string> log)
    {
        var root = bard.transform.root;
        var composer = Under(root, "Composer") ?? throw new CheckFailed("the player has its Composer");
        var flock = Under(root, "SongbirdFlock") ?? throw new CheckFailed("the player has its SongbirdFlock");
        Press(r, 15);   // L
        Press(r, 21);   // R
        Frames(r, 20);
        bool composing = Member(composer, "IsComposing") is true, lined = Member(flock, "IsLinedUp") is true;
        lock (log) log.Add($"---- L and R: the Composer {(composer.isActiveAndEnabled ? "on" : "off")}, composing {composing}; the songbirds {(flock.isActiveAndEnabled ? "on" : "off")}, lined up {lined} ----");
        Expect.That(!composer.isActiveAndEnabled && !composing, "the Composer stays off, as Bards' prefab has it, and L opens nothing");
        Expect.That(!flock.isActiveAndEnabled && !lined, "the songbirds stay off, as Bards' prefab has them, and R lines nothing up");
        return "L (compose) and R (songbirds) off, as in Bards";
    }

    /// <summary>Evening: the day cycle set an hour before sunset and run at speed (as the map's time-of-day slider and
    /// the game menu's speed do), until night falls. The sun light, its colour and the ambient light follow.</summary>
    static string Dusk(Runtime r, Behaviour bard, List<string> log)
    {
        var cycleType = bard.GetType().Assembly.GetType("DayNightCycle") ?? throw new CheckFailed("Bards has its DayNightCycle");
        var cycle = cycleType.GetProperty("Active")!.GetValue(null) as Behaviour ?? throw new CheckFailed("the Overworld's day cycle is active");
        float sunset = Member(Member(cycle, "Cycle"), "sunsetHour") is float h ? h : 19f;
        bool fell = false;
        var nightFell = cycleType.GetEvent("NightFell")!;
        Action fall = () => fell = true;
        nightFell.AddEventHandler(cycle, fall);
        var sun = r.Scenes.SelectMany(sc => sc.Entities).Select(e => e.GetComponent<Light>()).FirstOrDefault(l => l != null && l.kind == LightKind.Directional);
        try
        {
            cycleType.GetMethod("SetHour")!.Invoke(cycle, [sunset - 1f]);
            Frames(r, 1);   // the cycle reads its hour back on its next frame; SetSpeed keeps that hour
            cycleType.GetMethod("SetSpeed")!.Invoke(cycle, [60f]);   // an hour a second
            Frames(r, 10);
            var (dayColor, dayIntensity, dayAmbient) = (sun?.color ?? default, sun?.intensity ?? 0, RenderSettings.ambientLight);
            float startHour = (float)Member(cycle, "Hour");
            for (int i = 0; i < 240 && !fell; i++) Frames(r, 1);
            Frames(r, 60);
            shoot?.Invoke("dusk");
            float hour = (float)Member(cycle, "Hour"), night = (float)Member(cycle, "NightAmount");
            string line = $"{startHour:F1} h to {hour:F1} h, night {night:F2}; sun {dayColor} × {dayIntensity:F2} → {sun?.color} × {sun?.intensity:F2}; ambient {dayAmbient} → {RenderSettings.ambientLight}";
            lock (log) log.Add($"---- dusk: {(fell ? "night fell" : "no night")}, {line} ----");
            Expect.That(fell && night >= 0.5f, $"the day cycle runs through dusk into night ({line})");
            Expect.That(RenderSettings.ambientLight != dayAmbient, $"the evening changes the light ({line})");
            return $"dusk: {startHour:F0}:00 to {hour:F1} h, night fell";
        }
        finally
        {
            nightFell.RemoveEventHandler(cycle, fall);
            cycleType.GetMethod("SetSpeed")!.Invoke(cycle, [1f]);
        }
    }

    /// <summary>Into the castle town (High Keep): off the horse (E, facing nothing, in the saddle), then from a dozen
    /// metres outside its gate, W held and the mouse steering the camera (movement goes where the camera looks)
    /// through the gate and on into the walls.</summary>
    static string Town(Runtime r, AudioSystem audio, Behaviour bard, Transform body, List<string> log)
    {
        var root = bard.transform.root;
        var rider = Under(root, "HorseRider");
        if (Member(rider, "IsRiding") is true)
        {
            Press(r, 8);   // E: facing nothing in the saddle, get off
            for (int i = 0; i < 180 && Member(rider, "IsBusy") is true; i++) Frames(r, 1);
        }
        Expect.That(Member(rider, "IsBusy") is not true, "E in the saddle gets off the horse");
        var keep = r.Scenes.SelectMany(sc => sc.Entities).FirstOrDefault(e => e.name == "High Keep") ?? throw new CheckFailed("the Overworld has its High Keep");
        var colliders = keep.GetComponentsInChildren<Kettle.Physics.Collider>(true);
        Vector3 Centre(string name) => colliders.FirstOrDefault(c => c.name == name)?.bounds.center ?? throw new CheckFailed($"the High Keep has its {name}");
        var gate = (Centre("Wall Gate L") + Centre("Wall Gate R")) / 2;
        var walls = colliders.Where(c => System.Text.RegularExpressions.Regex.IsMatch(c.name, @"^Wall \d+$")).Select(c => c.bounds.center).ToList();
        Expect.That(walls.Count >= 3, $"the High Keep's walls ({walls.Count})");
        var middle = walls.Aggregate(Vector3.Zero, (a, b) => a + b) / walls.Count;
        var inward = middle - gate; inward.Y = 0; inward = Vector3.Normalize(inward);
        float gateReach = new Vector2(gate.X - middle.X, gate.Z - middle.Z).Length();
        StandBy(r, body, gate, -inward, 12f);
        var start = body.position;
        float Inside() { var d = body.position - middle; return gateReach - new Vector2(d.X, d.Z).Length(); }   // metres in past the gate's ring
        var cam = Camera.main ?? throw new CheckFailed("a main camera");
        Kettle.Platform.Keyboard.Hold(26, true);   // W
        int frames = 0;
        float closest = float.MaxValue;
        try
        {
            for (; frames < 900 && Inside() < 6; frames++)
            {
                // aim at the gate until past it, then at the middle of the town
                var target = Vector3.Dot(body.position - gate, inward) < 1 ? gate + inward * 2 : middle;
                var want = target - body.position; want.Y = 0;
                var look = cam.transform.forward; look.Y = 0;
                float turn = MathF.Atan2(look.X * want.Z - look.Z * want.X, Vector3.Dot(look, want));   // + = want is to the left
                Kettle.Platform.Mouse.Move(new Vector2(Math.Clamp(-turn * 60f, -30f, 30f), 0));
                InputDevices.Read(); r.Step();
                var g = body.position - gate; closest = MathF.Min(closest, new Vector2(g.X, g.Z).Length());
            }
        }
        finally { Kettle.Platform.Keyboard.ReleaseHeld(); Kettle.Platform.Mouse.ReleaseHeld(); InputDevices.Read(); }
        shoot?.Invoke("town");
        float walked = new Vector2(body.position.X - start.X, body.position.Z - start.Z).Length();
        lock (log) log.Add($"---- the castle town: from {start} to {body.position} in {frames / 60f:F1} s ({walked:F1} m, {closest:F1} m from the gate at its closest); {Inside():F1} m inside the walls ----");
        Expect.That(Inside() >= 6, $"W and the mouse walk the bard through the gate into the castle town ({Inside():F1} m inside, {closest:F1} m from the gate at its closest, after {frames / 60f:F1} s)");

        // Tab listens: the muse the bard is nearest sings its phrase (MuseVoice, on the shared clock)
        var listen = Under(root, "PlayerListen");
        audio.ClearCapture();
        Press(r, 43);   // Tab
        Frames(r, 240);
        float sung = Loudness(audio);
        var muse = Member(Under(root, "SongCapture"), "active");
        lock (log) log.Add($"---- Tab in the town: listening {Member(listen, "IsListening")}, to {muse ?? "no muse"}; loudness {sung:F4} ----");
        Press(r, 43);
        Expect.That(sung > 0.0005f, $"Tab in the town listens to a muse, who sings (loudness {sung:F4}, listening to {muse ?? "no muse"})");
        return $"walks through High Keep's gate {Inside():F0} m into the town in {frames / 60f:F0} s, Tab listens to a muse singing ({sung:F3})";
    }
}
