namespace Kettle.Kernel;

/// <summary>Who made a change. Every history entry and feed entry carries one.</summary>
public enum Who { Mouse, Vr, Script, Agent, Bar, Disk, Peer, Check, Shell, Kernel }

public enum DeltaKind
{
    ObjectCreated, ObjectDeleted, ObjectRenamed, ObjectMoved, ObjectActive,
    ComponentAdded, ComponentRemoved, FieldSet,
    FileCreated, FileDeleted, FileMoved,
}

/// <summary>One fine-grained change a command made. Clients (the live bridge, shells, agents) read the scene for the
/// rest: after ObjectCreated the object is in the scene, after ObjectMoved its new parent and index are.</summary>
public sealed record Delta(DeltaKind Kind, string Scene, ObjectId Object, ObjectId Component = default,
    string Field = null, Value Old = null, Value New = null, string Path = null, string OldPath = null)
{
    /// <summary>The thing this delta touches, as a path of keys: o:&lt;id&gt;, o:&lt;id&gt;/c:&lt;id&gt;,
    /// o:&lt;id&gt;/c:&lt;id&gt;/f:name, file:&lt;path&gt;. Two entries depend on each other when one key is a prefix of the other.</summary>
    public string Key => Kind switch
    {
        DeltaKind.FieldSet => $"{Scene}|o:{Object}/c:{Component}/f:{Field}",
        DeltaKind.ComponentAdded or DeltaKind.ComponentRemoved => $"{Scene}|o:{Object}/c:{Component}",
        DeltaKind.ObjectRenamed => $"{Scene}|o:{Object}/name",
        DeltaKind.ObjectMoved => $"{Scene}|o:{Object}/parent",
        DeltaKind.ObjectActive => $"{Scene}|o:{Object}/active",
        DeltaKind.FileCreated or DeltaKind.FileDeleted => "file:" + Path,
        DeltaKind.FileMoved => "file:" + OldPath,
        _ => $"{Scene}|o:{Object}",
    };

    public override string ToString() => Kind switch
    {
        DeltaKind.FieldSet => $"{Kind} {Object}/{Component}.{Field}: {Old?.ToJson() ?? "(default)"} → {New?.ToJson() ?? "(default)"}",
        DeltaKind.FileMoved => $"{Kind} {OldPath} → {Path}",
        DeltaKind.FileCreated or DeltaKind.FileDeleted => $"{Kind} {Path}",
        _ => $"{Kind} {Object}{(Component.IsNone ? "" : "/" + Component)}",
    };

    public static bool Overlaps(string a, string b)
        => a == b || (a.StartsWith(b, StringComparison.Ordinal) && a[b.Length] == '/') || (b.StartsWith(a, StringComparison.Ordinal) && b[a.Length] == '/');
}

/// <summary>A command was refused. Nothing changed.</summary>
public sealed class CommandError : Exception
{
    public CommandError(string m) : base(m) { }
    /// <summary>The line didn't parse (a missing name, an unexpected word): the refusal adds the verb's usage.</summary>
    public bool Syntax { get; init; }
}
