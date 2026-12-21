using Kettle.Shells;

/// <summary>The host keeps the editor's preferences (editor.json in the user's folder): shells change
/// <see cref="EditorSettings"/>, and the host writes it, keeping what else the file has.</summary>
static class EditorSettingsFile
{
    public static void Save(EditorSettings s)
    {
        if (s.Path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(s.Path))!);
        Kettle.AtomicFile.Write(s.Path, s.ToJson(File.Exists(s.Path) ? File.ReadAllText(s.Path) : null));
    }
}
