namespace Kettle;

// Unity's field attributes, with their names and meanings (written from Unity's documentation). Kettle saves a
// behaviour's public fields; [SerializeField] saves a private one too, and [NonSerialized] (.NET's) or [LiveOnly]
// keeps a public one out. The rest describe a field for the inspector and change nothing at run time.

/// <summary>Saves a private or protected field, as if it were public.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class SerializeFieldAttribute : Attribute { }

/// <summary>A saved field the inspector doesn't show.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class HideInInspectorAttribute : Attribute { }

/// <summary>A hint the inspector shows for the field.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class TooltipAttribute : Attribute
{
    public readonly string tooltip;
    public TooltipAttribute(string tooltip) { this.tooltip = tooltip; }
}

/// <summary>The inspector keeps the number between min and max (a slider). Not enforced at run time.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class RangeAttribute : Attribute
{
    public readonly float min, max;
    public RangeAttribute(float min, float max) { this.min = min; this.max = max; }
}

/// <summary>The inspector keeps the number at or above min. Not enforced at run time.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class MinAttribute : Attribute
{
    public readonly float min;
    public MinAttribute(float min) { this.min = min; }
}

/// <summary>A heading above the field in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
public sealed class HeaderAttribute : Attribute
{
    public readonly string header;
    public HeaderAttribute(string header) { this.header = header; }
}

/// <summary>A gap above the field in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
public sealed class SpaceAttribute : Attribute
{
    public readonly float height;
    public SpaceAttribute() { height = 8; }
    public SpaceAttribute(float height) { this.height = height; }
}

/// <summary>A string field edited in a box of several lines.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class TextAreaAttribute : Attribute
{
    public readonly int minLines, maxLines;
    public TextAreaAttribute() { minLines = 3; maxLines = 3; }
    public TextAreaAttribute(int minLines, int maxLines) { this.minLines = minLines; this.maxLines = maxLines; }
}

/// <summary>A string field edited over several lines.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class MultilineAttribute : Attribute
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

/// <summary>Unity runs such a script in the editor too; Kettle always does (it has no play mode), so this changes nothing.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ExecuteAlwaysAttribute : Attribute { }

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
