using System;
using Kettle.Compat.Loading;
using Kettle.Input;
using SDL;

namespace Kettle.Compat
{
    /// <summary>Starts the engine areas for a game host and hooks them into the frame:
    /// SDL events → InputHub → InputSystem, physics in the fixed step, audio after the frame, netcode.</summary>
    sealed class TmpFontSource : TMPro.ITmpFontSource
    {
        public TMPro.TMP_Settings LoadSettings()
            => AssetLoader.LoadMain("Assets/TextMesh Pro/Resources/TMP Settings.asset", typeof(TMPro.TMP_Settings)) as TMPro.TMP_Settings;
        public TMPro.TMP_FontAsset LoadDefaultFontAsset()
        {
            var path = AssetLoader.Db.GetPath("8f586378b4e144a9851e7b34d9b748ee");
            return path != null ? AssetLoader.LoadMain(path, typeof(TMPro.TMP_FontAsset)) as TMPro.TMP_FontAsset : null;
        }
    }

    public static unsafe class AreaWiring
    {
        static bool done;

        public static void Init(string[] args)
        {
            if (done) return;
            done = true;
            var o = HostSystems.Options;

            // input: every SDL event goes to the hub; the hub's frame brackets the event pump
            HostSystems.SdlEvent += e => InputHub.ProcessEvent((SDL_Event*)e);
            HostSystems.BeforePump += () => InputHub.BeginFrame();
            HostSystems.AfterPump += () =>
            {
                InputHub.EndFrame();
                if (HostSystems.Gpu == null || HostSystems.Gpu.Window == null) { InputHub.WindowWidth = HostSystems.Gpu?.Width ?? o.Width; InputHub.WindowHeight = HostSystems.Gpu?.Height ?? o.Height; }
                HostSystems.RaiseBeforeGameInput();
                UnityEngine.InputSystem.InputSystem.KettleUpdate();
            };
            // after scripts: cursor lock/visibility, relative mouse, text input, window size
            HostSystems.AfterFrame += () => { if (HostSystems.Gpu != null && HostSystems.Gpu.Window != null) InputHub.ApplyToWindow(HostSystems.Gpu.Window); };
            if (HostSystems.Gpu != null && !HostSystems.Gpu.Headless) InputHub.InitGamepads();
            AssetLoader.Importers[".inputactions"] = r =>
            {
                var asset = UnityEngine.InputSystem.InputActionAsset.LoadFromFile(r.FullPath);
                return asset?.FindSubAsset(r.FileId) ?? asset;
            };
            InputCommandLine.Apply(args ?? Array.Empty<string>());
            Importers.UnityImporters.Init();

            // graphics: particles/trails tick, then the scene goes to the renderer at PlayerLoop.Render
            GraphicsSystems.Init();
            if (HostSystems.Gpu != null)
            {
                var bridge = RenderBridge.Instance = new RenderBridge(HostSystems.Gpu, AssetLoader.ProjectRoot) { DebugPose = o?.Camera };
                if (o != null && o.Extra.TryGetValue("msaa", out var msaa) && int.TryParse(msaa, out var ms)) bridge.MsaaOverride = ms;
                if (o != null && o.Extra.TryGetValue("ui", out var uiPath)) bridge.UiLegacy = string.Equals(uiPath, "legacy", StringComparison.OrdinalIgnoreCase);
                if (o != null && o.Extra.TryGetValue("min-pixels", out var mp) && float.TryParse(mp, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mpv)) bridge.MinPixelsOverride = mpv;
                HostSystems.RenderFrame += _ => bridge.Frame();
                NativeUi.Install();
                PerfHud.Install(o);
                VrTools.Install(o);
                HostSystems.OnShutdown += () => { HostSystems.Gpu.WaitIdle(); bridge.Dispose(); };
            }

            // UI: package script GUIs → compat types, post-load fix-ups, TMP's settings and default font
            foreach (var kv in UIScriptGuids.Map) ScriptTypes.Add(kv.Key, kv.Value);
            AssetLoader.AfterFill += o => UISerialization.AfterLoad(o);
            TMPro.TmpFonts.Source = new TmpFontSource();

            PhysicsWiring.Init();
            PhysicsSystems.Init();
            AudioSystems.Init();
            PlayerLoop.EndOfFrame += AudioSystems.Update;
            NetSystems.Init();
            foreach (var kv in NetSystems.ScriptGuids) ScriptTypes.Add(kv.Key, kv.Value);
            Importers.PipelineAssetImporter.Load(AssetLoader.ProjectRoot);

            // live editing: the edit layer (changed copies of project files, never written into the project), file watching
            Editing.EditLayer.Init(o);

            HostSystems.OnShutdown += () =>
            {
                InputCommandLine.Shutdown();
                AudioSystems.Shutdown();
            };
        }
    }
}
