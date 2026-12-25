namespace Kettle;

// The editor changing a data asset's file (the library's pane: `file set`): the copies the running game loaded take
// the new value at once, as Unity's inspector edits a ScriptableObject in place while playing. With Live edit off
// (docs/EditorLook.md) an edit while running reaches the running game only (`now file`): the loaded copies take it, the
// file doesn't, and Stop and Play put the old value back.
public sealed partial class Runtime
{
    /// <summary>Sets <paramref name="field"/> on every loaded data asset from <paramref name="path"/>; how many took it.
    /// A null value (the field cleared) changes nothing until the asset loads again. The file's own value: a value set
    /// for now on that field is forgotten.</summary>
    public int SetAssetField(string path, string field, Value value)
    {
        ForgetForNow(path, field);
        return SetLoaded(path, field, value);
    }

    /// <summary>Sets <paramref name="field"/> on the loaded copies of <paramref name="path"/> for now: Stop and Play put
    /// back the value they had before the first such edit. How many took it (0: nothing running loaded it).</summary>
    public int SetAssetFieldForNow(string path, string field, Value value)
    {
        if (value == null) return 0;
        var before = GetAssetField(path, field);
        if (before == null) return 0;
        if (!ChangedForNow(path, field)) { forNow.Add((path, field, before)); AssetsForNowVersion++; }
        return SetLoaded(path, field, value);
    }

    /// <summary>The field's value in the first loaded copy of <paramref name="path"/>; null if none is loaded or it has
    /// no such field.</summary>
    public Value GetAssetField(string path, string field)
    {
        foreach (var ((at, _), o) in assets)
        {
            if (at != path || o is not ScriptableObject asset) continue;
            foreach (var f in FieldBinding.FieldsOf(asset.GetType()))
                if (f.Name == field) return f.GetFrom(asset, 0);
        }
        return null;
    }

    /// <summary>Whether <paramref name="field"/> of <paramref name="path"/> was set for now (and not put back yet).</summary>
    public bool ChangedForNow(string path, string field)
    {
        foreach (var x in forNow) if (x.path == path && x.field == field) return true;
        return false;
    }

    /// <summary>The asset fields set for now, in the order they were first set.</summary>
    public IEnumerable<(string path, string field)> AssetFieldsForNow()
    {
        foreach (var (path, field, _) in forNow) yield return (path, field);
    }

    /// <summary>How many asset fields are set for now.</summary>
    public int AssetsForNow => forNow.Count;
    /// <summary>Goes up when the fields set for now change (shells cache on it).</summary>
    public int AssetsForNowVersion { get; private set; }

    readonly List<(string path, string field, Value before)> forNow = new();

    /// <summary>Every asset field set for now takes back its value from before (at Stop and Play).</summary>
    void PutBackForNow()
    {
        for (int i = 0; i < systems.Count; i++)    // terrain strokes made for now
            try { systems[i].PutBackForNow(); } catch (Exception e) when (Caught(systems[i], "PutBackForNow", e)) { }
        if (forNow.Count == 0) return;
        foreach (var (path, field, before) in forNow) SetLoaded(path, field, before);
        forNow.Clear();
        AssetsForNowVersion++;
    }

    void ForgetForNow(string path, string field)
    {
        if (forNow.RemoveAll(x => x.path == path && x.field == field) > 0) AssetsForNowVersion++;
    }

    int SetLoaded(string path, string field, Value value)
    {
        if (value == null || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(field)) return 0;
        int took = 0;
        foreach (var ((at, _), o) in assets)
        {
            if (at != path || o is not ScriptableObject asset) continue;
            foreach (var f in FieldBinding.FieldsOf(asset.GetType()))
            {
                if (f.Name != field) continue;
                var outer = loading;
                loading = this;   // an asset the value names comes from this runtime
                try { f.SetOn(asset, value); took++; }
                catch (FormatException e) { Warn($"asset {path}: {e.Message}"); }
                finally { loading = outer; }
                break;
            }
        }
        return took;
    }

    /// <summary>A loaded asset's content changed under the game (the editor painted a picture): in the editor, every
    /// behaviour with a field holding it gets OnValidate, as an edit of that field would give it. How many were told.
    /// Walks every object: for the end of an edit, not every frame.</summary>
    public int AssetChanged(Object asset)
    {
        if (asset == null || !Editing) return 0;
        int told = 0;
        var type = asset.GetType();
        foreach (var s in Scenes)
            foreach (var root in s.roots) told += Tell(s, root, asset, type);
        return told;
    }

    static int Tell(LiveScene s, Entity e, Object asset, Type type)
    {
        int told = 0;
        foreach (var c in e.components)
        {
            if (c is not Behaviour b || b.type == null || b.isDestroyed) continue;
            foreach (var f in b.type.Fields)
                if (f.FieldType.IsAssignableFrom(type) && ReferenceEquals(f.Raw(b), asset)) { s.Validate(b, again: true); told++; break; }
        }
        foreach (var child in e.children) told += Tell(s, child, asset, type);
        return told;
    }
}
