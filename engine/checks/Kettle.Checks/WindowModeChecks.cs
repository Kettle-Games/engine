using Kettle.Platform;
using Kettle.Shells;
using Kettle.Shells.Studio;

namespace Kettle.Checks;

/// <summary>Borderless fullscreen, the same keys in players and the editor: F11, or Enter with Alt held, toggles the
/// window; the editor's Ctrl K has it too. Headless there's no window, so these read the mode the device was asked
/// for. How it looks across monitors needs a person at a real PC.</summary>
static class WindowModeChecks
{
    const int F11 = 68, Enter = 40, PadEnter = 88, LeftAlt = 226, RightAlt = 230;

    static bool Tap(params int[] keys)
    {
        foreach (var key in keys) Keyboard.Hold(key, true);
        bool pressed = Keyboard.FullscreenPressed();
        bool again = Keyboard.FullscreenPressed();
        Keyboard.ReleaseHeld();
        Keyboard.FullscreenPressed();
        Expect.That(!again, $"held keys ({string.Join("+", keys)}) toggle once, not every frame");
        return pressed;
    }

    [Check("window-mode", Order = 56)]
    static void WindowMode()
    {
        Keyboard.ReleaseHeld();
        Keyboard.FullscreenPressed();
        Expect.That(Tap(F11), "F11 toggles");
        Expect.That(Tap(LeftAlt, Enter) && Tap(RightAlt, Enter) && Tap(LeftAlt, PadEnter), "Alt+Enter toggles (either Alt, either Enter)");
        Expect.That(!Tap(Enter) && !Tap(LeftAlt), "Enter or Alt alone doesn't");

        using (var device = new GpuDevice(headless: true, 64, 32, "window-mode"))
        {
            Expect.Equal(GpuDevice.WindowMode.Windowed, device.Mode, "a window to begin with");
            device.ToggleFullscreen();
            Expect.That(device.Mode == GpuDevice.WindowMode.BorderlessFullscreen && device.Fullscreen, $"toggled: borderless fullscreen ({device.Mode})");
            device.ToggleFullscreen();
            Expect.Equal(GpuDevice.WindowMode.Windowed, device.Mode, "toggled again: a window");
            device.SetWindowMode(GpuDevice.WindowMode.ExclusiveFullscreen);
            device.ToggleFullscreen();
            Expect.Equal(GpuDevice.WindowMode.Windowed, device.Mode, "from exclusive fullscreen the toggle goes to a window");
        }
        using (var device = new GpuDevice(headless: true, 64, 32, "window-mode", fullscreen: true))
            Expect.Equal(GpuDevice.WindowMode.BorderlessFullscreen, device.Mode, "opened fullscreen (--fullscreen, or as the last run left it)");

        // the editor's settings keep it
        var settings = new EditorSettings { Fullscreen = true };
        string json = settings.ToJson(null);
        string path = Path.Combine(Paths.Scratch("window-mode"), "editor.json");
        File.WriteAllText(path, json);
        Expect.That(EditorSettings.Load(path).Fullscreen == true, "editor.json keeps fullscreen:\n" + json);

        // the editor: Ctrl K › Fullscreen asks the host
        using var rig = new EditorChecks.Rig("window-mode");
        var c = EditorChecks.CanvasAt(1, out _);
        var studio = new StudioShell(rig.K) { Panels = PanelMode.Focus };
        int asked = 0;
        studio.ToggleFullscreen = () => asked++;
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) studio.Frame(rest, c, null); }
        Run(5);
        studio.Frame(rest with { Down = ViewKeys.Ctrl | ViewKeys.K, Hit = ViewKeys.Ctrl | ViewKeys.K }, c, null);
        Run(5);
        studio.Frame(rest with { Typed = "fullscreen" }, c, null);
        Run(2);
        Expect.That(studio.Chrome.Results.Count > 0 && studio.Chrome.Results[0].Label == "Fullscreen",
            $"Ctrl K finds Fullscreen ({string.Join(", ", studio.Chrome.Results.Select(f => f.Label))})");
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        Expect.Equal(1, asked, "Enter on it toggles the window once");
    }

    [Check("window-mode-editor", Slow = true, Order = 56)]
    static void EditorF11()
    {
        string dir = Paths.Scratch("window-mode-editor");
        KernelChecks.CopyMeadow(dir);
        string script = Path.Combine(dir, "f11.kcmd");
        File.WriteAllText(script, "frames 2\ngamekey 68 down\nframes 2\ngamekey 68 up\nframes 2\ngamekey 68 down\nframes 2\ngamekey 68 up\nframes 2\n");
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", dir, "--script", script, "--size", "320x180");
        Expect.Equal(0, code, "kettle --script f11.kcmd\n" + text);
        int full = text.IndexOf("window: BorderlessFullscreen", StringComparison.Ordinal), back = text.IndexOf("window: Windowed", StringComparison.Ordinal);
        Expect.That(full >= 0 && back > full, "F11 in the editor: fullscreen, then a window again\n" + text);
    }
}
