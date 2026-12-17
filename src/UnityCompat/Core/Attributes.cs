using System;

namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Field)] public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class SerializeReference : Attribute { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class HideInInspector : Attribute { }
    public abstract class PropertyAttribute : Attribute { public int order { get; set; } protected PropertyAttribute() { } protected PropertyAttribute(bool applyToCollection) { } }
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = true)] public class HeaderAttribute : PropertyAttribute { public readonly string header; public HeaderAttribute(string header) { this.header = header; } }
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)] public class TooltipAttribute : PropertyAttribute { public readonly string tooltip; public TooltipAttribute(string tooltip) { this.tooltip = tooltip; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class RangeAttribute : PropertyAttribute { public readonly float min, max; public RangeAttribute(float min, float max) { this.min = min; this.max = max; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class MinAttribute : PropertyAttribute { public readonly float min; public MinAttribute(float min) { this.min = min; } }
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = true)] public class SpaceAttribute : PropertyAttribute { public readonly float height; public SpaceAttribute() { height = 8; } public SpaceAttribute(float height) { this.height = height; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class TextAreaAttribute : PropertyAttribute { public readonly int minLines, maxLines; public TextAreaAttribute() { minLines = 3; maxLines = 3; } public TextAreaAttribute(int minLines, int maxLines) { this.minLines = minLines; this.maxLines = maxLines; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class MultilineAttribute : PropertyAttribute { public readonly int lines; public MultilineAttribute() { lines = 3; } public MultilineAttribute(int lines) { this.lines = lines; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class DelayedAttribute : PropertyAttribute { }
    [AttributeUsage(AttributeTargets.Field)] public sealed class ColorUsageAttribute : PropertyAttribute { public readonly bool showAlpha, hdr; public ColorUsageAttribute(bool showAlpha) { this.showAlpha = showAlpha; } public ColorUsageAttribute(bool showAlpha, bool hdr) { this.showAlpha = showAlpha; this.hdr = hdr; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class GradientUsageAttribute : PropertyAttribute { public readonly bool hdr; public GradientUsageAttribute(bool hdr) { this.hdr = hdr; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class InspectorNameAttribute : PropertyAttribute { public readonly string displayName; public InspectorNameAttribute(string displayName) { this.displayName = displayName; } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class NonReorderableAttribute : PropertyAttribute { }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public sealed class RequireComponent : Attribute
    {
        public Type m_Type0, m_Type1, m_Type2;
        public RequireComponent(Type requiredComponent) { m_Type0 = requiredComponent; }
        public RequireComponent(Type requiredComponent, Type requiredComponent2) { m_Type0 = requiredComponent; m_Type1 = requiredComponent2; }
        public RequireComponent(Type requiredComponent, Type requiredComponent2, Type requiredComponent3) { m_Type0 = requiredComponent; m_Type1 = requiredComponent2; m_Type2 = requiredComponent3; }
    }
    [AttributeUsage(AttributeTargets.Class)] public sealed class DisallowMultipleComponent : Attribute { }
    [AttributeUsage(AttributeTargets.Class)] public sealed class DefaultExecutionOrder : Attribute { public int order { get; } public DefaultExecutionOrder(int order) { this.order = order; } }
    [AttributeUsage(AttributeTargets.Class)] public sealed class ExecuteAlways : Attribute { }
    [AttributeUsage(AttributeTargets.Class)] public sealed class ExecuteInEditMode : Attribute { }
    [AttributeUsage(AttributeTargets.Class)] public sealed class AddComponentMenu : Attribute { public AddComponentMenu(string menuName) { } public AddComponentMenu(string menuName, int order) { } }
    [AttributeUsage(AttributeTargets.Class)] public sealed class CreateAssetMenuAttribute : Attribute { public string menuName { get; set; } public string fileName { get; set; } public int order { get; set; } }
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)] public sealed class ContextMenu : Attribute { public ContextMenu(string itemName) { } public ContextMenu(string itemName, bool isValidateFunction) { } public ContextMenu(string itemName, bool isValidateFunction, int priority) { } }
    [AttributeUsage(AttributeTargets.Field)] public sealed class ContextMenuItemAttribute : PropertyAttribute { public ContextMenuItemAttribute(string name, string function) { } }
    [AttributeUsage(AttributeTargets.Class)] public sealed class SelectionBaseAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.Class)] public sealed class HelpURLAttribute : Attribute { public HelpURLAttribute(string url) { } }
    [AttributeUsage(AttributeTargets.Class)] public sealed class IconAttribute : Attribute { public IconAttribute(string path) { } }
    [AttributeUsage(AttributeTargets.Class)] public sealed class PreferBinarySerialization : Attribute { }
    [AttributeUsage(AttributeTargets.Class)] public sealed class ImageEffectAllowedInSceneView : Attribute { }
    public enum RuntimeInitializeLoadType { AfterSceneLoad, BeforeSceneLoad, AfterAssembliesLoaded, BeforeSplashScreen, SubsystemRegistration }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeLoadType loadType { get; set; }
        public RuntimeInitializeOnLoadMethodAttribute() { loadType = RuntimeInitializeLoadType.AfterSceneLoad; }
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { this.loadType = loadType; }
    }
}

namespace UnityEngine.Serialization
{
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
    public sealed class FormerlySerializedAsAttribute : Attribute { public string oldName { get; } public FormerlySerializedAsAttribute(string oldName) { this.oldName = oldName; } }
}

namespace UnityEngine.Scripting
{
    public sealed class PreserveAttribute : Attribute { }
}
