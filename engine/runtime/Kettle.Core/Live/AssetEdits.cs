namespace Kettle;

// The editor changing a data asset's file (the library's pane: `file set`): the copies the running game loaded take
// the new value at once, as Unity's inspector edits a ScriptableObject in place while playing.
public sealed partial class Runtime
{
    /// <summary>Sets <paramref name="field"/> on every loaded data asset from <paramref name="path"/>; how many took it.
    /// A null value (the field cleared) changes nothing until the asset loads again.</summary>
    public int SetAssetField(string path, string field, Value value)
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
}
