namespace Kettle;

/// <summary>The [NonSerialized] and [Serializable] marks a game's fields and types carry, which decide what Kettle saves
/// and copies (as in Unity). .NET reads them through members it marks obsolete for formatter serialization, which
/// Kettle doesn't use; they're read here only.</summary>
static class SaveFlags
{
#pragma warning disable SYSLIB0050
    /// <summary>The field is marked [NonSerialized]: never saved.</summary>
    public static bool NotSaved(System.Reflection.FieldInfo f) => f.IsNotSerialized;
    /// <summary>The type is marked [Serializable].</summary>
    public static bool Serializable(Type t) => t.IsSerializable;
#pragma warning restore SYSLIB0050
}
