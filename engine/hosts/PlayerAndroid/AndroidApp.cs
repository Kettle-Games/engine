using Android.App;
using Android.Content.PM;
using Android.OS;
using Org.Libsdl.App;
using static SDL.SDL3;

namespace KettlePlayerAndroid;

/// <summary>
/// The Android start: SDL's activity (from the SDL package's Java library) owns the window, input and sound, and
/// calls <see cref="Main"/> on its own thread once the surface is ready. The game's files travel in the APK's assets;
/// they are copied once (again when a new build is installed) into the app's private files, where the player reads
/// them as on a desktop. Launch arguments come as one string extra:
/// <c>adb shell am start -n games.kettle.meadow/kettle.Player --es args "--frames 60 --shot …"</c>.
/// </summary>
#if KETTLE_QUEST
// a Quest build starts in the headset: Horizon OS opens an activity whose launcher filter carries its VR category
// (and OpenXR's immersive one) as an immersive app, not as a flat panel
[IntentFilter(new[] { "android.intent.action.MAIN" },
    Categories = new[] { "android.intent.category.LAUNCHER", "com.oculus.intent.category.VR", "org.khronos.openxr.intent.category.IMMERSIVE_HMD" })]
[Activity(Name = "kettle.Player", MainLauncher = false, Exported = true,
#else
[Activity(Name = "kettle.Player", MainLauncher = true, Exported = true,
#endif
    Theme = "@android:style/Theme.NoTitleBar.Fullscreen", ScreenOrientation = ScreenOrientation.SensorLandscape,
    LaunchMode = LaunchMode.SingleInstance, HardwareAccelerated = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode)]
public sealed class PlayerActivity : SDLActivity
{
    protected override string[] GetLibraries() => new[] { "SDL3" };

    protected override void Main()
    {
        SDL_SetMainReady();
        string files = FilesDir!.AbsolutePath;
        GetExternalFilesDir(null);   // made on first ask: where adb can collect a --shot without root
        var args = new List<string>((Intent?.GetStringExtra("args") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        try
        {
            string home = Path.Combine(files, "game");
            Unpack(home);
            global::Player.Home = home;
            global::Player.Run(args.ToArray());
        }
        catch (Exception e)
        {
            global::Android.Util.Log.Error("kettle", "crashed: " + e);
            File.AppendAllText(Path.Combine(files, "crash.txt"), e + "\n");
        }
    }

    /// <summary>Copies the game's files out of the APK when this build's build.json differs from the copied one
    /// (files.txt, written by the pipeline, lists them: listing assets folder by folder is slow on Android).</summary>
    void Unpack(string home)
    {
        var assets = Assets!;
        string bundled = Read(assets, "build.json");
        string mine = Path.Combine(home, "build.json");
        if (File.Exists(mine) && File.ReadAllText(mine) == bundled) return;
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        foreach (string rel in Read(assets, "files.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string dst = Path.Combine(home, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            using var from = assets.Open(rel);
            using var to = File.Create(dst);
            from.CopyTo(to);
        }
        File.WriteAllText(mine, bundled);   // last: a half-copied game is copied again next time
    }

    static string Read(global::Android.Content.Res.AssetManager assets, string name)
    {
        using var s = new StreamReader(assets.Open(name));
        return s.ReadToEnd();
    }
}
