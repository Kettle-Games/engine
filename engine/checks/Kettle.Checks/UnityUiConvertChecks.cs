using System.Numerics;
using System.Text;
using Kettle.Audio;
using Kettle.GameUI;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Unity.Import;

namespace Kettle.Checks;

// A made-up Unity menu scene, as Unity writes one, converted: its canvas, panel, title, buttons (one locked), a
// switched-off image and an input field the converter can't bring over yet; a speaker and a ring of line.
static class UnityUiConvertChecks
{
    const string ImageGuid = "fe87c0e1cc204ed48ad3b37840f39efc", ButtonGuid = "4e29b1a8efbd4b44bb3f3716e73f07ff",
        TextGuid = "f4688fdb7df04437aeb418b961361dc5", ScalerGuid = "0cd44c1031e13a943bb63640046fad76", InputGuid = "2da0c512f12947e489f739169773d7ca";

    static string Go(long id, string name, params long[] comps) => $"--- !u!1 &{id}\nGameObject:\n  m_Name: {name}\n  m_Component:\n"
        + string.Concat(comps.Select(c => $"  - component: {{fileID: {c}}}\n")) + "  m_IsActive: 1\n";

    static string Rt(long id, long go, long father, string anchorMin, string anchorMax, string anchored, string size, string pivot = "{x: 0.5, y: 0.5}") =>
        $"--- !u!224 &{id}\nRectTransform:\n  m_GameObject: {{fileID: {go}}}\n  m_LocalRotation: {{x: 0, y: 0, z: 0, w: 1}}\n  m_LocalPosition: {{x: 0, y: 0, z: 0}}\n"
        + $"  m_LocalScale: {{x: 1, y: 1, z: 1}}\n  m_Children: []\n  m_Father: {{fileID: {father}}}\n  m_AnchorMin: {anchorMin}\n  m_AnchorMax: {anchorMax}\n"
        + $"  m_AnchoredPosition: {anchored}\n  m_SizeDelta: {size}\n  m_Pivot: {pivot}\n";

    static string Package(long id, long go, string guid, string cls, string body, bool enabled = true) =>
        $"--- !u!114 &{id}\nMonoBehaviour:\n  m_GameObject: {{fileID: {go}}}\n  m_Enabled: {(enabled ? 1 : 0)}\n  m_Script: {{fileID: 11500000, guid: {guid}, type: 3}}\n"
        + $"  m_Name: \n  m_EditorClassIdentifier: {cls}\n" + body;

    static string CanvasRenderer(long id, long go) => $"--- !u!222 &{id}\nCanvasRenderer:\n  m_GameObject: {{fileID: {go}}}\n  m_CullTransparentMesh: 1\n";

    static string Image(string color, bool enabled = true, long id = 0, long go = 0) => Package(id, go, ImageGuid, "UnityEngine.UI::UnityEngine.UI.Image",
        $"  m_Material: {{fileID: 0}}\n  m_Color: {color}\n  m_RaycastTarget: 1\n  m_Sprite: {{fileID: 0}}\n  m_Type: 0\n  m_PreserveAspect: 0\n  m_FillCenter: 1\n"
        + "  m_FillMethod: 4\n  m_FillAmount: 1\n  m_FillClockwise: 1\n  m_FillOrigin: 0\n  m_PixelsPerUnitMultiplier: 1\n", enabled);

    static string Button(long id, long go, long graphic, bool interactable) => Package(id, go, ButtonGuid, "UnityEngine.UI::UnityEngine.UI.Button",
        $"  m_Navigation:\n    m_Mode: 3\n  m_Transition: 1\n  m_Colors:\n    m_NormalColor: {{r: 1, g: 1, b: 1, a: 1}}\n    m_ColorMultiplier: 1\n"
        + $"  m_Interactable: {(interactable ? 1 : 0)}\n  m_TargetGraphic: {{fileID: {graphic}}}\n  m_OnClick:\n    m_PersistentCalls:\n      m_Calls: []\n");

    static string Text(long id, long go, string text, float size, int h, int v, int style) => Package(id, go, TextGuid, "Unity.TextMeshPro::TMPro.TextMeshProUGUI",
        $"  m_Color: {{r: 1, g: 1, b: 1, a: 1}}\n  m_RaycastTarget: 1\n  m_text: {text}\n  m_fontColor: {{r: 1, g: 0.92, b: 0.75, a: 1}}\n  m_fontSize: {size}\n"
        + $"  m_fontStyle: {style}\n  m_HorizontalAlignment: {h}\n  m_VerticalAlignment: {v}\n  m_textAlignment: 65535\n  m_TextWrappingMode: 1\n"
        + "  m_overflowMode: 0\n  m_isRichText: 1\n  m_enableAutoSizing: 0\n  m_fontSizeMin: 18\n  m_fontSizeMax: 72\n  m_margin: {x: 0, y: 0, z: 0, w: 0}\n");

    internal static string MakeMenu(string root)
    {
        var sb = new StringBuilder(UnityChecks.Header);
        sb.Append(Go(1, "Main Camera", 2, 3)).Append($"--- !u!4 &2\nTransform:\n  m_GameObject: {{fileID: 1}}\n  m_LocalRotation: {{x: 0, y: 0, z: 0, w: 1}}\n  m_LocalPosition: {{x: 0, y: 1, z: -10}}\n  m_LocalScale: {{x: 1, y: 1, z: 1}}\n  m_Children: []\n  m_Father: {{fileID: 0}}\n");
        sb.Append("--- !u!20 &3\nCamera:\n  m_GameObject: {fileID: 1}\n  m_Enabled: 1\n  m_BackGroundColor: {r: 0.1, g: 0.1, b: 0.1, a: 1}\n  near clip plane: 0.3\n  far clip plane: 100\n  field of view: 60\n");
        // the canvas: Unity saves a root canvas's rectangle and scale as zeros (the canvas drives them)
        sb.Append(Go(10, "Canvas", 11, 12, 13, 14)).Append(Rt(11, 10, 0, "{x: 0, y: 0}", "{x: 0, y: 0}", "{x: 0, y: 0}", "{x: 0, y: 0}", "{x: 0, y: 0}").Replace("m_LocalScale: {x: 1, y: 1, z: 1}", "m_LocalScale: {x: 0, y: 0, z: 0}"));
        sb.Append("--- !u!223 &12\nCanvas:\n  m_GameObject: {fileID: 10}\n  m_Enabled: 1\n  m_RenderMode: 0\n  m_Camera: {fileID: 0}\n  m_PlaneDistance: 100\n  m_PixelPerfect: 0\n  m_OverrideSorting: 0\n  m_SortingOrder: 3\n  m_AdditionalShaderChannelsFlag: 25\n");
        sb.Append(Package(13, 10, ScalerGuid, "UnityEngine.UI::UnityEngine.UI.CanvasScaler",
            "  m_UiScaleMode: 1\n  m_ReferencePixelsPerUnit: 100\n  m_ScaleFactor: 1\n  m_ReferenceResolution: {x: 1280, y: 720}\n  m_ScreenMatchMode: 0\n  m_MatchWidthOrHeight: 0.5\n  m_PhysicalUnit: 3\n  m_FallbackScreenDPI: 96\n  m_DefaultSpriteDPI: 96\n  m_DynamicPixelsPerUnit: 1\n"));
        sb.Append(Package(14, 10, "dc42784cf147c0c48a680349fa168899", "UnityEngine.UI::UnityEngine.UI.GraphicRaycaster", "  m_IgnoreReversedGraphics: 1\n"));
        sb.Append(Go(20, "Panel", 21, 22, 23)).Append(Rt(21, 20, 11, "{x: 0.5, y: 0.5}", "{x: 0.5, y: 0.5}", "{x: 0, y: 40}", "{x: 600, y: 300}"));
        sb.Append(CanvasRenderer(22, 20)).Append(Image("{r: 0.1, g: 0.12, b: 0.25, a: 0.92}", id: 23, go: 20));
        sb.Append(Go(30, "Title", 31, 32, 33)).Append(Rt(31, 30, 21, "{x: 0, y: 1}", "{x: 1, y: 1}", "{x: 0, y: -10}", "{x: 0, y: 80}", "{x: 0.5, y: 1}"));
        sb.Append(CanvasRenderer(32, 30)).Append(Text(33, 30, "Menu", 56, 2, 512, 1));
        sb.Append(Go(40, "Play", 41, 42, 43, 44)).Append(Rt(41, 40, 21, "{x: 0.5, y: 0.5}", "{x: 0.5, y: 0.5}", "{x: 0, y: -60}", "{x: 240, y: 60}"));
        sb.Append(CanvasRenderer(42, 40)).Append(Image("{r: 0.95, g: 0.55, b: 0.2, a: 1}", id: 43, go: 40)).Append(Button(44, 40, 43, true));
        sb.Append(Go(50, "Locked", 51, 52, 53, 54)).Append(Rt(51, 50, 21, "{x: 0.5, y: 0.5}", "{x: 0.5, y: 0.5}", "{x: 0, y: -120}", "{x: 240, y: 50}"));
        sb.Append(CanvasRenderer(52, 50)).Append(Image("{r: 0.7, g: 0.7, b: 0.7, a: 1}", id: 53, go: 50)).Append(Button(54, 50, 53, false));
        sb.Append(Go(60, "Ghost", 61, 62, 63)).Append(Rt(61, 60, 21, "{x: 0.5, y: 0.5}", "{x: 0.5, y: 0.5}", "{x: 200, y: 0}", "{x: 80, y: 80}"));
        sb.Append(CanvasRenderer(62, 60)).Append(Image("{r: 1, g: 0, b: 0, a: 1}", enabled: false, id: 63, go: 60));
        sb.Append(Go(70, "Code", 71, 73)).Append(Rt(71, 70, 21, "{x: 0.5, y: 0.5}", "{x: 0.5, y: 0.5}", "{x: -200, y: 0}", "{x: 120, y: 40}"));
        sb.Append(Package(73, 70, InputGuid, "Unity.TextMeshPro::TMPro.TMP_InputField", "  m_CharacterLimit: 6\n"));
        // a speaker and a ring of line beside the menu
        sb.Append(Go(80, "Speaker", 81, 82, 83)).Append("--- !u!4 &81\nTransform:\n  m_GameObject: {fileID: 80}\n  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}\n  m_LocalPosition: {x: 3, y: 0, z: 0}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Children: []\n  m_Father: {fileID: 0}\n");
        sb.Append("--- !u!82 &82\nAudioSource:\n  m_GameObject: {fileID: 80}\n  m_Enabled: 1\n  serializedVersion: 4\n  OutputAudioMixerGroup: {fileID: 0}\n  m_audioClip: {fileID: 0}\n  m_PlayOnAwake: 0\n  m_Volume: 0.5\n  m_Pitch: 1\n  Loop: 1\n  Mute: 0\n"
            + "  Priority: 64\n  DopplerLevel: 0\n  MinDistance: 2\n  MaxDistance: 30\n  Pan2D: 0\n  rolloffMode: 1\n  BypassEffects: 0\n  BypassListenerEffects: 0\n  BypassReverbZones: 0\n"
            + "  panLevelCustomCurve:\n    serializedVersion: 2\n    m_Curve:\n    - serializedVersion: 3\n      time: 0\n      value: 1\n      inSlope: 0\n      outSlope: 0\n    m_PreInfinity: 2\n");
        sb.Append("--- !u!81 &83\nAudioListener:\n  m_GameObject: {fileID: 80}\n  m_Enabled: 1\n");
        sb.Append(Go(90, "Ring", 91, 92)).Append("--- !u!4 &91\nTransform:\n  m_GameObject: {fileID: 90}\n  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}\n  m_LocalPosition: {x: 0, y: 1, z: 0}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Children: []\n  m_Father: {fileID: 0}\n");
        sb.Append("--- !u!120 &92\nLineRenderer:\n  serializedVersion: 3\n  m_GameObject: {fileID: 90}\n  m_Enabled: 1\n  m_CastShadows: 0\n  m_Materials:\n  - {fileID: 0}\n"
            + "  m_Positions:\n  - {x: 1, y: 0, z: 0}\n  - {x: 0, y: 1, z: 0}\n  - {x: -1, y: 0, z: 0}\n  - {x: 0, y: -1, z: 0}\n"
            + "  m_Parameters:\n    serializedVersion: 3\n    widthMultiplier: 0.4\n    widthCurve:\n      serializedVersion: 2\n      m_Curve:\n      - serializedVersion: 3\n        time: 0\n        value: 0.5\n      - serializedVersion: 3\n        time: 1\n        value: 0.5\n"
            + "    numCornerVertices: 0\n    numCapVertices: 8\n    alignment: 1\n    textureMode: 0\n    generateLightingData: 0\n  m_UseWorldSpace: 0\n  m_Loop: 1\n");
        UnityChecks.Write(root, "Assets/Menu.unity", sb.ToString(), "bbbb0000000000000000000000000001");
        return "Assets/Menu.unity";
    }

    [Check("unity-convert-ui", Order = 46)]
    static void ConvertMenu()
    {
        string root = Paths.Scratch("unity-menu-project"), outDir = Paths.Scratch("unity-menu-converted");
        string menu = MakeMenu(root);
        var conv = new UnityConverter(new UnityProject(root), outDir);
        conv.ConvertScene(menu, out var written);
        string first = File.ReadAllText(Path.Combine(outDir, written));
        new UnityConverter(new UnityProject(root), outDir).ConvertScene(menu, out _);
        Expect.Equal(first, File.ReadAllText(Path.Combine(outDir, written)), "converting twice gives the same scene");
        var report = conv.Report;
        Expect.That(!report.Skipped.ContainsKey("TMP_InputField"), "the input field is brought over");
        Expect.That(!report.Skipped.ContainsKey("RectTransform") && !report.Skipped.ContainsKey("MonoBehaviour"), "nothing else is left behind: " + string.Join(", ", report.Skipped.Keys));

        const int W = 640, H = 360;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        AudioModule.Register(r.Types);
        var ui = GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = W; ui.Height = H;
        var scene = r.Load(SceneFormat.Load(Path.Combine(outDir, written)), "Menu");
        Expect.Equal(0, r.Problems.Count, "loads without problems: " + string.Join("; ", r.Problems));
        Entity Find(string name) => scene.roots.SelectMany(Walk).FirstOrDefault(e => e.name == name) ?? throw new CheckFailed($"no object \"{name}\"");
        static IEnumerable<Entity> Walk(Entity e) { yield return e; foreach (var c in e.children) foreach (var d in Walk(c)) yield return d; }

        r.Step();
        var canvas = Find("Canvas").GetComponent<Canvas>();
        Expect.That(canvas != null && canvas.sortingOrder == 3, "the canvas and its sorting order");
        Expect.That(MathF.Abs(canvas.scaleFactor - 0.5f) < 1e-5f, $"its scaler: 640×360 against 1280×720 → {canvas.scaleFactor}");
        var panel = (RectTransform)Find("Panel").transform;
        Expect.That(Near(panel.canvasRect, new Rect(340, 250, 600, 300)), $"the panel is centred, 40 up: {panel.canvasRect}");
        var title = (RectTransform)Find("Title").transform;
        Expect.That(Near(title.canvasRect, new Rect(340, 460, 600, 80)), $"the title spans the panel's top: {title.canvasRect}");
        var text = title.GetComponent<TextMeshProUGUI>();
        Expect.That(text.text == "Menu" && text.fontSize == 56 && text.alignment == TextAlignmentOptions.Center && text.fontStyle == FontStyles.Bold,
            $"its text: \"{text.text}\" {text.fontSize} {text.alignment} {text.fontStyle}");
        var play = Find("Play").GetComponent<Button>();
        Expect.That(play.interactable && play.targetGraphic == play.GetComponent<Image>(), "the play button, its image its target");
        var locked = Find("Locked").GetComponent<Button>();
        Expect.That(!locked.interactable && !locked.IsInteractable(), "the locked button can't be pressed");
        var code = Find("Code").GetComponent<TMP_InputField>();
        Expect.That(code != null && code.characterLimit == 6, "the room-code field, six characters at most");
        var ghost = Find("Ghost").GetComponent<Image>();
        Expect.That(ghost != null && !ghost.enabled, "the switched-off image stays off");
        var source = Find("Speaker").GetComponent<AudioSource>();
        Expect.That(source.volume == 0.5f && source.loop && !source.playOnAwake && source.spatialBlend == 1 && source.maxDistance == 30 && source.minDistance == 2
            && source.rolloffMode == AudioRolloffMode.Linear && source.priority == 64, "the audio source's settings");
        Expect.That(Find("Speaker").GetComponent<AudioListener>() != null, "the listener");
        var ring = Find("Ring").GetComponent<LineRenderer>();
        Expect.That(ring.positionCount == 4 && ring.GetPosition(2) == new Vector3(-1, 0, 0) && ring.loop && !ring.useWorldSpace
            && MathF.Abs(ring.widthMultiplier - 0.2f) < 1e-5f && ring.alignment == LineAlignment.TransformZ, "the ring's points and width");

        SceneRenderer rr;
        try { rr = RenderChecks.NewRenderer(W, H); }
        catch (SkipCheck e) { Note.Add("no picture: " + e.Message); return; }
        using (rr)
        using (var overlay = new GameUiOverlay(rr.Device, rr.Shaders, ui.Text, ui.Canvas))
        {
            rr.Overlay = overlay;
            ui.Drawer.Textures = overlay.Resolve;
            r.Step();
            var px = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Paths.Of("docs/status/m13-converted-menu.png"), px, W, H);
            (int r, int g, int b) At(int x, int y) { int i = (y * W + x) * 4; return (px[i], px[i + 1], px[i + 2]); }
            var inside = At(250, 150);
            Expect.That(inside.b > inside.r && inside.r + inside.g + inside.b < 200, $"the panel is drawn, dark blue ({inside})");
            var button = At(320, 190);
            Expect.That(button.r > 180 && button.r > button.b + 80, $"the play button is orange ({button})");
            var off = At(420, 160);
            Expect.That(!(off.r > 150 && off.g < 80), $"the switched-off image isn't drawn ({off})");
            int ink = 0;
            for (int y = 92; y < 128; y++) for (int x = 250; x < 390; x++) { var c = At(x, y); if (c.r > 200 && c.g > 180) ink++; }
            Expect.That(ink > 40, $"the title's glyphs are drawn ({ink} light pixels)");
        }
        Note.Add($"canvas, scaler, panel, title, two buttons (one locked), a switched-off image, an input field, a speaker and a ring brought over; left behind: {string.Join(", ", report.Skipped.Keys)}");
    }

    static bool Near(Rect a, Rect b) => MathF.Abs(a.x - b.x) < 0.01f && MathF.Abs(a.y - b.y) < 0.01f && MathF.Abs(a.width - b.width) < 0.01f && MathF.Abs(a.height - b.height) < 0.01f;
}
