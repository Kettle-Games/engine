using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Kettle.Formats;
using Kettle.Hosting;
using Kettle.Serialization;

namespace Kettle.Cli
{
    /// <summary>
    /// `kettle new &lt;folder&gt;` (G2): a project in Kettle's own formats. A scene (camera, sun, ground and a spinning cube),
    /// a scripts folder with that one behaviour, a material, the asset index (kettle.assets.json, no .meta files),
    /// settings and a README; then it opens in the editor (unless --no-open).
    /// </summary>
    public static class NewProject
    {
        const string BuiltinExtra = "0000000000000000e000000000000000", BuiltinDefault = "0000000000000000f000000000000000";

        public static int Create(string folder, string[] args)
        {
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
                throw new BuildFailed($"{folder} isn't empty: kettle new makes a project in a new or empty folder");
            string name = Arg(args, "--name") ?? Path.GetFileName(Path.GetFullPath(folder).TrimEnd('\\', '/'));
            Directory.CreateDirectory(folder);

            var ids = new Dictionary<string, (string guid, string importer, bool folder)>(StringComparer.Ordinal);
            string Id(string path, string importer = "DefaultImporter", bool isFolder = false)
            {
                var g = Guid.NewGuid().ToString("N");
                ids[path] = (g, importer, isFolder);
                return g;
            }
            foreach (var d in new[] { "Assets", "Assets/Scenes", "Assets/Scripts", "Assets/Materials", "Assets/Input" })
            {
                Directory.CreateDirectory(Path.Combine(folder, d));
                if (d != "Assets") Id(d, isFolder: true);
            }

            // the example behaviour
            string spinner = Id("Assets/Scripts/Spinner.cs", "MonoImporter");
            Write(folder, "Assets/Scripts/Spinner.cs", SpinnerCs);

            // the input map: InputSystem.actions (the "input" setting), Unity's .inputactions JSON
            Id("Assets/Input/Controls.inputactions", "ScriptedImporter");
            Write(folder, "Assets/Input/Controls.inputactions", ControlsJson);

            // materials and the scene, written in the Kettle format
            var ctx = new FormatContext { AssetPathOfGuid = g => ids.FirstOrDefault(kv => kv.Value.guid == g).Key };
            string ground = Id("Assets/Materials/Ground.mat"), accent = Id("Assets/Materials/Accent.mat");
            WriteDocument(folder, "Assets/Materials/Ground.mat", Material("Ground", "0.42, g: 0.55, b: 0.36"), KettleKind.Asset, ctx);
            WriteDocument(folder, "Assets/Materials/Accent.mat", Material("Accent", "0.95, g: 0.55, b: 0.2"), KettleKind.Asset, ctx);
            Id("Assets/Scenes/Main.unity");
            var scene = SceneYaml.Replace("{GROUND}", ground).Replace("{ACCENT}", accent).Replace("{SPINNER}", spinner)
                .Replace("{EXTRA}", BuiltinExtra).Replace("{DEFAULT}", BuiltinDefault);
            WriteDocument(folder, "Assets/Scenes/Main.unity", scene, KettleKind.Scene, ctx);

            // the asset index stands in for .meta files
            var sources = ids.Select(kv => new AssetIndex.Source
            {
                Path = kv.Key, Guid = kv.Value.guid, ImporterType = kv.Value.importer,
                Meta = kv.Value.folder ? UnityYaml.Parse($"fileFormatVersion: 2\nguid: {kv.Value.guid}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {{}}\n") : null,
            });
            Write(folder, KettleFormat.AssetIndexFileName, AssetIndex.Write(sources, ctx));

            var p = new KettleProject { Folder = Path.GetFullPath(folder).Replace('\\', '/').TrimEnd('/'), Name = name };
            p.StartScene = "Assets/Scenes/Main.unity";
            p.Scenes.Add(p.StartScene);
            p.Scripts.Add("Assets/Scripts");
            p.Edits = p.Folder;   // the editor saves into the project's own files
            p.Platforms.Add("win-x64");
            static System.Text.Json.JsonElement J(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();
            p.Settings["title"] = J(System.Text.Json.JsonSerializer.Serialize(name));
            // the project's defaults (ProjectDefaults in Kettle.Host reads them)
            p.Settings["theme"] = J("\"Frost\"");
            p.Settings["input"] = J("\"Assets/Input/Controls.inputactions\"");
            p.Settings["fixedTimestep"] = J("0.02");
            p.Settings["quality"] = J("{\"shadowDistance\": 80, \"shadowCascades\": 4, \"shadowResolution\": 2048, \"msaa\": 4, \"lodBias\": 2}");
            p.Save(Path.Combine(folder, KettleProject.FileName));
            Write(folder, "README.md", Readme.Replace("{NAME}", name));
            Write(folder, ".gitignore", ".kettle/\nbuilds/\nlogs/\n");
            Builder.Say($"made {name} in {p.Folder}: Assets/Scenes/Main.unity, Assets/Scripts/Spinner.cs");

            if (args.Contains("--no-open")) return 0;
            Builder.Say("opening it in the editor (scripts hot-reload while it runs)");
            return Program.Main(new[] { "edit", folder }.Concat(args.Where(a => a != "--name" && a != name)).ToArray());
        }

        static void Write(string folder, string rel, string text)
        {
            var f = Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllText(f, text.Replace("\r\n", "\n"));
        }

        static void WriteDocument(string folder, string rel, string yaml, KettleKind kind, FormatContext ctx)
            => Write(folder, rel, DocumentWriter.Write(UnityYaml.Parse(yaml.Replace("\r\n", "\n"), rel), kind, ctx));

        static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        static string Material(string name, string rgb) => $@"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!21 &2100000
Material:
  serializedVersion: 8
  m_ObjectHideFlags: 0
  m_Name: {name}
  m_Shader: {{fileID: 46, guid: {BuiltinDefault}, type: 0}}
  m_SavedProperties:
    serializedVersion: 3
    m_TexEnvs: []
    m_Ints: []
    m_Floats:
    - _Glossiness: 0.2
    - _Metallic: 0
    m_Colors:
    - _Color: {{r: {rgb}, a: 1}}
";

        const string SpinnerCs = @"using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>An example behaviour: turns its object. Change the speed in the editor's inspector, or edit this file
/// while the game runs: the change applies at once (hot reload).</summary>
public class Spinner : MonoBehaviour
{
    public float degreesPerSecond = 45f;
    public float bobHeight = 0.25f;

    Vector3 start;
    InputAction jump;

    void Start()
    {
        start = transform.position;
        // the project's input map (Assets/Input/Controls.inputactions, the ""input"" setting): hold Jump to spin faster
        jump = InputSystem.actions?.FindAction(""Jump"");
    }

    void Update()
    {
        float speed = jump != null && jump.IsPressed() ? degreesPerSecond * 4f : degreesPerSecond;
        transform.Rotate(0f, speed * Time.deltaTime, 0f);
        transform.position = start + Vector3.up * (Mathf.Sin(Time.time * 2f) * bobHeight);
    }
}
";

        const string ControlsJson = @"{
    ""name"": ""Controls"",
    ""maps"": [
        {
            ""name"": ""Player"",
            ""id"": ""6f1a2b3c-0000-4000-8000-000000000001"",
            ""actions"": [
                { ""name"": ""Move"", ""type"": ""Value"", ""id"": ""6f1a2b3c-0000-4000-8000-000000000011"", ""expectedControlType"": ""Vector2"" },
                { ""name"": ""Look"", ""type"": ""Value"", ""id"": ""6f1a2b3c-0000-4000-8000-000000000012"", ""expectedControlType"": ""Vector2"" },
                { ""name"": ""Jump"", ""type"": ""Button"", ""id"": ""6f1a2b3c-0000-4000-8000-000000000013"", ""expectedControlType"": ""Button"" },
                { ""name"": ""Interact"", ""type"": ""Button"", ""id"": ""6f1a2b3c-0000-4000-8000-000000000014"", ""expectedControlType"": ""Button"" }
            ],
            ""bindings"": [
                { ""name"": ""WASD"", ""path"": ""2DVector"", ""action"": ""Move"", ""isComposite"": true },
                { ""name"": ""up"", ""path"": ""<Keyboard>/w"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""name"": ""down"", ""path"": ""<Keyboard>/s"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""name"": ""left"", ""path"": ""<Keyboard>/a"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""name"": ""right"", ""path"": ""<Keyboard>/d"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""name"": ""Arrows"", ""path"": ""2DVector"", ""action"": ""Move"", ""isComposite"": true },
                { ""name"": ""up"", ""path"": ""<Keyboard>/upArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""name"": ""down"", ""path"": ""<Keyboard>/downArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""name"": ""left"", ""path"": ""<Keyboard>/leftArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""name"": ""right"", ""path"": ""<Keyboard>/rightArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
                { ""path"": ""<Gamepad>/leftStick"", ""action"": ""Move"" },
                { ""path"": ""<Mouse>/delta"", ""action"": ""Look"" },
                { ""path"": ""<Gamepad>/rightStick"", ""action"": ""Look"" },
                { ""path"": ""<Keyboard>/space"", ""action"": ""Jump"" },
                { ""path"": ""<Gamepad>/buttonSouth"", ""action"": ""Jump"" },
                { ""path"": ""<Keyboard>/e"", ""action"": ""Interact"" },
                { ""path"": ""<Gamepad>/buttonWest"", ""action"": ""Interact"" }
            ]
        }
    ],
    ""controlSchemes"": []
}
";

        const string Readme = @"# {NAME}

A Kettle project.

- `kettle edit .` opens it in the editor; `kettle run .` plays it; `kettle build .` makes a standalone Windows build
  in `builds/` (checked from a clean folder).
- **Scenes** are in `Assets/Scenes` (the start scene and the scene list are in `kettle.project.json`). They're Kettle
  JSON documents: one object per component, readable and diffable. The editor saves into them.
- **Scripts** are the C# files in `Assets/Scripts` (the `scripts` folders in `kettle.project.json`), compiled into one
  assembly. Behaviours derive from `MonoBehaviour` (Kettle's component API keeps Unity's names). While `kettle edit`
  runs, saving a script applies the change to the running game.
- **Asset IDs** live in `kettle.assets.json` (one line per asset); references between files use those IDs, so files
  can be moved by editing one line.
- **Settings** (`settings` in `kettle.project.json`): `title` is the window title; `theme` the editor's theme (Frost,
  Solid Dark, Daylight, High Contrast); `input` the input map, `Assets/Input/Controls.inputactions` (Move, Look, Jump,
  Interact for keyboard, mouse and gamepad), which scripts get as `InputSystem.actions`; `fixedTimestep` FixedUpdate's
  step; `quality` the shadows (distance, cascades, resolution), MSAA (1 or 4) and LOD bias.
- `.kettle/` holds build output and generated project files; it isn't part of the project.
";

        const string SceneYaml = @"%YAML 1.1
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
  m_LocalPosition: {x: 0, y: 3.5, z: -9}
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
  m_Intensity: 1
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
  m_LocalScale: {x: 3, y: 1, z: 3}
  m_Children: []
  m_Father: {fileID: 0}
--- !u!33 &302
MeshFilter:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 300}
  m_Mesh: {fileID: 10209, guid: {EXTRA}, type: 0}
--- !u!23 &303
MeshRenderer:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 300}
  m_Enabled: 1
  m_CastShadows: 1
  m_ReceiveShadows: 1
  m_Materials:
  - {fileID: 2100000, guid: {GROUND}, type: 2}
--- !u!1 &400
GameObject:
  m_ObjectHideFlags: 0
  serializedVersion: 6
  m_Component:
  - component: {fileID: 401}
  - component: {fileID: 402}
  - component: {fileID: 403}
  - component: {fileID: 404}
  m_Layer: 0
  m_Name: Spinning Cube
  m_TagString: Untagged
  m_IsActive: 1
--- !u!4 &401
Transform:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 400}
  serializedVersion: 2
  m_LocalRotation: {x: 0, y: 0.38268343, z: 0, w: 0.9238795}
  m_LocalPosition: {x: 0, y: 1.2, z: 0}
  m_LocalScale: {x: 1.5, y: 1.5, z: 1.5}
  m_Children: []
  m_Father: {fileID: 0}
--- !u!33 &402
MeshFilter:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 400}
  m_Mesh: {fileID: 10202, guid: {EXTRA}, type: 0}
--- !u!23 &403
MeshRenderer:
  m_ObjectHideFlags: 0
  m_GameObject: {fileID: 400}
  m_Enabled: 1
  m_CastShadows: 1
  m_ReceiveShadows: 1
  m_Materials:
  - {fileID: 2100000, guid: {ACCENT}, type: 2}
--- !u!114 &404
MonoBehaviour:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 400}
  m_Enabled: 1
  m_EditorHideFlags: 0
  m_Script: {fileID: 11500000, guid: {SPINNER}, type: 3}
  m_Name:
  m_EditorClassIdentifier:
  degreesPerSecond: 45
  bobHeight: 0.25
";
    }

    /// <summary>
    /// A project's script folders compiled as one assembly (G2): a generated .csproj under .kettle/scripts referencing
    /// the engine's component API (UnityCompat), so `dotnet build` and `dotnet watch` treat it like any project.
    /// </summary>
    public static class ScriptProject
    {
        public static string AssemblyName(KettleProject p) => p.Game?.Assembly ?? p.ScriptAssembly;

        public static string Write(KettleProject p)
        {
            string engine = KettleHost.FindEngineRoot() ?? throw new BuildFailed("building scripts needs the Kettle source checkout (KETTLE_ROOT)");
            string dir = Path.Combine(p.Folder, ".kettle", "scripts");
            Directory.CreateDirectory(dir);
            string asm = AssemblyName(p);
            var sb = new StringBuilder();
            sb.Append("<!-- Generated by kettle from kettle.project.json (\"scripts\"); rewritten on every build. -->\n");
            sb.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n");
            sb.Append("    <TargetFramework>net10.0</TargetFramework>\n    <Nullable>disable</Nullable>\n    <LangVersion>latest</LangVersion>\n");
            sb.Append($"    <AssemblyName>{asm}</AssemblyName>\n    <RootNamespace></RootNamespace>\n");
            sb.Append("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>\n    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>\n");
            sb.Append("    <NoWarn>$(NoWarn);CS0414;CS0649;CS0169;CS8632</NoWarn>\n");
            sb.Append($"    <BaseIntermediateOutputPath>{Esc(Path.Combine(dir, "obj"))}\\</BaseIntermediateOutputPath>\n");
            sb.Append("  </PropertyGroup>\n  <ItemGroup>\n");
            foreach (var s in p.Scripts)
                sb.Append($"    <Compile Include=\"{Esc(Path.Combine(p.Folder, s))}\\**\\*.cs\" LinkBase=\"{Esc(s)}\" />\n");
            sb.Append($"    <ProjectReference Include=\"{Esc(Path.Combine(engine, "src", "UnityCompat", "UnityCompat.csproj"))}\" />\n");
            sb.Append("  </ItemGroup>\n");
            // Netcode RPCs ([Rpc], [ServerRpc], [ClientRpc]) become network calls through the engine's source generator
            sb.Append($"  <Import Project=\"{Esc(Path.Combine(engine, "src", "Kettle.Net", "Generators", "Kettle.Net.Rpc.props"))}\" />\n");
            sb.Append("</Project>\n");
            string file = Path.Combine(dir, asm + ".csproj");
            if (!File.Exists(file) || File.ReadAllText(file) != sb.ToString()) File.WriteAllText(file, sb.ToString());
            return file;
        }

        /// <summary>A small host project (the engine plus the scripts as a project reference) so `dotnet watch` can apply
        /// script edits to the running game: what hosts/Bards is to Bards, generated for any project.</summary>
        public static string WriteHost(KettleProject p)
        {
            string engine = KettleHost.FindEngineRoot() ?? throw new BuildFailed("hot reload needs the Kettle source checkout");
            string scripts = Write(p);
            string dir = Path.Combine(p.Folder, ".kettle", "host");
            Directory.CreateDirectory(dir);
            string asm = p.ScriptAssembly.Replace(".Scripts", ".Dev");
            var proj = $@"<!-- Generated by kettle edit: runs the project with its scripts hot-reloading (dotnet watch). -->
<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <SelfContained>false</SelfContained>
    <AssemblyName>{asm}</AssemblyName>
    <Nullable>disable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <BaseIntermediateOutputPath>{Esc(Path.Combine(dir, "obj"))}\</BaseIntermediateOutputPath>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""{Esc(Path.Combine(engine, "src", "Kettle.Host", "Kettle.Host.csproj"))}"" />
    <ProjectReference Include=""{Esc(scripts)}"" />
  </ItemGroup>
</Project>
";
            var program = $@"// Generated by kettle edit.
return Kettle.Hosting.KettleHost.Run(Kettle.Hosting.KettleProject.Load(@""{p.Folder.Replace("\"", "\"\"")}""), args);
";
            string file = Path.Combine(dir, asm + ".csproj");
            if (!File.Exists(file) || File.ReadAllText(file) != proj) File.WriteAllText(file, proj);
            var prog = Path.Combine(dir, "Program.cs");
            if (!File.Exists(prog) || File.ReadAllText(prog) != program) File.WriteAllText(prog, program);
            return file;
        }

        static string Esc(string s) => s.Replace('/', '\\').Replace("&", "&amp;").Replace("<", "&lt;").Replace("\"", "&quot;");
    }
}
