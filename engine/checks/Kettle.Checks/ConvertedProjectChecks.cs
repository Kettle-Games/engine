using System.Text;
using Kettle.Kernel;
using System.Numerics;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;
using Rect = Kettle.UI.Rect;

namespace Kettle.Checks;

/// <summary>A project made by `kettle convert-unity` in the studio: a small Unity-shaped game (the yard of
/// <see cref="UnityChecks.MakeProject"/> plus a menu scene that starts it, a script whose fields name a sprite and a
/// material, and prefab instances) converted, then opened as the editor opens it.</summary>
static class ConvertedProjectChecks
{
    const string MenuScript = "aaaa0000000000000000000000000031", Logo = "aaaa0000000000000000000000000032", MenuScene = "aaaa0000000000000000000000000033";

    /// <summary>The yard with a menu in front of it: Menu (first in the build) loads Yard by name after a moment.</summary>
    internal static void MakeGame(string root)
    {
        UnityChecks.MakeProject(root);
        UnityChecks.Write(root, "Assets/Scripts/MenuStart.cs", """
            using UnityEngine;
            using UnityEngine.SceneManagement;

            public class MenuStart : MonoBehaviour
            {
                public string firstScene = "Yard";
                [Range(0, 5)] public float wait = 0.25f;
                public Sprite logo;
                public Material look;
                [SerializeField] int shown;
                float waited;

                void Update()
                {
                    waited += Time.deltaTime;
                    if (waited >= wait && shown++ == 0) SceneManager.LoadScene(firstScene);
                }
            }
            """, MenuScript);

        // a 4×4 logo picture, imported as a sprite
        var rgba = new byte[4 * 4 * 4];
        for (int i = 0; i < 16; i++) { rgba[i * 4] = 230; rgba[i * 4 + 1] = (byte)(i * 16); rgba[i * 4 + 2] = 40; rgba[i * 4 + 3] = 255; }
        Directory.CreateDirectory(Path.Combine(root, "Assets/UI"));
        Kettle.Platform.GpuDevice.WritePng(Path.Combine(root, "Assets/UI/Logo.png"), rgba, 4, 4);
        File.WriteAllText(Path.Combine(root, "Assets/UI/Logo.png.meta"),
            $"fileFormatVersion: 2\nguid: {Logo}\nTextureImporter:\n  spriteMode: 1\n  spritePixelsToUnits: 100\n");

        var sb = new StringBuilder(UnityChecks.Header);
        sb.Append("--- !u!1 &100\nGameObject:\n  m_Name: Main Camera\n  m_Component:\n  - component: {fileID: 101}\n  - component: {fileID: 102}\n  m_IsActive: 1\n");
        sb.Append("--- !u!4 &101\nTransform:\n  m_GameObject: {fileID: 100}\n  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}\n  m_LocalPosition: {x: 0, y: 1, z: -6}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Children: []\n  m_Father: {fileID: 0}\n");
        sb.Append("--- !u!20 &102\nCamera:\n  m_GameObject: {fileID: 100}\n  m_Enabled: 1\n  m_BackGroundColor: {r: 0.15, g: 0.1, b: 0.2, a: 1}\n  near clip plane: 0.3\n  far clip plane: 100\n  field of view: 50\n  m_Depth: -1\n");
        sb.Append("--- !u!1 &200\nGameObject:\n  m_Name: Title\n  m_Component:\n  - component: {fileID: 201}\n  - component: {fileID: 202}\n  m_IsActive: 1\n");
        sb.Append("--- !u!4 &201\nTransform:\n  m_GameObject: {fileID: 200}\n  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}\n  m_LocalPosition: {x: 0, y: 1, z: 0}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Children: []\n  m_Father: {fileID: 0}\n");
        sb.Append("--- !u!114 &202\nMonoBehaviour:\n  m_GameObject: {fileID: 200}\n  m_Enabled: 1\n");
        sb.Append($"  m_Script: {{fileID: 11500000, guid: {MenuScript}, type: 3}}\n  m_Name: \n  firstScene: Yard\n  wait: 0.5\n");
        sb.Append($"  logo: {{fileID: 21300000, guid: {Logo}, type: 3}}\n  look: {{fileID: 2100000, guid: aaaa0000000000000000000000000004, type: 2}}\n  shown: 0\n");
        // a lamp from the yard's prefab, beside the title
        sb.Append("--- !u!1001 &300\nPrefabInstance:\n  m_Modification:\n    m_TransformParent: {fileID: 0}\n    m_Modifications:\n");
        sb.Append("    - target: {fileID: 11, guid: aaaa0000000000000000000000000006, type: 3}\n      propertyPath: m_LocalPosition.x\n      value: 2\n      objectReference: {fileID: 0}\n");
        sb.Append("    m_RemovedComponents: []\n  m_SourcePrefab: {fileID: 100100000, guid: aaaa0000000000000000000000000006, type: 3}\n");
        UnityChecks.Write(root, "Assets/Scenes/Menu.unity", sb.ToString(), MenuScene);

        File.WriteAllText(Path.Combine(root, "ProjectSettings/EditorBuildSettings.asset"), UnityChecks.Header
            + "--- !u!1045 &1\nEditorBuildSettings:\n  m_Scenes:\n"
            + $"  - enabled: 1\n    path: Assets/Scenes/Menu.unity\n    guid: {MenuScene}\n"
            + "  - enabled: 1\n    path: Assets/Scenes/Yard.unity\n    guid: aaaa0000000000000000000000000010\n");
    }

    /// <summary>Makes the game and converts it with the kettle command, as a person would. Returns the project folder.</summary>
    internal static string Converted(string name)
    {
        string root = Paths.Scratch(name + "-unity"), outDir = Paths.Scratch(name);
        MakeGame(root);
        var (code, text) = MeadowChecks.Kettle("convert-unity", "--from", root, "--out", outDir, "--name", "Yard");
        Expect.Equal(0, code, "kettle convert-unity\n" + text);
        return outDir;
    }

    [Check("editor-converted-project", Slow = true, Order = 64)]
    static void ConvertedProject()
    {
        string dir = Converted("converted-project");
        var project = Project.Load(dir);
        Expect.That(project.Scenes.SequenceEqual(new[] { "scenes/Menu.scene.json", "scenes/Yard.scene.json" }) && project.StartScene == "scenes/Menu.scene.json",
            "the build's scenes in order, starting at the menu: " + string.Join(", ", project.Scenes));

        // the studio on it: the scenes as tabs, the menu's script with its fields, a sprite field showing its picture
        using (var k = Kernel.Kernel.Open(dir))
        {
            new LiveBridge(k, new Runtime { Deterministic = true }).Start();
            var c = EditorChecks.CanvasAt(1, out _);
            var studio = new StudioShell(k);
            var d = new EditorChecks.Driver(studio, c);
            void Idle(int n = 2) { for (int i = 0; i < n; i++) d.Frame(new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f }); }
            Idle();
            Expect.Equal("scenes/Menu.scene.json", k.ActiveScene, "the studio opens the start scene");
            Expect.That(studio.Find("scene Menu") != null && studio.Find("scene Yard") != null, "the project's scenes are tabs over the hierarchy");
            k.Run("select Title", Who.Script);
            Idle();
            if (studio.Find("field MenuStart.firstScene") == null) d.Click(studio.Find("card MenuStart")!.Value.Center);
            Expect.That(studio.Find("field MenuStart.firstScene") != null && studio.Find("field MenuStart.wait") != null, "the converted script's fields");
            var show = studio.Find("show MenuStart.logo") ?? throw new CheckFailed("the sprite field has no picture to show it by");
            Expect.That(studio.Find("show MenuStart.firstScene") == null, "plain text isn't taken for a file");
            d.Click(show.Center);
            Expect.That(studio.File == "Assets/UI/Logo.png" && studio.Folder == "Assets/UI" && studio.BottomTab == 0,
                $"clicking the picture shows the sprite in the project window ({studio.File} in {studio.Folder})");
            d.Click(studio.Find("scene Yard")!.Value.Center);
            Expect.Equal("scenes/Yard.scene.json", k.ActiveScene, "a scene tab opens that scene");
            studio.Dispose();
        }

        // the editor program: the menu plays, loads the yard by name, and the editor follows; "From start" goes back
        File.WriteAllText(Path.Combine(dir, "play.kcmd"), """
            shell studio
            frames 2
            snapshot menu.json
            frames 60
            snapshot yard.json
            scenes
            click "From start"
            frames 2
            snapshot again.json
            click "scene Yard"
            frames 2
            snapshot opened.json
            """);
        // the project's Unity .inputactions (the converter's input/Controls and this one) load in the editor as in the player (Bards' player reads its actions from it)
        File.WriteAllText(Path.Combine(dir, "Probe.inputactions"), """
            { "name": "Probe", "maps": [ { "name": "Player", "id": "11111111-0000-0000-0000-000000000001",
              "actions": [ { "name": "Jump", "type": "Button", "id": "11111111-0000-0000-0000-000000000003" } ],
              "bindings": [ { "name": "", "path": "<Keyboard>/space", "action": "Jump", "isComposite": false, "isPartOfComposite": false } ] } ] }
            """);
        string outDir = Path.Combine(dir, "out");
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", dir, "--script", "play.kcmd", "--no-render", "--out", outDir);
        Expect.Equal(0, code, "kettle --script play.kcmd\n" + text);
        Expect.That(text.Contains("compiled 2 script files") && text.Contains("2 script types"), "the converted scripts compile in the editor:\n" + text);
        Expect.That(text.Contains("input: 2 action asset(s)"), "the editor loads the project's .inputactions, as the player does:\n" + text);
        string Scene(string file, string part)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, file)));
            using var scene = System.Text.Json.JsonDocument.Parse(doc.RootElement.GetProperty(part).GetString()!);
            return scene.RootElement.GetProperty("name").GetString();
        }
        Expect.That(Scene("menu.json", "saved") == "Menu" && Scene("menu.json", "live") == "Menu", "it starts at the menu");
        Expect.That(Scene("yard.json", "live") == "Yard" && Scene("yard.json", "saved") == "Yard" && text.Contains("the game went to scenes/Yard.scene.json: the editor follows"),
            "the menu loads the yard by name (SceneManager.LoadScene) and the editor follows the game there");
        var openAfter = System.Text.RegularExpressions.Regex.Match(text, @"\d+  scenes\r?\n((?:\s+scenes/\S+.*\r?\n)+)").Groups[1].Value.Trim();
        Expect.Equal("scenes/Yard.scene.json (active)", openAfter, "and the editor has the yard open alone (the menu closed, as picking a scene does)");
        Expect.That(Scene("again.json", "live") == "Menu" && Scene("again.json", "saved") == "Menu", "From start plays from the menu again");
        Expect.That(Scene("opened.json", "live") == "Yard" && Scene("opened.json", "saved") == "Yard", "opening a scene in the editor loads it live in place of the game's");
        Note.Add("converted menu + yard: scene tabs, script fields, sprite field shown in the project; the editor follows the game's LoadScene; From start");
    }
}
