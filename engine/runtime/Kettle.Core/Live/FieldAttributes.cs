namespace Kettle;

// Unity's field attributes, with their names and meanings (written from Unity's documentation). Kettle saves a
// behaviour's public fields; [SerializeField] saves a private one too, and [NonSerialized] (.NET's) or [LiveOnly]
// keeps a public one out. The rest describe a field for the inspector and change nothing at run time.

/// <summary>The base of attributes that describe a field for the inspector (Unity's PropertyAttribute); a game's own
/// derive from it.</summary>
[AttributeUsage(AttributeTargets.Field, Inherited = true)]
public abstract class PropertyAttribute : Attribute
{
    /// <summary>The order the inspector applies several in.</summary>
    public int order { get; set; }
    protected PropertyAttribute() { }
    protected PropertyAttribute(bool applyToCollection) { }
}

/// <summary>A colour field's picker shows alpha, and allows HDR values (above 1).</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ColorUsageAttribute : PropertyAttribute
{
    public readonly bool showAlpha = true, hdr;
    public ColorUsageAttribute(bool showAlpha) { this.showAlpha = showAlpha; }
    public ColorUsageAttribute(bool showAlpha, bool hdr) { this.showAlpha = showAlpha; this.hdr = hdr; }
}

/// <summary>A method the inspector offers to run on the behaviour (Unity's context menu).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ContextMenuAttribute : Attribute
{
    public readonly string menuItem;
    public readonly bool validate;
    public readonly int priority;
    public ContextMenuAttribute(string itemName) : this(itemName, false) { }
    public ContextMenuAttribute(string itemName, bool isValidateFunction) : this(itemName, isValidateFunction, 1000000) { }
    public ContextMenuAttribute(string itemName, bool isValidateFunction, int priority) { menuItem = itemName; validate = isValidateFunction; this.priority = priority; }
}

/// <summary>Saves a private or protected field, as if it were public.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class SerializeFieldAttribute : Attribute { }

/// <summary>A saved field the inspector doesn't show.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class HideInInspectorAttribute : PropertyAttribute { }

/// <summary>A hint the inspector shows for the field.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class TooltipAttribute : PropertyAttribute
{
    public readonly string tooltip;
    public TooltipAttribute(string tooltip) { this.tooltip = tooltip; }
}

/// <summary>Kettle's: the words a string field takes (a built-in mesh's name, say). Commands refuse any other, naming
/// these; scripts can still set what they like.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ChoicesAttribute : Attribute
{
    public readonly string[] choices;
    public ChoicesAttribute(params string[] choices) { this.choices = choices; }
}

/// <summary>The inspector keeps the number between min and max (a slider). Not enforced at run time.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class RangeAttribute : PropertyAttribute
{
    public readonly float min, max;
    public RangeAttribute(float min, float max) { this.min = min; this.max = max; }
}

/// <summary>The inspector keeps the number at or above min. Not enforced at run time.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class MinAttribute : PropertyAttribute
{
    public readonly float min;
    public MinAttribute(float min) { this.min = min; }
}

/// <summary>A heading above the field in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
public sealed class HeaderAttribute : PropertyAttribute
{
    public readonly string header;
    public HeaderAttribute(string header) { this.header = header; }
}

/// <summary>A gap above the field in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
public sealed class SpaceAttribute : PropertyAttribute
{
    public readonly float height;
    public SpaceAttribute() { height = 8; }
    public SpaceAttribute(float height) { this.height = height; }
}

/// <summary>A string field edited in a box of several lines.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class TextAreaAttribute : PropertyAttribute
{
    public readonly int minLines, maxLines;
    public TextAreaAttribute() { minLines = 3; maxLines = 3; }
    public TextAreaAttribute(int minLines, int maxLines) { this.minLines = minLines; this.maxLines = maxLines; }
}

/// <summary>A string field edited over several lines.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class MultilineAttribute : PropertyAttribute
{
    public readonly int lines;
    public MultilineAttribute() { lines = 3; }
    public MultilineAttribute(int lines) { this.lines = lines; }
}

/// <summary>The field's old saved names, so data saved under them still loads.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
public sealed class FormerlySerializedAsAttribute : Attribute
{
    public readonly string oldName;
    public FormerlySerializedAsAttribute(string oldName) { this.oldName = oldName; }
}

// Unity's class attributes.

/// <summary>A game script that also runs while the editor is stopped (Unity's: Awake, OnEnable, Start, Update and
/// LateUpdate, but no FixedUpdate). Without it a game script sleeps until Play. Not inherited, as in Unity.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ExecuteAlwaysAttribute : Attribute { }

/// <summary>Unity's older name for <see cref="ExecuteAlwaysAttribute"/>; the same here.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ExecuteInEditModeAttribute : Attribute { }

/// <summary>An engine component that waits for Play, as Unity's native ones that only act in play mode do (an
/// animator, a network object). Engine components without it run while stopped too (renderers, cameras, lights, UI).</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class PlayOnlyAttribute : Attribute { }

/// <summary>Only one of this behaviour per entity; the editor won't add a second.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class DisallowMultipleComponentAttribute : Attribute { }

/// <summary>Behaviours this one needs on the same entity; the editor adds them with it.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class RequireComponentAttribute : Attribute
{
    public readonly Type m_Type0, m_Type1, m_Type2;
    public RequireComponentAttribute(Type requiredComponent) { m_Type0 = requiredComponent; }
    public RequireComponentAttribute(Type requiredComponent, Type requiredComponent2) { m_Type0 = requiredComponent; m_Type1 = requiredComponent2; }
    public RequireComponentAttribute(Type requiredComponent, Type requiredComponent2, Type requiredComponent3) { m_Type0 = requiredComponent; m_Type1 = requiredComponent2; m_Type2 = requiredComponent3; }
}

/// <summary>Unity's menu entry for making an asset of a ScriptableObject type in its editor. Kept for code that has it;
/// Kettle's editor doesn't read it yet.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class CreateAssetMenuAttribute : Attribute
{
    public string menuName { get; set; }
    public string fileName { get; set; }
    public int order { get; set; }
}
