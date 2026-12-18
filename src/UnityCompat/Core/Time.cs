using System;
using System.Diagnostics;

namespace UnityEngine
{
    public static class Time
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        internal static double timeD, unscaledTimeD, fixedTimeD, fixedUnscaledTimeD;
        internal static float dt, unscaledDt;
        internal static int frame;
        internal static bool inFixedStep;
        public static float timeScale { get; set; } = 1f;
        public static float fixedDeltaTime { get; set; } = 0.02f;
        public static float maximumDeltaTime { get; set; } = 1f / 3f;
        public static float maximumParticleDeltaTime { get; set; } = 0.03f;
        public static float captureDeltaTime { get; set; }
        public static int captureFramerate { get; set; }

        public static float time => (float)(inFixedStep ? fixedTimeD : timeD);
        public static double timeAsDouble => inFixedStep ? fixedTimeD : timeD;
        public static float deltaTime => inFixedStep ? fixedDeltaTime : dt;
        public static float unscaledTime => (float)unscaledTimeD;
        public static double unscaledTimeAsDouble => unscaledTimeD;
        public static float unscaledDeltaTime => inFixedStep ? fixedDeltaTime : unscaledDt;
        public static float fixedTime => (float)fixedTimeD;
        public static double fixedTimeAsDouble => fixedTimeD;
        public static float fixedUnscaledTime => (float)fixedUnscaledTimeD;
        public static double fixedUnscaledTimeAsDouble => fixedUnscaledTimeD;
        public static float fixedUnscaledDeltaTime => fixedDeltaTime;
        public static float smoothDeltaTime => dt;
        public static float timeSinceLevelLoad => (float)(timeD - levelLoadTime);
        public static double timeSinceLevelLoadAsDouble => timeD - levelLoadTime;
        internal static double levelLoadTime;
        public static int frameCount => frame;
        public static bool inFixedTimeStep => inFixedStep;
        public static float realtimeSinceStartup => (float)clock.Elapsed.TotalSeconds;
        public static double realtimeSinceStartupAsDouble => clock.Elapsed.TotalSeconds;
    }

    public enum RuntimePlatform { WindowsPlayer = 2, WindowsEditor = 7, OSXPlayer = 1, OSXEditor = 0, LinuxPlayer = 13, LinuxEditor = 16, Android = 11, IPhonePlayer = 8 }
    public enum SystemLanguage { English = 10, Unknown = 42 }
    public enum NetworkReachability { NotReachable, ReachableViaCarrierDataNetwork, ReachableViaLocalAreaNetwork }
    public enum ThreadPriority { Low, BelowNormal, Normal, High = 4 }

    public static class Application
    {
        /// <summary>Kettle has no play mode: the game is always "playing", and never "the editor".</summary>
        public static bool isPlaying => true;
        public static bool isEditor => false;
        public static bool isBatchMode => Kettle.Compat.Engine.Options?.Headless ?? false;
        public static bool isFocused { get; internal set; } = true;
        public static bool isMobilePlatform => false;
        public static bool isConsolePlatform => false;
        public static bool runInBackground { get; set; } = true;
        public static int targetFrameRate { get; set; } = -1;
        public static RuntimePlatform platform => RuntimePlatform.WindowsPlayer;
        public static string unityVersion => "6000.3.0f1";
        public static string version => Kettle.Compat.Product.Version;
        public static string productName => Kettle.Compat.Product.Name;
        public static string companyName => Kettle.Compat.Product.Company;
        public static string identifier => Kettle.Compat.Product.Id;
        public static SystemLanguage systemLanguage => SystemLanguage.English;
        public static NetworkReachability internetReachability => NetworkReachability.ReachableViaLocalAreaNetwork;
        public static ThreadPriority backgroundLoadingPriority { get; set; } = ThreadPriority.Normal;
        public static string dataPath => Kettle.AssetFiles.Use(Kettle.Compat.Engine.ProjectRoot + "/Assets");
        public static string streamingAssetsPath => Kettle.AssetFiles.Use(Kettle.Compat.Engine.ProjectRoot + "/Assets/StreamingAssets");
        public static string persistentDataPath
        {
            get
            {
                string p = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "Low", companyName, productName).Replace('\\', '/');
                System.IO.Directory.CreateDirectory(p);
                return p;
            }
        }
        public static string temporaryCachePath => System.IO.Path.GetTempPath().Replace('\\', '/');
        public static string consoleLogPath => Kettle.Compat.Engine.ProjectRoot + "/logs/latest.log";
        public static event Action quitting;
        public static event Func<bool> wantsToQuit;
        public static event Action<bool> focusChanged;
        public static event Action<string, string, LogType> logMessageReceived;
        public static event Action<string, string, LogType> logMessageReceivedThreaded;
        public static event Action lowMemory;
        public static event Action onBeforeRender;
        internal static void RaiseQuitting() => quitting?.Invoke();
        public static void RaiseQuittingInternal() => quitting?.Invoke();
        internal static bool RaiseWantsToQuit() { if (wantsToQuit == null) return true; foreach (Func<bool> f in wantsToQuit.GetInvocationList()) if (!f()) return false; return true; }
        internal static void RaiseFocus(bool f) { isFocused = f; focusChanged?.Invoke(f); }
        internal static void RaiseLog(string msg, LogType t) { logMessageReceived?.Invoke(msg, "", t); logMessageReceivedThreaded?.Invoke(msg, "", t); }
        internal static void RaiseBeforeRender() => onBeforeRender?.Invoke();
        public static void Quit() => Kettle.Compat.Engine.RequestQuit();
        public static void Quit(int exitCode) => Kettle.Compat.Engine.RequestQuit();
        public static void OpenURL(string url) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }
        public static bool CanStreamedLevelBeLoaded(string levelName) => true;
    }
}
