using System.Numerics;
using Kettle.Audio;
using Kettle.GameUI;
using Kettle.Render;

namespace Kettle.Unity.Import;

// Unity's UI (RectTransform, Canvas, CanvasGroup and the UI and TextMesh Pro package scripts), audio sources and
// listeners, and line renderers, as the Kettle components of the same names. Package scripts aren't in a Unity project
// (they live in its package cache), so they're known by the class name Unity writes beside them
// (m_EditorClassIdentifier, "Assembly::Namespace.Type").
public sealed partial class UnityConverter
{
    static readonly Dictionary<string, string> PackageTypes = new(StringComparer.Ordinal)
    {
        ["UnityEngine.UI.Image"] = "Image",
        ["UnityEngine.UI.RawImage"] = "RawImage",
        ["UnityEngine.UI.Button"] = "Button",
        ["UnityEngine.UI.Toggle"] = "Toggle",
        ["UnityEngine.UI.ToggleGroup"] = "ToggleGroup",
        ["UnityEngine.UI.Slider"] = "Slider",
        ["UnityEngine.UI.CanvasScaler"] = "CanvasScaler",
        ["UnityEngine.UI.GraphicRaycaster"] = "GraphicRaycaster",
        ["UnityEngine.UI.RectMask2D"] = "RectMask2D",
        ["UnityEngine.UI.HorizontalLayoutGroup"] = "HorizontalLayoutGroup",
        ["UnityEngine.UI.VerticalLayoutGroup"] = "VerticalLayoutGroup",
        ["UnityEngine.UI.LayoutElement"] = "LayoutElement",
        ["UnityEngine.UI.ContentSizeFitter"] = "ContentSizeFitter",
        ["UnityEngine.UI.GridLayoutGroup"] = "GridLayoutGroup",
        ["UnityEngine.UI.ScrollRect"] = "ScrollRect",
        ["UnityEngine.UI.Scrollbar"] = "Scrollbar",
        ["UnityEngine.UI.Mask"] = "Mask",
        ["TMPro.TMP_InputField"] = "TMP_InputField",
        ["TMPro.TextMeshProUGUI"] = "TextMeshProUGUI",
        ["TMPro.TextMeshPro"] = "TextMeshPro",
        ["UnityEngine.EventSystems.EventSystem"] = "EventSystem",
        ["UnityEngine.EventSystems.StandaloneInputModule"] = "StandaloneInputModule",
        ["UnityEngine.InputSystem.UI.InputSystemUIInputModule"] = "InputSystemUIInputModule",
        ["Unity.Netcode.NetworkObject"] = "NetworkObject",
        ["Unity.Netcode.Components.NetworkTransform"] = "NetworkTransform",
        ["Unity.Netcode.NetworkManager"] = "NetworkManagerBehaviour",
    };

    static readonly string[] NetworkTransformFlags =
    [
        "Interpolate", "InLocalSpace", "SyncPositionX", "SyncPositionY", "SyncPositionZ", "SyncRotAngleX", "SyncRotAngleY", "SyncRotAngleZ",
        "SyncScaleX", "SyncScaleY", "SyncScaleZ", "UseHalfFloatPrecision", "UseQuaternionSynchronization", "UseQuaternionCompression",
        "SlerpPosition", "SwitchTransformSpaceWhenParented", "TickSyncChildren", "UseUnreliableDeltas",
        "PositionLerpSmoothing", "RotationLerpSmoothing", "ScaleLerpSmoothing", "AutoOwnerAuthorityTickOffset",
    ];
    static readonly string[] NetworkTransformNumbers = ["PositionThreshold", "RotAngleThreshold", "ScaleThreshold"];

    /// <summary>The package class a MonoBehaviour names ("TMPro.TMP_InputField"), or null.</summary>
    static string PackageClass(YNode body)
    {
        string id = body["m_EditorClassIdentifier"]?.Text;
        if (string.IsNullOrEmpty(id)) return null;
        int at = id.IndexOf("::", StringComparison.Ordinal);
        return at < 0 ? null : id[(at + 2)..];
    }

    // a package script: a Kettle component when Kettle has one; true if it was handled (kept or reported)
    bool PackageScript(Context cx, UnityObject co, ObjectData o)
    {
        string cls = PackageClass(co.Body);
        if (cls == null) return false;
        if (!PackageTypes.TryGetValue(cls, out var type))
        {
            Report.Skip(cls[(cls.LastIndexOf('.') + 1)..], "a package's script with no Kettle counterpart yet");
            return true;
        }
        var b = co.Body;
        var c = BehaviourData(cx, o, co, type);
        switch (type)
        {
            case "Image": Graphic(c, b, "m_Color"); ImageFields(c, b); Picture(cx, c, b, "m_Sprite"); break;
            case "RawImage": Graphic(c, b, "m_Color"); Picture(cx, c, b, "m_Texture"); break;
            case "TextMeshProUGUI": case "TextMeshPro": Graphic(c, b, "m_fontColor"); TextFields(c, b); break;
            case "Button": case "Toggle": case "Slider": case "Selectable": SelectableFields(cx, c, b); break;
            case "ToggleGroup": Flag(c, b, "m_AllowSwitchOff", "allowSwitchOff"); break;
            case "NetworkObject": Flag(c, b, "DontDestroyWithOwner", "DontDestroyWithOwner"); break;
            case "NetworkTransform":
                // Unity's is moved by the server unless its AuthorityMode is Owner (Kettle's default is the owner)
                c.Fields.Add(new("ownerAuthority", Value.Of(b["AuthorityMode"]?.Int() == 1)));
                // its settings keep their names (Kettle's NetworkTransform has them; notes/net.md says which it honours)
                foreach (var k in NetworkTransformFlags) Flag(c, b, k, k);
                foreach (var k in NetworkTransformNumbers) Num(c, b, k, k);
                break;
            case "CanvasScaler":
                Enum<CanvasScaler.ScaleMode>(c, b, "m_UiScaleMode", "uiScaleMode");
                Num(c, b, "m_ScaleFactor", "scaleFactor");
                Vec2(c, b, "m_ReferenceResolution", "referenceResolution");
                Enum<CanvasScaler.ScreenMatchMode>(c, b, "m_ScreenMatchMode", "screenMatchMode");
                Num(c, b, "m_MatchWidthOrHeight", "matchWidthOrHeight");
                Num(c, b, "m_ReferencePixelsPerUnit", "referencePixelsPerUnit");
                Enum<CanvasScaler.Unit>(c, b, "m_PhysicalUnit", "physicalUnit");
                Num(c, b, "m_FallbackScreenDPI", "fallbackScreenDPI");
                Num(c, b, "m_DefaultSpriteDPI", "defaultSpriteDPI");
                Num(c, b, "m_DynamicPixelsPerUnit", "dynamicPixelsPerUnit");
                break;
            case "GraphicRaycaster": Flag(c, b, "m_IgnoreReversedGraphics", "ignoreReversedGraphics"); break;
            case "RectMask2D": Vec4(c, b, "m_Padding", "padding"); break;
            case "HorizontalLayoutGroup": case "VerticalLayoutGroup":
                Enum<TextAnchor>(c, b, "m_ChildAlignment", "childAlignment");
                Num(c, b, "m_Spacing", "spacing");
                Flag(c, b, "m_ChildForceExpandWidth", "childForceExpandWidth");
                Flag(c, b, "m_ChildForceExpandHeight", "childForceExpandHeight");
                Flag(c, b, "m_ChildControlWidth", "childControlWidth");
                Flag(c, b, "m_ChildControlHeight", "childControlHeight");
                Flag(c, b, "m_ChildScaleWidth", "childScaleWidth");
                Flag(c, b, "m_ChildScaleHeight", "childScaleHeight");
                Flag(c, b, "m_ReverseArrangement", "reverseArrangement");
                if (b["m_Padding"] is { } pad && (pad["m_Left"]?.Int() ?? 0) + (pad["m_Right"]?.Int() ?? 0) + (pad["m_Top"]?.Int() ?? 0) + (pad["m_Bottom"]?.Int() ?? 0) != 0)
                    Report.Skip("layout group padding", "not saved by Kettle yet (none)");
                break;
            case "LayoutElement":
                Flag(c, b, "m_IgnoreLayout", "ignoreLayout");
                Num(c, b, "m_MinWidth", "minWidth"); Num(c, b, "m_MinHeight", "minHeight");
                Num(c, b, "m_PreferredWidth", "preferredWidth"); Num(c, b, "m_PreferredHeight", "preferredHeight");
                Num(c, b, "m_FlexibleWidth", "flexibleWidth"); Num(c, b, "m_FlexibleHeight", "flexibleHeight");
                Int(c, b, "m_LayoutPriority", "layoutPriority");
                break;
            case "ContentSizeFitter":
                Enum<ContentSizeFitter.FitMode>(c, b, "m_HorizontalFit", "horizontalFit");
                Enum<ContentSizeFitter.FitMode>(c, b, "m_VerticalFit", "verticalFit");
                break;
            case "GridLayoutGroup":
                Enum<TextAnchor>(c, b, "m_ChildAlignment", "childAlignment");
                Enum<GridLayoutGroup.Corner>(c, b, "m_StartCorner", "startCorner");
                Enum<GridLayoutGroup.Axis>(c, b, "m_StartAxis", "startAxis");
                Vec2(c, b, "m_CellSize", "cellSize");
                Vec2(c, b, "m_Spacing", "spacing");
                Enum<GridLayoutGroup.Constraint>(c, b, "m_Constraint", "constraint");
                Int(c, b, "m_ConstraintCount", "constraintCount");
                if (b["m_Padding"] is { } gpad && (gpad["m_Left"]?.Int() ?? 0) + (gpad["m_Right"]?.Int() ?? 0) + (gpad["m_Top"]?.Int() ?? 0) + (gpad["m_Bottom"]?.Int() ?? 0) != 0)
                    Report.Skip("layout group padding", "not saved by Kettle yet (none)");
                break;
            case "ScrollRect":
                Ref(cx, c, b, "m_Content", "content");
                Ref(cx, c, b, "m_Viewport", "m_Viewport");
                Ref(cx, c, b, "m_HorizontalScrollbar", "m_HorizontalScrollbar");
                Ref(cx, c, b, "m_VerticalScrollbar", "m_VerticalScrollbar");
                Flag(c, b, "m_Horizontal", "horizontal");
                Flag(c, b, "m_Vertical", "vertical");
                Enum<ScrollRect.MovementType>(c, b, "m_MovementType", "movementType");
                Num(c, b, "m_Elasticity", "elasticity");
                Flag(c, b, "m_Inertia", "inertia");
                Num(c, b, "m_DecelerationRate", "decelerationRate");
                Num(c, b, "m_ScrollSensitivity", "scrollSensitivity");
                Enum<ScrollRect.ScrollbarVisibility>(c, b, "m_HorizontalScrollbarVisibility", "horizontalScrollbarVisibility");
                Enum<ScrollRect.ScrollbarVisibility>(c, b, "m_VerticalScrollbarVisibility", "verticalScrollbarVisibility");
                Num(c, b, "m_HorizontalScrollbarSpacing", "horizontalScrollbarSpacing");
                Num(c, b, "m_VerticalScrollbarSpacing", "verticalScrollbarSpacing");
                break;
            case "Scrollbar":
                SelectableFields(cx, c, b);
                Ref(cx, c, b, "m_HandleRect", "handleRect");
                Enum<Scrollbar.Direction>(c, b, "m_Direction", "direction");
                Num(c, b, "m_Value", "m_Value");
                Num(c, b, "m_Size", "m_Size");
                Int(c, b, "m_NumberOfSteps", "numberOfSteps");
                break;
            case "Mask": Flag(c, b, "m_ShowMaskGraphic", "showMaskGraphic"); break;
            case "TMP_InputField":
                SelectableFields(cx, c, b);
                Ref(cx, c, b, "m_TextViewport", "textViewport");
                Ref(cx, c, b, "m_TextComponent", "textComponent");
                Ref(cx, c, b, "m_Placeholder", "placeholder");
                if (b["m_Text"] is { } typed) c.Fields.Add(new("m_Text", Value.Of(typed.Text ?? "")));
                Int(c, b, "m_CharacterLimit", "characterLimit");
                Enum<TMP_InputField.ContentType>(c, b, "m_ContentType", "contentType");
                Enum<TMP_InputField.LineType>(c, b, "m_LineType", "lineType");
                Enum<TMP_InputField.CharacterValidation>(c, b, "m_CharacterValidation", "characterValidation");
                Flag(c, b, "m_ReadOnly", "readOnly");
                Flag(c, b, "m_RestoreOriginalTextOnEscape", "restoreOriginalTextOnEscape");
                break;
            case "EventSystem":
                if (Some(b["m_FirstSelected"])) c.Fields.Add(new("firstSelectedGameObject", FieldValue(cx, b["m_FirstSelected"])));
                Flag(c, b, "m_sendNavigationEvents", "sendNavigationEvents");
                Int(c, b, "m_DragThreshold", "pixelDragThreshold");
                break;
        }
        Report.Count(type);
        return true;
    }

    // ---- UI ----

    ComponentData RectTransformData(Context cx, UnityObject t)
    {
        var c = new ComponentData { Type = "RectTransform", Id = Id(cx, t.FileId, 0) };
        var b = t.Body;
        var q = Quat(b["m_LocalRotation"]);
        var s = Vec3(b["m_LocalScale"], Vector3.One);
        // the anchored position is what's kept: localPosition follows it as the UI lays it out (only its depth is saved)
        float z = b["m_LocalPosition"]?["z"]?.Float() ?? 0;
        if (z != 0) c.Fields.Add(new("localPosition", V(new Vector3(0, 0, z))));
        if (!q.IsIdentity) c.Fields.Add(new("localRotation", V(Euler.FromQuaternion(q))));
        // a root canvas's scale is Unity's to drive, and saved as zero
        if (s != Vector3.One && s != Vector3.Zero) c.Fields.Add(new("localScale", V(s)));
        c.Fields.Add(new("anchorMin", V2(b["m_AnchorMin"], new(0.5f))));
        c.Fields.Add(new("anchorMax", V2(b["m_AnchorMax"], new(0.5f))));
        c.Fields.Add(new("m_AnchoredPosition", V2(b["m_AnchoredPosition"], Vector2.Zero)));
        c.Fields.Add(new("sizeDelta", V2(b["m_SizeDelta"], new(100))));
        c.Fields.Add(new("pivot", V2(b["m_Pivot"], new(0.5f))));
        Report.Count("RectTransform");
        return c;
    }

    void CanvasData(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        var c = BehaviourData(cx, o, co, "Canvas");
        Enum<Kettle.GameUI.RenderMode>(c, b, "m_RenderMode", "renderMode");
        Flag(c, b, "m_PixelPerfect", "pixelPerfect");
        Flag(c, b, "m_OverrideSorting", "overrideSorting");
        Int(c, b, "m_SortingOrder", "sortingOrder");
        Num(c, b, "m_PlaneDistance", "planeDistance");
        Enum<AdditionalCanvasShaderChannels>(c, b, "m_AdditionalShaderChannelsFlag", "additionalShaderChannels");
        if (b["m_RenderMode"]?.Int() == 2) Report.Skip("Canvas", "world space (kept, not drawn yet)");
        Report.Count("Canvas");
    }

    void CanvasGroupData(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        var c = BehaviourData(cx, o, co, "CanvasGroup");
        Num(c, b, "m_Alpha", "alpha");
        Flag(c, b, "m_Interactable", "interactable");
        Flag(c, b, "m_BlocksRaycasts", "blocksRaycasts");
        Flag(c, b, "m_IgnoreParentGroups", "ignoreParentGroups");
        Report.Count("CanvasGroup");
    }

    static void Graphic(ComponentData c, YNode b, string colorKey)
    {
        if (b[colorKey] is { } col && col["r"] != null) c.Fields.Add(new("color", Value.Of(Hex(Col(col)))));
        Flag(c, b, "m_RaycastTarget", "raycastTarget");
    }

    void ImageFields(ComponentData c, YNode b)
    {
        Enum<Image.Type>(c, b, "m_Type", "type");
        Enum<Image.FillMethod>(c, b, "m_FillMethod", "fillMethod");
        Num(c, b, "m_FillAmount", "fillAmount");
        Int(c, b, "m_FillOrigin", "fillOrigin");
        Flag(c, b, "m_FillClockwise", "fillClockwise");
        Flag(c, b, "m_FillCenter", "fillCenter");
        Flag(c, b, "m_PreserveAspect", "preserveAspect");
        Num(c, b, "m_PixelsPerUnitMultiplier", "pixelsPerUnitMultiplier");
    }

    // an Image's sprite or a RawImage's texture, as the picture's path (Unity's built-in UI sprites stay out: the
    // plain colour stands in for them)
    void Picture(Context cx, ComponentData c, YNode b, string field)
    {
        if (!Some(b[field])) return;
        var r = UnityRef.Of(b[field]);
        if (r.BuiltIn) { Report.Skip("UI sprite", "Unity's built-in sprite (drawn as its colour)"); return; }
        var v = FieldValue(cx, b[field]);
        if (v.Kind == ValueKind.String && !v.AsString.StartsWith("unity:", StringComparison.Ordinal)) c.Fields.Add(new(field, v));
        else Report.Skip("UI sprite", "its picture isn't in the project (a package's)");
    }

    static void TextFields(ComponentData c, YNode b)
    {
        if (b["m_text"] is { } text) c.Fields.Add(new("m_text", Value.Of(text.Text ?? "")));
        Num(c, b, "m_fontSize", "fontSize");
        Enum<FontStyles>(c, b, "m_fontStyle", "fontStyle");
        // TextMesh Pro 3 keeps the two halves of the alignment apart; older files have the whole one
        int h = b["m_HorizontalAlignment"]?.Int() ?? 0, v = b["m_VerticalAlignment"]?.Int() ?? 0;
        int whole = b["m_textAlignment"]?.Int(65535) ?? 65535;
        int align = h != 0 && v != 0 ? h | v : whole != 65535 ? whole : 0;
        if (align != 0 && System.Enum.IsDefined(typeof(TextAlignmentOptions), align)) c.Fields.Add(new("alignment", Value.Of(((TextAlignmentOptions)align).ToString())));
        if (b["m_TextWrappingMode"] != null) Enum<TextWrappingModes>(c, b, "m_TextWrappingMode", "textWrappingMode");
        else if (b["m_enableWordWrapping"] is { } wrap) c.Fields.Add(new("textWrappingMode", Value.Of((wrap.Bool ? TextWrappingModes.Normal : TextWrappingModes.NoWrap).ToString())));
        Enum<TextOverflowModes>(c, b, "m_overflowMode", "overflowMode");
        Flag(c, b, "m_isRichText", "richText");
        Flag(c, b, "m_enableAutoSizing", "enableAutoSizing");
        Num(c, b, "m_fontSizeMin", "fontSizeMin");
        Num(c, b, "m_fontSizeMax", "fontSizeMax");
        Vec4(c, b, "m_margin", "margin");
        Num(c, b, "m_characterSpacing", "characterSpacing");
        Num(c, b, "m_lineSpacing", "lineSpacing");
    }

    // a reference to another object or component in the scene, when it names one
    void Ref(Context cx, ComponentData c, YNode b, string unity, string field)
    {
        if (Some(b[unity])) c.Fields.Add(new(field, FieldValue(cx, b[unity])));
    }

    void SelectableFields(Context cx, ComponentData c, YNode b)
    {
        Flag(c, b, "m_Interactable", "m_Interactable");
        Enum<Selectable.Transition>(c, b, "m_Transition", "transition");
        if (Some(b["m_TargetGraphic"])) c.Fields.Add(new("targetGraphic", FieldValue(cx, b["m_TargetGraphic"])));
        if (b["m_Colors"]?["m_NormalColor"] is { } normal && Hex(Col(normal)) != "#FFFFFF")
            Report.Skip("Selectable colours", "the state tints aren't saved by Kettle yet (Unity's defaults)");
    }

    // ---- audio ----

    void AudioSourceData(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        var c = BehaviourData(cx, o, co, "AudioSource");
        var clip = UnityRef.Of(b["m_audioClip"]);
        if (!clip.IsNone)
        {
            string path = Project.PathOf(clip.Guid);
            if (path != null && path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                string to = "audio/" + Path.GetFileName(path);
                Directory.CreateDirectory(Path.Combine(Out, "audio"));
                File.Copy(Project.FullPath(path), Path.Combine(Out, to), overwrite: true);
                c.Fields.Add(new("clip", Value.Of(to)));
            }
            else Report.Skip("AudioSource clip", path == null ? "not in the project" : $"{Path.GetExtension(path)} clips aren't read yet (WAV only)");
        }
        Flag(c, b, "m_PlayOnAwake", "playOnAwake");
        Num(c, b, "m_Volume", "volume");
        Num(c, b, "m_Pitch", "pitch");
        Flag(c, b, "Loop", "loop");
        Flag(c, b, "Mute", "mute");
        Int(c, b, "Priority", "priority");
        Num(c, b, "DopplerLevel", "dopplerLevel");
        Num(c, b, "MinDistance", "minDistance");
        Num(c, b, "MaxDistance", "maxDistance");
        Num(c, b, "Pan2D", "panStereo");
        Enum<AudioRolloffMode>(c, b, "rolloffMode", "rolloffMode");
        Flag(c, b, "BypassEffects", "bypassEffects");
        Flag(c, b, "BypassListenerEffects", "bypassListenerEffects");
        Flag(c, b, "BypassReverbZones", "bypassReverbZones");
        // the 2D–3D blend is a curve over distance in Unity; its first key is the blend
        if (b["panLevelCustomCurve"]?["m_Curve"] is YSeq pan && pan.Count > 0)
            c.Fields.Add(new("spatialBlend", Value.Of(R(pan[0]["value"]?.Float() ?? 0))));
        Report.Count("AudioSource");
    }

    // ---- lines ----

    void LineRendererData(Context cx, UnityObject co, ObjectData o)
    {
        var b = co.Body;
        var c = BehaviourData(cx, o, co, "LineRenderer");
        var points = new List<Value>();
        if (b["m_Positions"] is YSeq ps) foreach (var p in ps.Items) points.Add(V(Vec3(p, Vector3.Zero)));
        c.Fields.Add(new("m_Positions", Value.Array(points)));
        c.Fields.Add(new("m_PositionCount", Value.Of(points.Count)));
        Flag(c, b, "m_UseWorldSpace", "useWorldSpace");
        Flag(c, b, "m_Loop", "loop");
        var p0 = b["m_Parameters"];
        if (p0 != null)
        {
            // the width curve isn't saved yet: a flat one folds into the multiplier
            float mult = p0["widthMultiplier"]?.Float(1) ?? 1;
            var keys = p0["widthCurve"]?["m_Curve"] as YSeq;
            float first = keys != null && keys.Count > 0 ? keys[0]["value"]?.Float(1) ?? 1 : 1;
            bool flat = keys == null || keys.Items.All(k => MathF.Abs((k["value"]?.Float(1) ?? 1) - first) < 1e-4f);
            if (!flat) Report.Skip("LineRenderer width curve", "not saved by Kettle yet (its first width all along)");
            c.Fields.Add(new("widthMultiplier", Value.Of(R(mult * first))));
            Enum<LineAlignment>(c, p0, "alignment", "alignment");
            Enum<LineTextureMode>(c, p0, "textureMode", "textureMode");
            Int(c, p0, "numCapVertices", "numCapVertices");
            Int(c, p0, "numCornerVertices", "numCornerVertices");
            Flag(c, p0, "generateLightingData", "generateLightingData");
        }
        // colours: Bards' lines are white (Unity's default gradient), which is Kettle's too
        if (p0?["colorGradient"] is YNode g && Enumerable.Range(0, Math.Max(1, g["m_NumColorKeys"]?.Int(2) ?? 2)).Any(i =>
                g[$"key{i}"] is YNode k && (k["r"].Float(1) < 1 || k["g"].Float(1) < 1 || k["b"].Float(1) < 1 || k["a"].Float(1) < 1)))
            Report.Skip("LineRenderer colour", "not saved by Kettle yet (white)");
        var mats = new List<Value>();
        if (b["m_Materials"] is YSeq ms)
            foreach (var m in ms.Items)
            {
                var r = UnityRef.Of(m);
                string path = r.IsNone || r.BuiltIn ? null : Project.PathOf(r.Guid);
                mats.Add(path != null && AssetReference(path, r.FileId) is { } v ? v : Value.Null);
            }
        if (mats.Count > 0)
        {
            // the render lane's Renderer names its materials by path in a saved m_Materials; until then they're left
            if (typeof(Kettle.Render.Renderer).GetField("m_Materials", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public) != null)
                c.Fields.Add(new("m_Materials", Value.Array(mats)));
            else Report.Skip("LineRenderer material", "not saved by Kettle's renderers yet (the default material)");
        }
        Report.Count("LineRenderer");
    }

    // ---- helpers ----

    // a behaviour's component: switched off as in Unity when its box is unticked
    ComponentData BehaviourData(Context cx, ObjectData o, UnityObject co, string type)
    {
        var c = Add(cx, o, co, type);
        if (co.Body["m_Enabled"]?.Int(1) == 0) { c.Fields.Add(new(LiveScene.EnabledKey, Value.False)); Report.Count("component switched off"); }
        return c;
    }

    static bool Some(YNode n) => n != null && !UnityRef.Of(n).IsNone;
    static void Num(ComponentData c, YNode b, string key, string field) { if (b[key]?.Text is { } t && t.Length > 0) c.Fields.Add(new(field, Value.Of(R(b[key].Float())))); }
    static void Int(ComponentData c, YNode b, string key, string field) { if (b[key]?.Text is { } t && t.Length > 0) c.Fields.Add(new(field, Value.Of(b[key].Int()))); }
    static void Flag(ComponentData c, YNode b, string key, string field) { if (b[key]?.Text is { } t && t.Length > 0) c.Fields.Add(new(field, Value.Of(b[key].Bool))); }
    static void Vec2(ComponentData c, YNode b, string key, string field) { if (b[key] is { } n && n["x"] != null) c.Fields.Add(new(field, V2(n, Vector2.Zero))); }
    static void Vec4(ComponentData c, YNode b, string key, string field)
    {
        if (b[key] is { } n && n["x"] != null) c.Fields.Add(new(field, Value.Vector(R(n["x"].Float()), R(n["y"].Float()), R(n["z"]?.Float() ?? 0), R(n["w"]?.Float() ?? 0))));
    }
    static void Enum<T>(ComponentData c, YNode b, string key, string field) where T : struct, System.Enum
    {
        if (b[key]?.Text is not { } t || t.Length == 0) return;
        var e = (T)System.Enum.ToObject(typeof(T), b[key].Long());
        c.Fields.Add(new(field, Value.Of(e.ToString())));
    }
    static Value V2(YNode n, Vector2 fallback) => n == null || n["x"] == null ? Value.Vector(R(fallback.X), R(fallback.Y)) : Value.Vector(R(n["x"].Float()), R(n["y"].Float()));

    // ---- TextMesh Pro's font ----

    /// <summary>TextMesh Pro's default font (TMP Settings' defaultFontAsset), which a game's text is drawn in: its
    /// source font file (and the licence beside it) copied over, the font asset as a small document of its face
    /// settings (bold's spacing and weight, italic's slant) and TMP Settings as one naming it, found by Resources as
    /// "TMP Settings". Kettle draws from the font file itself, so the asset's SDF atlas isn't needed.</summary>
    void ConvertTmpFont(SortedDictionary<string, string> resources)
    {
        string settingsPath = Project.Paths.FirstOrDefault(p => p.EndsWith("/Resources/TMP Settings.asset", StringComparison.Ordinal));
        var settings = settingsPath == null ? null : Project.FileAt(settingsPath)?.Objects.FirstOrDefault(o => o.Body["m_defaultFontAsset"] != null)?.Body;
        if (settings == null) return;
        string fontGuid = UnityRef.Of(settings["m_defaultFontAsset"]).Guid;
        string fontPath = Project.PathOf(fontGuid);
        var font = fontGuid == null ? null : Project.File(fontGuid)?.Objects.FirstOrDefault(o => o.Body["m_SourceFontFileGUID"] != null)?.Body;
        string source = Project.PathOf(font?["m_SourceFontFileGUID"]?.Text);
        if (font == null || source == null || !File.Exists(Project.FullPath(source)))
        {
            Report.Skip("TMP default font", font == null ? "its font asset isn't in the project" : "its source font file isn't in the project");
            return;
        }
        string dir = Path.GetDirectoryName(source)!.Replace('\\', '/');
        Directory.CreateDirectory(Path.Combine(Out, dir));
        File.Copy(Project.FullPath(source), Path.Combine(Out, source), overwrite: true);
        // the font's licence travels with it (Liberation Sans: "LiberationSans - OFL.txt")
        foreach (var txt in Directory.EnumerateFiles(Project.FullPath(dir), "*.txt"))
            if (Path.GetFileName(txt).Contains(Path.GetFileNameWithoutExtension(source), StringComparison.OrdinalIgnoreCase))
                File.Copy(txt, Path.Combine(Out, dir, Path.GetFileName(txt)), overwrite: true);
        double F(string key, double fallback) => font[key] is { } n ? Math.Round(n.Float((float)fallback), 4) : fallback;
        var fontDoc = Value.Object(("kettle", Value.Of("tmp-font")), ("version", Value.Of(1)),
            ("name", Value.Of(Path.GetFileNameWithoutExtension(fontPath))), ("source", Value.Of(source)),
            ("normalSpacingOffset", Value.Of(F("normalSpacingOffset", 0))), ("boldStyle", Value.Of(F("boldStyle", 0.75))),
            ("boldSpacing", Value.Of(F("boldSpacing", 7))), ("italicStyle", Value.Of(F("italicStyle", 35))));
        var settingsDoc = Value.Object(("kettle", Value.Of("tmp-settings")), ("version", Value.Of(1)),
            ("defaultFontAsset", Value.Of(fontPath)), ("defaultFontSize", Value.Of((double)(settings["m_defaultFontSize"]?.Float(36) ?? 36))));
        foreach (var (path, doc) in new[] { (fontPath, fontDoc), (settingsPath, settingsDoc) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Out, path))!);
            File.WriteAllText(Path.Combine(Out, path), Pretty(doc.ToJson()) + "\n");
        }
        resources["TMP Settings"] = settingsPath;
        Report.Count("TMP default font");
    }
}
