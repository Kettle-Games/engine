using Kettle;
using Kettle.Shells;

/// <summary>The start window's list on disk (prefs.json, <see cref="RecentProjects"/>): the host writes it, shells only
/// read it.</summary>
static class RecentProjectsFile
{
    public static void Touch(string root, string name) => Change(text => RecentProjects.Touched(text, root, name, DateTime.UtcNow));

    public static void Remove(string root) => Change(text => RecentProjects.Removed(text, root));

    static void Change(Func<string, string> change)
    {
        string file = RecentProjects.DefaultPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            string text = File.Exists(file) ? File.ReadAllText(file) : null;
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, change(text));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"recent projects not saved: {e.Message}"); }
    }
}
