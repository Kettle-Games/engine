using System;
using System.Collections.Generic;
using System.IO;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using UnityEngine;
using UnityEngine.SceneManagement;
using Vector2 = System.Numerics.Vector2;

namespace Kettle.Editor
{
    // Scenes: the open scene's name in the top pill, a dropdown of the project's scenes (the build list first, then the
    // rest, then "New scene…"), and the same as named commands ("scene <name>", "new-scene <name>") so the command bar,
    // voice and agents switch scenes the same way. A scene opens in place: Play or Edit stays, the editor's camera stays,
    // and changes not yet saved are written into the edit layer first, so the scene that comes back has them.
    public static partial class EditorApp
    {
        public readonly struct SceneEntry
        {
            public readonly string Path, Name; public readonly int BuildIndex;
            public SceneEntry(string path, int build) { Path = path; Name = System.IO.Path.GetFileNameWithoutExtension(path); BuildIndex = build; }
        }

        static readonly List<SceneEntry> projectScenes = new List<SceneEntry>();
        static int scenesFor = -1;
        static bool openScenes;
        static Vector2 scenesAt;

        /// <summary>The project's scenes: the build list in order, then the others by name (the edit layer's new ones too).</summary>
        public static List<SceneEntry> ProjectScenes()
        {
            var db = AssetLoader.Db;
            int count = db?.Count ?? 0;
            if (count == scenesFor) return projectScenes;
            scenesFor = count;
            projectScenes.Clear();
            for (int i = 0; i < SceneManager.BuildScenes.Count; i++) projectScenes.Add(new SceneEntry(SceneManager.BuildScenes[i], i));
            if (db == null) return projectScenes;
            var rest = new List<string>();
            foreach (var p in db.AssetPaths)
                if (p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && p.StartsWith("Assets/", StringComparison.Ordinal) && !SceneManager.BuildScenes.Contains(p)) rest.Add(p);
            rest.Sort((a, b) => string.Compare(System.IO.Path.GetFileName(a), System.IO.Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
            foreach (var p in rest) projectScenes.Add(new SceneEntry(p, -1));
            return projectScenes;
        }

        /// <summary>The scene the editor shows (the active one).</summary>
        public static string OpenSceneName => SceneRegistry.Active?.Name ?? "No scene";

        static SceneEntry? FindScene(string name)
        {
            var list = ProjectScenes();
            foreach (var s in list) if (string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Path, name, StringComparison.OrdinalIgnoreCase)) return s;
            foreach (var s in list) if (s.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return s;
            foreach (var s in list) if (s.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return s;
            return null;
        }

        /// <summary>Opens a scene in place. Returns the answer (a command's: "no: …" when refused).</summary>
        public static string OpenScene(string path)
        {
            var entry = new SceneEntry(path, SceneManager.BuildScenes.IndexOf(path));
            if (SceneRegistry.Active != null && SceneRegistry.Active.Path == path) return "already open: " + entry.Name;
            var nm = Unity.Netcode.NetworkManager.Singleton;
            if (nm != null && nm.IsListening && !nm.IsServer) return Commands.No + "only the host can change the scene";
            // what isn't saved yet goes into the edit layer first, so the scene that comes back has it
            if (EditCommands.DirtyCount > 0)
            {
                var written = EditCommands.SaveAll();
                if (written.Count > 0) Notify($"Saved {written.Count} file{(written.Count == 1 ? "" : "s")} before opening {entry.Name}");
            }
            Select(null); SelectedAsset = null;
            // the camera is kept per scene: back to a scene, back to where you were in it
            if (SceneRegistry.Active != null && freeCamera) sceneCams[SceneRegistry.Active.Path] = (camPos, camYaw, camPitch);
            if (nm != null && nm.IsListening && nm.NetworkConfig.EnableSceneManagement)
            {
                // the host's scene change: the session despawns and respawns its networked objects
                var st = nm.SceneManager.LoadScene(path, LoadSceneMode.Single);
                if (st != Unity.Netcode.SceneEventProgressStatus.Started) return Commands.No + $"the session refused ({st})";
            }
            else SceneManager.LoadScene(path, LoadSceneMode.Single);
            Log.Info($"editor: opening scene {path}");
            return "opening " + entry.Name;
        }

        /// <summary>"New scene…": a scene with a camera, a sun and a ground, written into the edit layer (never the game's
        /// project), then opened.</summary>
        public static string NewScene(string name)
        {
            var db = AssetLoader.Db;
            if (db?.EditRoot == null) return Commands.No + "a new scene needs an edit layer (--edits)";
            name = (name ?? "").Trim();
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), "");
            if (name.Length == 0) name = "New Scene";
            string baseName = name;
            for (int i = 2; db.TryGetGuid("Assets/" + name + ".unity", out _); i++) name = baseName + " " + i;
            string assetPath = "Assets/" + name + ".unity";
            string file = Path.Combine(db.EditRoot, assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            // a project in Kettle's own formats (kettle.assets.json beside its assets, no .meta files) gets Kettle JSON
            string index = Path.Combine(db.EditRoot, Kettle.Formats.KettleFormat.AssetIndexFileName);
            if (Path.GetFullPath(db.EditRoot) == Path.GetFullPath(db.ProjectRoot) && File.Exists(index))
                return NewKettleScene(db, name, assetPath, file, index);
            // its ground's material beside it (a soft green on the built-in Standard shader)
            string matGuid = Guid.NewGuid().ToString("N"), matPath = "Assets/" + name + " Ground.mat", matFile = Path.Combine(db.EditRoot, matPath);
            LiveReload.OwnWrite(matPath);
            File.WriteAllText(matFile, GroundMaterialYaml);
            File.WriteAllText(matFile + ".meta", $"fileFormatVersion: 2\nguid: {matGuid}\nNativeFormatImporter:\n  externalObjects: {{}}\n  mainObjectFileID: 2100000\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
            db.AddNew(matFile + ".meta");
            LiveReload.OwnWrite(assetPath);
            File.WriteAllText(file, NewSceneYaml.Replace("{fileID: 10303, guid: 0000000000000000f000000000000000, type: 0}", "{fileID: 2100000, guid: " + matGuid + ", type: 2}"));
            string guid = Guid.NewGuid().ToString("N");
            File.WriteAllText(file + ".meta", $"fileFormatVersion: 2\nguid: {guid}\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
            if (db.AddNew(file + ".meta") == null) return Commands.No + "couldn't index " + assetPath;
            Log.Info($"editor: new scene {assetPath} (guid {guid}) in the edit layer");
            var r = OpenScene(assetPath);
            return r.StartsWith(Commands.No, StringComparison.Ordinal) ? r : "made and opening " + name;
        }

        static string NewKettleScene(Kettle.Assets.AssetDatabase db, string name, string assetPath, string file, string index)
        {
            string matGuid = Guid.NewGuid().ToString("N"), guid = Guid.NewGuid().ToString("N");
            string matPath = "Assets/" + name + " Ground.mat", matFile = Path.Combine(db.EditRoot, matPath);
            var ctx = new Kettle.Formats.FormatContext { AssetPathOfGuid = Kettle.Formats.KettleFiles.AssetPathOfGuid };
            string Json(string yaml, string path) => Kettle.Formats.DocumentWriter.Write(Kettle.Serialization.UnityYaml.Parse(yaml, path, false), Kettle.Formats.KettleFormat.KindForPath(path), ctx);
            string sceneYaml = NewSceneYaml.Replace("{fileID: 10303, guid: 0000000000000000f000000000000000, type: 0}", "{fileID: 2100000, guid: " + matGuid + ", type: 2}");
            LiveReload.OwnWrite(matPath);
            File.WriteAllText(matFile, Json(GroundMaterialYaml, matPath));
            LiveReload.OwnWrite(assetPath);
            File.WriteAllText(file, Json(sceneYaml, assetPath));
            LiveReload.OwnWrite(Kettle.Formats.KettleFormat.AssetIndexFileName);
            var added = Kettle.Formats.AssetIndex.Add(index, new[]
            {
                new Kettle.Formats.AssetIndex.Source { Path = matPath, Guid = matGuid, ImporterType = "NativeFormatImporter" },
                new Kettle.Formats.AssetIndex.Source { Path = assetPath, Guid = guid, ImporterType = "DefaultImporter" },
            });
            foreach (var e in added)
                if (!db.AddIndexed(e)) return Commands.No + "couldn't index " + e.Path;
            Log.Info($"editor: new scene {assetPath} (guid {guid}) in Kettle JSON, listed in {Kettle.Formats.KettleFormat.AssetIndexFileName}");
            var r = OpenScene(assetPath);
            return r.StartsWith(Commands.No, StringComparison.Ordinal) ? r : "made and opening " + name;
        }

        static readonly Dictionary<string, (UnityEngine.Vector3 pos, float yaw, float pitch)> sceneCams = new Dictionary<string, (UnityEngine.Vector3, float, float)>();

        /// <summary>A scene arrived (any load, the game's too): in Edit the editor's camera goes where it was in that scene,
        /// else where the scene's own camera looks, else to frame what's in it.</summary>
        static void ArriveCamera(Scene s, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single || !Open || !freeCamera || RenderBridge.Instance == null) return;
            if (sceneCams.TryGetValue(s.path, out var c)) { camPos = c.pos; camYaw = c.yaw; camPitch = c.pitch; ApplyCamera(); return; }
            var cam = Camera.main;
            if (cam != null && cam.gameObject.scene.path == s.path)
            {
                var e = cam.transform.eulerAngles;
                camPos = cam.transform.position; camYaw = e.y; camPitch = e.x > 180 ? e.x - 360 : e.x;
                ApplyCamera();
                return;
            }
            bool any = false; var b = new Bounds();
            foreach (var r in s.GetRootGameObjects())
            {
                if (r == null) continue;
                var rb = BoundsOf(r);
                if (rb.size == UnityEngine.Vector3.zero) continue;
                if (!any) { b = rb; any = true; } else b.Encapsulate(rb);
            }
            if (!any) return;
            camYaw = 0; camPitch = 25;
            float dist = Mathf.Clamp(b.extents.magnitude * 1.6f, 4f, 400f);
            camPos = b.center - Quaternion.Euler(camPitch, camYaw, 0) * UnityEngine.Vector3.forward * dist;
            ApplyCamera();
        }

        static void InstallScenes()
        {
            SceneManager.sceneLoaded += ArriveCamera;
            Commands.Register("scene", "scene <name>", "opens a scene in place (unsaved changes are saved into the edit layer first)", a =>
            {
                if (a.Length == 0)
                    return "scenes: " + string.Join(", ", ProjectScenes().ConvertAll(s => s.Name == OpenSceneName ? $"[{s.Name}]" : s.Name));
                var q = string.Join(" ", a);
                var s = FindScene(q);
                if (s == null) return Commands.No + $"no scene '{q}'";
                return OpenScene(s.Value.Path);
            });
            Commands.Register("new-scene", "new-scene <name>", "makes a scene (a camera, a sun, a ground) in the edit layer and opens it", a => NewScene(string.Join(" ", a)));
        }

        /// <summary>The scenes dropdown (an ImGui popup until menus move onto Kettle.UI).</summary>
        static void ScenesPopup()
        {
            if (openScenes) { ImGui.OpenPopup("##scenes"); openScenes = false; ProjectScenes(); }
            ImGui.SetNextWindowPos(scenesAt, ImGuiCond.Always);
            if (!ImGui.BeginPopup("##scenes")) return;
            var t = Theme.Current;
            var list = ProjectScenes();
            bool build = true, any = false;
            ImGui.PushStyleColor(ImGuiCol.Text, t.TextDim); ImGui.TextUnformatted("In the build"); ImGui.PopStyleColor();
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                if (build && s.BuildIndex < 0)
                {
                    build = false;
                    ImGui.Separator();
                    ImGui.PushStyleColor(ImGuiCol.Text, t.TextDim); ImGui.TextUnformatted("Other scenes"); ImGui.PopStyleColor();
                }
                any = true;
                bool current = SceneRegistry.Active != null && SceneRegistry.Active.Path == s.Path;
                if (ImGui.MenuItem(s.Name, s.BuildIndex >= 0 ? s.BuildIndex.ToString() : null, current) && !current)
                    Notify(OpenScene(s.Path));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.Path + (AssetLoader.Db != null && AssetLoader.Db.IsEdited(s.Path) ? "\nchanged in the edit layer" : ""));
            }
            if (!any) ImGui.TextDisabled("No scenes found");
            ImGui.Separator();
            if (ImGui.MenuItem("New scene…"))
            {
                // the name is typed in the command bar
                SetCommandText("new-scene "); commandFocus = true; commandOpen = true;
            }
            ImGui.EndPopup();
        }

        const string GroundMaterialYaml = @"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!21 &2100000
Material:
  serializedVersion: 8
  m_ObjectHideFlags: 0
  m_Name: Ground
  m_Shader: {fileID: 46, guid: 0000000000000000f000000000000000, type: 0}
  m_SavedProperties:
    serializedVersion: 3
    m_TexEnvs: []
    m_Ints: []
    m_Floats:
    - _Glossiness: 0.1
    - _Metallic: 0
    m_Colors:
    - _Color: {r: 0.36, g: 0.47, b: 0.3, a: 1}
";

        const string NewSceneYaml = @"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!1 &100
GameObject:
  m_ObjectHideFlags: 0
  serializedVersion: 6
  m_Component:
  - component: {fileID: 101}
  - component: {fileID: 102}
  m_Layer: 0
  m_Name: Main Camera
  m_TagString: MainCamera
  m_IsActive: 1
--- !u!4 &101
Transform:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 100}
  serializedVersion: 2
  m_LocalRotation: {x: 0.17364818, y: 0, z: 0, w: 0.9848077}
  m_LocalPosition: {x: 0, y: 6, z: -14}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_Children: []
  m_Father: {fileID: 0}
--- !u!20 &102
Camera:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 100}
  m_Enabled: 1
  serializedVersion: 2
  m_ClearFlags: 1
  m_BackGroundColor: {r: 0.53, g: 0.68, b: 0.85, a: 0}
  near clip plane: 0.3
  far clip plane: 1000
  field of view: 60
  orthographic: 0
  m_Depth: -1
--- !u!1 &200
GameObject:
  m_ObjectHideFlags: 0
  serializedVersion: 6
  m_Component:
  - component: {fileID: 201}
  - component: {fileID: 202}
  m_Layer: 0
  m_Name: Sun
  m_TagString: Untagged
  m_IsActive: 1
--- !u!4 &201
Transform:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 200}
  serializedVersion: 2
  m_LocalRotation: {x: 0.40821788, y: -0.23456968, z: 0.10938163, w: 0.8754261}
  m_LocalPosition: {x: 0, y: 10, z: 0}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_Children: []
  m_Father: {fileID: 0}
--- !u!108 &202
Light:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 200}
  m_Enabled: 1
  serializedVersion: 12
  m_Type: 1
  m_Color: {r: 1, g: 0.95, b: 0.85, a: 1}
  m_Intensity: 0.85
  m_Range: 10
  m_SpotAngle: 30
  m_Shadows:
    m_Type: 2
    m_Strength: 0.8
    m_Bias: 0.05
    m_NormalBias: 0.4
    m_NearPlane: 0.2
--- !u!1 &300
GameObject:
  m_ObjectHideFlags: 0
  serializedVersion: 6
  m_Component:
  - component: {fileID: 301}
  - component: {fileID: 302}
  - component: {fileID: 303}
  m_Layer: 0
  m_Name: Ground
  m_TagString: Untagged
  m_IsActive: 1
--- !u!4 &301
Transform:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 300}
  serializedVersion: 2
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalPosition: {x: 0, y: 0, z: 0}
  m_LocalScale: {x: 5, y: 1, z: 5}
  m_Children: []
  m_Father: {fileID: 0}
--- !u!33 &302
MeshFilter:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 300}
  m_Mesh: {fileID: 10209, guid: 0000000000000000e000000000000000, type: 0}
--- !u!23 &303
MeshRenderer:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 300}
  m_Enabled: 1
  m_CastShadows: 1
  m_ReceiveShadows: 1
  m_Materials:
  - {fileID: 10303, guid: 0000000000000000f000000000000000, type: 0}
";
    }
}
