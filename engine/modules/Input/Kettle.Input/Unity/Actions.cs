using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Kettle.InputSystem;

public enum InputActionType { Value, Button, PassThrough }
public enum InputActionPhase { Disabled, Waiting, Started, Performed, Canceled }
public enum InputActionChange { ActionEnabled, ActionDisabled, ActionMapEnabled, ActionMapDisabled, ActionStarted, ActionPerformed, ActionCanceled, BoundControlsAboutToChange, BoundControlsChanged }
public enum InputDeviceChange { Added, Removed, Disconnected, Reconnected, Enabled, Disabled, UsageChanged, ConfigurationChanged, SoftReset, HardReset }

/// <summary>One binding of an action: a control path, or a composite ("2DVector", "1DAxis") or one of its parts.</summary>
public struct InputBinding
{
    public string name;
    public string path;
    public string overridePath;
    public string interactions;
    public string processors;
    public string groups;
    public string action;
    public bool isComposite;
    public bool isPartOfComposite;
    public Guid id;

    public InputBinding(string path, string action = null, string groups = null, string processors = null, string interactions = null, string name = null)
    {
        this.path = path; this.action = action; this.groups = groups; this.processors = processors; this.interactions = interactions; this.name = name;
        overridePath = null; isComposite = false; isPartOfComposite = false; id = Guid.NewGuid();
    }

    public string effectivePath => overridePath ?? path;
    public override string ToString() => $"{action}:{effectivePath}";
}

/// <summary>
/// A named input that reads one or more bindings (Unity Input System's InputAction): a button pressed by any of
/// its keys or buttons, or a value (a stick, WASD as a 2D vector) taken from whichever binding is pushed furthest.
/// Enabled actions are evaluated at the start of every frame, before the game's Update, which also raises
/// <see cref="started"/>, <see cref="performed"/> and <see cref="canceled"/>. Reading allocates nothing.
/// </summary>
public sealed class InputAction : IDisposable
{
    public string name { get; }
    public InputActionType type { get; }
    public Guid id { get; internal set; } = Guid.NewGuid();
    public string expectedControlType { get; set; }
    public string interactions { get; }
    public string processors { get; }
    public InputActionMap actionMap { get; internal set; }

    readonly List<InputBinding> bindingList = new();
    readonly List<Entry> entries = new();
    readonly List<InputControl> controlList = new();

    // per-frame state
    Vector2 value;
    float magnitude;
    bool pressed, wasPressed, performedThisFrame, releasedThisFrame, pressedThisFrame;
    InputControl active;
    long frame = -1;

    public event Action<CallbackContext> started, performed, canceled;

    // actions outlive the scripts that listen to them (an .inputactions asset is loaded once per process, and Unity
    // scripts often subscribe in Awake and never let go): when scripts are reloaded or Play loads them afresh, their
    // handlers move to the new code's objects, or go (ScriptHandlers), so input never reaches the old, switched-off ones
    static readonly List<WeakReference<InputAction>> all = new();

    static InputAction() => ScriptHandlers.Owner(a =>
    {
        lock (all)
            for (int i = all.Count - 1; i >= 0; i--)
            {
                if (!all[i].TryGetTarget(out var x)) { all.RemoveAt(i); continue; }
                x.started = ScriptHandlers.Without(x.started, a);
                x.performed = ScriptHandlers.Without(x.performed, a);
                x.canceled = ScriptHandlers.Without(x.canceled, a);
            }
    });

    public InputAction(string name = null, InputActionType type = InputActionType.Value, string binding = null,
        string interactions = null, string processors = null, string expectedControlType = null)
    {
        lock (all) all.Add(new WeakReference<InputAction>(this));
        this.name = name ?? "";
        this.type = type;
        this.interactions = interactions;
        this.processors = processors;
        this.expectedControlType = expectedControlType;
        if (!string.IsNullOrEmpty(binding)) AddBinding(binding);
    }

    public ReadOnlyArray<InputBinding> bindings => new(bindingList);
    /// <summary>The controls its bindings resolve to (composite parts included).</summary>
    public ReadOnlyArray<InputControl> controls => new(controlList);
    public bool enabled { get; private set; }
    public InputActionPhase phase { get; private set; } = InputActionPhase.Disabled;
    /// <summary>The control that moved it last (null until something has).</summary>
    public InputControl activeControl => active;
    public bool triggered => WasPerformedThisFrame();
    public bool inProgress => IsInProgress();

    // ---- bindings ----

    sealed class Entry
    {
        public InputControl control;               // a plain binding
        public string composite;                   // or a composite's kind, with its parts
        public readonly List<(string part, InputControl control)> parts = new();
        public int binding;
    }

    public BindingSyntax AddBinding(string path, string interactions = null, string processors = null, string groups = null)
    {
        var b = new InputBinding(path, name, groups, processors, interactions);
        bindingList.Add(b);
        var control = InputControlPath.Resolve(path);
        if (control == null) NotYet(path);
        entries.Add(new Entry { control = control, binding = bindingList.Count - 1 });
        Controls();
        return new BindingSyntax(this, bindingList.Count - 1);
    }

    public BindingSyntax AddBinding(InputBinding binding) => AddBinding(binding.path, binding.interactions, binding.processors, binding.groups);

    /// <summary>"2DVector" (or "Dpad": up/down/left/right), "1DAxis" (or "Axis": negative/positive),
    /// "ButtonWithOneModifier" (modifier/button), with parts added by <see cref="CompositeSyntax.With"/>.</summary>
    public CompositeSyntax AddCompositeBinding(string composite, string interactions = null, string processors = null)
    {
        string kind = composite.Split('(')[0];
        bindingList.Add(new InputBinding(composite, name, null, processors, interactions, kind) { isComposite = true });
        entries.Add(new Entry { composite = kind.ToLowerInvariant(), binding = bindingList.Count - 1 });
        return new CompositeSyntax(this, entries.Count - 1);
    }

    internal void AddPart(int entry, string part, string path, string groups)
    {
        var control = InputControlPath.Resolve(path);
        if (control == null) NotYet(path);
        bindingList.Add(new InputBinding(path, name, groups, null, null, part) { isPartOfComposite = true });
        entries[entry].parts.Add((part.ToLowerInvariant(), control));
        Controls();
    }

    /// <summary>Points a binding at another control (Unity's rebinding); <paramref name="path"/> null puts it back.</summary>
    public void ApplyBindingOverride(int bindingIndex, string path)
    {
        var b = bindingList[bindingIndex];
        b.overridePath = path;
        bindingList[bindingIndex] = b;
        foreach (var e in entries)
            if (e.binding == bindingIndex && e.composite == null) e.control = InputControlPath.Resolve(b.effectivePath);
            else if (e.composite != null && bindingIndex > e.binding && bindingIndex <= e.binding + e.parts.Count)
            {
                int i = bindingIndex - e.binding - 1;
                e.parts[i] = (e.parts[i].part, InputControlPath.Resolve(b.effectivePath));
            }
        Controls();
    }
    /// <summary>The index of the binding that resolves to <paramref name="control"/> (a composite part's own index),
    /// or -1.</summary>
    public int GetBindingIndexForControl(InputControl control)
    {
        if (control == null) return -1;
        foreach (var e in entries)
        {
            if (e.control == control) return e.binding;
            for (int i = 0; i < e.parts.Count; i++)
                if (e.parts[i].Item2 == control) return e.binding + 1 + i;
        }
        return -1;
    }

    public void ApplyBindingOverride(string path) { if (bindingList.Count > 0) ApplyBindingOverride(0, path); }
    public void RemoveAllBindingOverrides() { for (int i = 0; i < bindingList.Count; i++) if (bindingList[i].overridePath != null) ApplyBindingOverride(i, null); }

    void Controls()
    {
        controlList.Clear();
        foreach (var e in entries)
        {
            if (e.control != null && !controlList.Contains(e.control)) controlList.Add(e.control);
            foreach (var (_, c) in e.parts) if (c != null && !controlList.Contains(c)) controlList.Add(c);
        }
        // reading registers the slots, so the devices feed them
        foreach (var c in controlList) Touch(c);
    }

    static void Touch(InputControl c)
    {
        if (c is AxisControl a) _ = a.Slot;
        else foreach (var child in c.children) Touch(child);
    }

    static readonly HashSet<string> reported = new();
    static void NotYet(string path) { lock (reported) if (reported.Add(path)) Log.Info($"not yet: input binding \"{path}\" (no such control in Kettle)"); }

    /// <summary>The binding's controls' names, as a prompt shows them ("W/A/S/D", "Space").</summary>
    public string GetBindingDisplayString(int bindingIndex = -1)
    {
        var parts = new List<string>();
        foreach (var e in entries)
        {
            if (bindingIndex >= 0 && e.binding != bindingIndex) continue;
            if (e.composite != null) parts.Add(string.Join("/", e.parts.Where(p => p.control != null).Select(p => p.control.displayName)));
            else if (e.control != null) parts.Add(e.control.displayName);
        }
        return string.Join(" | ", parts);
    }

    // ---- turning on and off ----

    public void Enable()
    {
        if (enabled) return;
        enabled = true;
        phase = InputActionPhase.Waiting;
        InputSystem.Enabled(this, true);
        Evaluate(raise: false);
        wasPressed = pressed;
        pressedThisFrame = releasedThisFrame = performedThisFrame = false;
    }

    public void Disable()
    {
        if (!enabled) return;
        bool wasActive = phase is InputActionPhase.Started or InputActionPhase.Performed;
        enabled = false;
        InputSystem.Enabled(this, false);
        if (wasActive) { phase = InputActionPhase.Canceled; InputSystem.Raise(canceled, new CallbackContext(this)); }
        phase = InputActionPhase.Disabled;
        value = Vector2.Zero; magnitude = 0; pressed = wasPressed = false;
    }

    public void Dispose() => Disable();

    // ---- reading ----

    public TValue ReadValue<TValue>() where TValue : struct
    {
        if (typeof(TValue) == typeof(Vector2)) { var v = value; return Unsafe.As<Vector2, TValue>(ref v); }
        if (typeof(TValue) == typeof(float)) { float f = type == InputActionType.Button ? magnitude : value.X; return Unsafe.As<float, TValue>(ref f); }
        if (typeof(TValue) == typeof(bool)) { bool b = pressed; return Unsafe.As<bool, TValue>(ref b); }
        if (typeof(TValue) == typeof(int)) { int i = (int)MathF.Round(value.X); return Unsafe.As<int, TValue>(ref i); }
        if (typeof(TValue) == typeof(Vector3)) { var v3 = new Vector3(value, 0); return Unsafe.As<Vector3, TValue>(ref v3); }
        return default;
    }

    public object ReadValueAsObject() => composite2D ? value : value.X;
    bool composite2D => entries.Any(e => e.composite is "2dvector" or "dpad") || expectedControlType == "Vector2" || active is Vector2Control;

    public float GetControlMagnitude() => magnitude;
    public bool IsPressed() => enabled && pressed;
    public bool IsInProgress() => enabled && phase is InputActionPhase.Started or InputActionPhase.Performed;
    public bool WasPressedThisFrame() => enabled && pressedThisFrame;
    public bool WasReleasedThisFrame() => enabled && releasedThisFrame;
    public bool WasPerformedThisFrame() => enabled && performedThisFrame;
    public bool WasCompletedThisFrame() => enabled && releasedThisFrame;

    // ---- the frame ----

    /// <summary>Reads the bindings for this frame: the one pushed furthest wins.</summary>
    internal void Evaluate(bool raise)
    {
        frame = Time.frameCount;
        Vector2 best = Vector2.Zero;
        float bestMag = 0;
        InputControl bestControl = null;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            Vector2 v;
            InputControl c;
            if (e.composite != null) v = Composite(e, out c);
            else
            {
                c = e.control;
                v = c switch
                {
                    Vector2Control v2 => v2.ReadValue(),
                    AxisControl a => new Vector2(a.ReadValue(), 0),
                    _ => Vector2.Zero,
                };
            }
            float m = v.Y == 0 ? MathF.Abs(v.X) : v.Length();
            if (m > bestMag) { bestMag = m; best = v; bestControl = c; }
        }
        Vector2 old = value;
        value = best;
        magnitude = bestMag;
        if (bestControl != null) active = bestControl;
        wasPressed = pressed;
        pressed = type == InputActionType.Button ? magnitude >= ButtonControl.pressPoint : magnitude > 0;
        pressedThisFrame = pressed && !wasPressed;
        releasedThisFrame = !pressed && wasPressed;
        performedThisFrame = type == InputActionType.Button ? pressedThisFrame : pressed && (pressedThisFrame || value != old);
        if (!raise) return;

        if (pressedThisFrame)
        {
            phase = InputActionPhase.Started;
            InputSystem.Raise(started, new CallbackContext(this));
        }
        if (performedThisFrame)
        {
            phase = InputActionPhase.Performed;
            InputSystem.Raise(performed, new CallbackContext(this));
            InputSystem.ActionChanged(this, InputActionChange.ActionPerformed);
        }
        if (releasedThisFrame)
        {
            phase = InputActionPhase.Canceled;
            InputSystem.Raise(canceled, new CallbackContext(this));
            phase = InputActionPhase.Waiting;
        }
    }

    static Vector2 Composite(Entry e, out InputControl strongest)
    {
        strongest = null;
        float most = 0;
        float Part(Entry entry, string name, ref InputControl s, ref float m)
        {
            float best = 0;
            foreach (var (p, c) in entry.parts)
            {
                if (p != name || c is not AxisControl a) continue;
                float v = a.ReadValue();
                if (v > best) best = v;
                if (v > m) { m = v; s = c; }
            }
            return best;
        }
        switch (e.composite)
        {
            case "2dvector":
            case "dpad":
            {
                var v = new Vector2(Part(e, "right", ref strongest, ref most) - Part(e, "left", ref strongest, ref most),
                                    Part(e, "up", ref strongest, ref most) - Part(e, "down", ref strongest, ref most));
                return v.LengthSquared() > 1 ? Vector2.Normalize(v) : v;
            }
            case "1daxis":
            case "axis":
                return new Vector2(Part(e, "positive", ref strongest, ref most) - Part(e, "negative", ref strongest, ref most), 0);
            case "buttonwithonemodifier":
            case "onemodifier":
            {
                InputControl ignored = null;
                float ig = 0;
                float mod = Part(e, "modifier", ref ignored, ref ig);
                float button = Part(e, "button", ref strongest, ref most);
                return new Vector2(mod >= ButtonControl.pressPoint ? button : 0, 0);
            }
        }
        return Vector2.Zero;
    }

    public override string ToString() => actionMap != null ? $"{actionMap.name}/{name}" : name;

    /// <summary>What a started/performed/canceled callback is given.</summary>
    public readonly struct CallbackContext
    {
        readonly InputAction a;
        internal CallbackContext(InputAction action) { a = action; }
        public InputAction action => a;
        public InputControl control => a?.activeControl;
        public InputActionPhase phase => a?.phase ?? InputActionPhase.Disabled;
        public bool started => phase == InputActionPhase.Started;
        public bool performed => phase == InputActionPhase.Performed;
        public bool canceled => phase == InputActionPhase.Canceled;
        public double time => Time.unscaledTime;
        public double startTime => Time.unscaledTime;
        public double duration => 0;
        public object interaction => null;
        public TValue ReadValue<TValue>() where TValue : struct => a.ReadValue<TValue>();
        public object ReadValueAsObject() => a.ReadValueAsObject();
        public bool ReadValueAsButton() => a.IsPressed();
    }

    /// <summary>Returned by <see cref="AddBinding(string, string, string, string)"/> (Unity's fluent syntax).</summary>
    public readonly struct BindingSyntax
    {
        readonly InputAction a;
        readonly int index;
        internal BindingSyntax(InputAction action, int bindingIndex) { a = action; index = bindingIndex; }
        public BindingSyntax WithGroup(string group) => this;
        public BindingSyntax WithGroups(string groups) => this;
        public BindingSyntax WithProcessor(string processor) => this;
        public BindingSyntax WithInteraction(string interaction) => this;
        public BindingSyntax WithName(string name) { var b = a.bindingList[index]; b.name = name; a.bindingList[index] = b; return this; }
    }

    public readonly struct CompositeSyntax
    {
        readonly InputAction a;
        readonly int entry;
        internal CompositeSyntax(InputAction action, int entryIndex) { a = action; entry = entryIndex; }
        public CompositeSyntax With(string name, string binding, string groups = null, string processors = null)
        {
            a.AddPart(entry, name, binding, groups);
            return this;
        }
    }
}

/// <summary>A named set of actions (Unity's InputActionMap).</summary>
public sealed class InputActionMap : IDisposable
{
    public string name { get; }
    public Guid id { get; internal set; } = Guid.NewGuid();
    public InputActionAsset asset { get; internal set; }
    readonly List<InputAction> list = new();

    public InputActionMap(string name = null) { this.name = name ?? ""; }

    public IReadOnlyList<InputAction> actions => list;
    public IEnumerable<InputBinding> bindings => list.SelectMany(a => a.bindings);
    public bool enabled => list.Count > 0 && list.All(a => a.enabled);

    public InputAction AddAction(string name, InputActionType type = InputActionType.Value, string binding = null,
        string interactions = null, string processors = null, string groups = null, string expectedControlType = null)
    {
        var a = new InputAction(name, type, binding, interactions, processors, expectedControlType) { actionMap = this };
        list.Add(a);
        return a;
    }

    /// <summary>An action by name or id, case ignored; null (or an exception) if there's none.</summary>
    public InputAction FindAction(string nameOrId, bool throwIfNotFound = false)
    {
        foreach (var a in list)
            if (string.Equals(a.name, nameOrId, StringComparison.OrdinalIgnoreCase) || a.id.ToString() == nameOrId.Trim('{', '}')) return a;
        if (throwIfNotFound) throw new ArgumentException($"no action \"{nameOrId}\" in map \"{name}\"");
        return null;
    }

    public InputAction this[string actionNameOrId] => FindAction(actionNameOrId, throwIfNotFound: true);

    public void Enable() { foreach (var a in list) a.Enable(); }
    public void Disable() { foreach (var a in list) a.Disable(); }
    public void Dispose() => Disable();
    public override string ToString() => name;
}

/// <summary>
/// Action maps read from a Unity <c>.inputactions</c> file (its JSON, as Unity saves it). Loaded assets are kept by
/// name, so an <see cref="InputActionReference"/> saved as "Input Actions:Player/Move" finds its action.
/// </summary>
public sealed class InputActionAsset : ScriptableObject
{
    readonly List<InputActionMap> maps = new();
    static readonly Dictionary<string, InputActionAsset> loaded = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<InputActionMap> actionMaps => maps;
    public IEnumerable<InputBinding> bindings => maps.SelectMany(m => m.bindings);
    public bool enabled => maps.Count > 0 && maps.All(m => m.enabled);

    public static InputActionAsset FromJson(string json)
    {
        var asset = CreateInstance<InputActionAsset>();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.TryGetProperty("name", out var n)) asset.name = n.GetString() ?? "";
        if (!root.TryGetProperty("maps", out var mapsJson)) return asset;
        foreach (var mj in mapsJson.EnumerateArray())
        {
            var map = new InputActionMap(Str(mj, "name")) { asset = asset };
            if (Guid.TryParse(Str(mj, "id"), out var mid)) map.id = mid;
            var byName = new Dictionary<string, InputAction>(StringComparer.OrdinalIgnoreCase);
            if (mj.TryGetProperty("actions", out var aj))
                foreach (var a in aj.EnumerateArray())
                {
                    var type = Enum.TryParse<InputActionType>(Str(a, "type"), out var t) ? t : InputActionType.Value;
                    var action = map.AddAction(Str(a, "name"), type, null, Str(a, "interactions"), Str(a, "processors"), null, Str(a, "expectedControlType"));
                    if (Guid.TryParse(Str(a, "id"), out var aid)) action.id = aid;
                    byName[action.name] = action;
                }
            if (mj.TryGetProperty("bindings", out var bj))
            {
                InputAction.CompositeSyntax? composite = null;
                foreach (var b in bj.EnumerateArray())
                {
                    if (Str(b, "action") is not { } of || !byName.TryGetValue(of, out var action)) continue;
                    bool isComposite = b.TryGetProperty("isComposite", out var ic) && ic.ValueKind == JsonValueKind.True;
                    bool isPart = b.TryGetProperty("isPartOfComposite", out var ip) && ip.ValueKind == JsonValueKind.True;
                    if (isComposite) composite = action.AddCompositeBinding(Str(b, "path") ?? "", Str(b, "interactions"), Str(b, "processors"));
                    else if (isPart && composite is { } c) c.With(Str(b, "name") ?? "", Str(b, "path"), Str(b, "groups"));
                    else { composite = null; action.AddBinding(Str(b, "path"), Str(b, "interactions"), Str(b, "processors"), Str(b, "groups")); }
                }
            }
            asset.maps.Add(map);
        }
        return asset;
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Keeps this asset under its name for references to find.</summary>
    public InputActionAsset Register(string assetName = null)
    {
        if (!string.IsNullOrEmpty(assetName)) name = assetName;
        loaded[name] = this;
        return this;
    }

    /// <summary>Loads every <c>*.inputactions</c> file under a folder (a game's content) and keeps each by its file name.</summary>
    public static int LoadAll(string folder)
    {
        if (!Directory.Exists(folder)) return 0;
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(folder, "*.inputactions", SearchOption.AllDirectories))
        {
            try
            {
                FromJson(File.ReadAllText(f)).Register(Path.GetFileNameWithoutExtension(f));
                n++;
            }
            // (InvalidOperationException: JSON of another shape than Unity's)
            catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { Log.Warn($"input actions {f}: {e.Message}"); }
        }
        return n;
    }

    public static InputActionAsset Loaded(string assetName) => assetName != null && loaded.TryGetValue(assetName, out var a) ? a : null;
    internal static IEnumerable<InputActionAsset> All => loaded.Values;

    public InputActionMap FindActionMap(string nameOrId, bool throwIfNotFound = false)
    {
        foreach (var m in maps)
            if (string.Equals(m.name, nameOrId, StringComparison.OrdinalIgnoreCase) || m.id.ToString() == nameOrId.Trim('{', '}')) return m;
        if (throwIfNotFound) throw new ArgumentException($"no action map \"{nameOrId}\" in \"{name}\"");
        return null;
    }

    /// <summary>"Map/Action", or an action's name or id in any map.</summary>
    public InputAction FindAction(string actionNameOrId, bool throwIfNotFound = false)
    {
        int slash = actionNameOrId.IndexOf('/');
        if (slash >= 0)
        {
            var a = FindActionMap(actionNameOrId[..slash])?.FindAction(actionNameOrId[(slash + 1)..]);
            if (a != null) return a;
        }
        else
            foreach (var m in maps)
                if (m.FindAction(actionNameOrId) is { } a) return a;
        if (throwIfNotFound) throw new ArgumentException($"no action \"{actionNameOrId}\" in \"{name}\"");
        return null;
    }

    public InputAction this[string actionNameOrId] => FindAction(actionNameOrId, throwIfNotFound: true);
    public void Enable() { foreach (var m in maps) m.Enable(); }
    public void Disable() { foreach (var m in maps) m.Disable(); }
}

/// <summary>
/// An action saved in a field by name (Unity's InputActionReference): "Input Actions:Player/Move" (the asset's
/// name, then the map and the action). The converter writes it from Unity's reference into the asset; the action is
/// found the first time it is read, in the assets loaded by then.
/// </summary>
public sealed class InputActionReference : NamedAsset
{
    InputAction resolved;

    public InputAction action
    {
        get
        {
            if (resolved != null || string.IsNullOrEmpty(assetName)) return resolved;
            int colon = assetName.IndexOf(':');
            if (colon >= 0) resolved = InputActionAsset.Loaded(assetName[..colon])?.FindAction(assetName[(colon + 1)..]);
            else foreach (var a in InputActionAsset.All) if ((resolved = a.FindAction(assetName)) != null) break;
            if (resolved == null) Log.Warn($"input action \"{assetName}\" isn't in any loaded .inputactions asset");
            return resolved;
        }
    }

    public void Set(InputAction action)
    {
        resolved = action;
        assetName = action?.actionMap?.asset != null ? $"{action.actionMap.asset.name}:{action.actionMap.name}/{action.name}" : action?.ToString();
    }

    public static InputActionReference Create(InputAction action)
    {
        var r = CreateInstance<InputActionReference>();
        r.Set(action);
        return r;
    }

    /// <summary>The .inputactions asset the action is in.</summary>
    public InputActionAsset asset => action?.actionMap?.asset;

    public static implicit operator InputAction(InputActionReference reference) => reference?.action;
    public InputAction ToInputAction() => action;
    public override string ToString() => assetName;
}

/// <summary>One input event for <see cref="InputSystem.onEvent"/>: Kettle raises one a frame for each device whose
/// state changed, after the devices are read.</summary>
public readonly struct InputEventPtr
{
    internal readonly InputDevice device;
    internal InputEventPtr(InputDevice d) { device = d; }
    public bool valid => device != null;
    public int deviceId => device?.deviceId ?? 0;
    public double time => Time.unscaledTime;
    /// <summary>Every event Kettle raises is a state event.</summary>
    public bool IsA<TOtherEvent>() where TOtherEvent : struct, IInputEventTypeInfo => true;
    /// <summary>Whether a button or key of the device went down this frame.</summary>
    public bool HasButtonPress(float magnitude = -1, bool buttonControlsOnly = true)
    {
        foreach (var c in Leaves(device)) if (c is ButtonControl b && b.wasPressedThisFrame) return true;
        return false;
    }
    /// <summary>The device's controls whose value changed this frame and is past <paramref name="magnitude"/>.</summary>
    public IEnumerable<InputControl> EnumerateChangedControls(InputDevice device = null, float magnitude = -1)
    {
        foreach (var c in Leaves(device ?? this.device))
            if (c is AxisControl { changed: true } a && MathF.Abs(a.ReadValue()) > MathF.Max(0, magnitude)) yield return c;
    }

    static IEnumerable<InputControl> Leaves(InputControl c)
    {
        if (c == null) yield break;
        if (c.children.Count == 0) { yield return c; yield break; }
        foreach (var ch in c.children)
            foreach (var l in Leaves(ch)) yield return l;
    }
}

public interface IInputEventTypeInfo { }
public struct StateEvent : IInputEventTypeInfo { }
public struct DeltaStateEvent : IInputEventTypeInfo { }

/// <summary>The Input System's statics (Unity's InputSystem): enabled actions, device and action callbacks.</summary>
public static class InputSystem
{
    static readonly List<InputAction> enabledActions = new(), evaluating = new();
    static bool hooked;

    /// <summary>Raised once a frame for each device whose state changed (Kettle has no per-change events).</summary>
    public static event Action<InputEventPtr, InputDevice> onEvent;
    public static event Action<InputDevice, InputDeviceChange> onDeviceChange;
    public static event Action<object, InputActionChange> onActionChange;

    static InputSystem() => ScriptHandlers.Owner(a =>
    {
        onEvent = ScriptHandlers.Without(onEvent, a);
        onDeviceChange = ScriptHandlers.Without(onDeviceChange, a);
        onActionChange = ScriptHandlers.Without(onActionChange, a);
    });

    public static IReadOnlyList<InputDevice> devices => Gamepad.current != null
        ? new InputDevice[] { Keyboard.current, Mouse.current, Gamepad.current } : new InputDevice[] { Keyboard.current, Mouse.current };

    // The frame's input is read outside the phases that switch a throwing script off, so each handler is called on its
    // own here: one that throws stops itself, not the other handlers, the other actions and the frame. (Walking the
    // delegate this way allocates nothing.)
    internal static void Raise<T>(Action<T> handlers, T value)
    {
        foreach (var h in Delegate.EnumerateInvocationList(handlers))
            try { h(value); }
            catch (Exception e) { Runtime.CallbackThrew(h.Target, "an input callback", e); }
    }

    static void Raise<T, U>(Action<T, U> handlers, T value, U second)
    {
        foreach (var h in Delegate.EnumerateInvocationList(handlers))
            try { h(value, second); }
            catch (Exception e) { Runtime.CallbackThrew(h.Target, "an input callback", e); }
    }

    internal static void Enabled(InputAction action, bool on)
    {
        Hook();
        if (on) { if (!enabledActions.Contains(action)) enabledActions.Add(action); }
        else enabledActions.Remove(action);
        Raise(onActionChange, action, on ? InputActionChange.ActionEnabled : InputActionChange.ActionDisabled);
    }

    internal static void ActionChanged(InputAction action, InputActionChange change) => Raise(onActionChange, action, change);

    /// <summary>Fills <paramref name="actions"/> with the enabled actions (cleared first); returns how many.</summary>
    public static int ListEnabledActions(List<InputAction> actions)
    {
        actions.Clear();
        actions.AddRange(enabledActions);
        return actions.Count;
    }
    public static List<InputAction> ListEnabledActions() => new(enabledActions);

    /// <summary>Makes <see cref="Gamepad.current"/> present without a real one (tests and scripted runs).</summary>
    public static T AddDevice<T>() where T : InputDevice
    {
        if (typeof(T) == typeof(Gamepad)) { Gamepad.simulated = true; Gamepad.pad.Name(); Raise(onDeviceChange, Gamepad.current, InputDeviceChange.Added); }
        return (T)(InputDevice)(typeof(T) == typeof(Keyboard) ? Keyboard.current : typeof(T) == typeof(Mouse) ? Mouse.current : Gamepad.pad);
    }
    public static void RemoveDevice(InputDevice device)
    {
        if (device is Gamepad && Gamepad.simulated) { Gamepad.simulated = false; Raise(onDeviceChange, device, InputDeviceChange.Removed); }
    }

    static bool padWas;

    /// <summary>Whether layout <paramref name="first"/> is built on <paramref name="second"/>: every pad layout on
    /// "Gamepad", PlayStation pads on "DualShockGamepad", and so on, as Unity names them.</summary>
    public static bool IsFirstLayoutBasedOnSecond(string first, string second)
    {
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return false;
        if (string.Equals(first, second, StringComparison.OrdinalIgnoreCase)) return true;
        string f = first.ToLowerInvariant(), s = second.ToLowerInvariant();
        bool pad = f.Contains("gamepad") || f.Contains("controller") || f.Contains("npad");
        return s switch
        {
            "gamepad" => pad,
            "dualshockgamepad" => f.StartsWith("dualshock") || f.StartsWith("dualsense"),
            "xinputcontroller" => f.StartsWith("xinput") || f.StartsWith("xbox"),
            "pointer" => f is "mouse" or "pen" or "touchscreen",
            "inputdevice" => true,
            _ => false,
        };
    }

    static void Hook()
    {
        if (hooked) return;
        hooked = true;
        Input.FrameStarted += Update;
    }

    /// <summary>Evaluates every enabled action for the frame and raises the frame's events (the runtime calls it at
    /// the start of each frame through <see cref="Input.FrameStarted"/>).</summary>
    public static void Update()
    {
        bool pad = Gamepad.current != null;
        if (pad != padWas) { padWas = pad; Gamepad.pad.Name(); Raise(onDeviceChange, Gamepad.pad, pad ? InputDeviceChange.Added : InputDeviceChange.Removed); }
        if (onEvent != null)
        {
            if (Devices.keyboardActive) Raise(onEvent, new InputEventPtr(Keyboard.current), Keyboard.current);
            if (Devices.mouseActive) Raise(onEvent, new InputEventPtr(Mouse.current), Mouse.current);
            if (Devices.padActive && pad) Raise(onEvent, new InputEventPtr(Gamepad.pad), Gamepad.pad);
        }
        // a handler may switch actions on or off: those on as the frame began are read, each once
        evaluating.Clear();
        evaluating.AddRange(enabledActions);
        for (int i = 0; i < evaluating.Count; i++) if (evaluating[i].enabled) evaluating[i].Evaluate(raise: true);
    }
}
