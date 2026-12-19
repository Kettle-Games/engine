namespace Kettle.Kernel;

/// <summary>
/// Hard locks on binary files, through Git LFS (<c>git lfs lock</c>): a lock lives on the LFS server under the
/// person's own git credentials, so it holds outside the session too (their push of the file is refused). In a
/// session each person locks in their own copy, then the session shares who holds what and refuses others' file
/// commands on it. Only files Git LFS tracks lock (binary assets: textures, models, sounds); text files merge.
/// </summary>
public static class SessionLocks
{
    /// <summary>Whether Git LFS tracks <paramref name="path"/> (a project path) in this project's repository.</summary>
    public static bool Lockable(string projectRoot, string path)
    {
        var r = SourceControl.Run(projectRoot, "check-attr", "filter", "--", path);
        return r.Code == 0 && r.Out.TrimEnd().EndsWith(": filter: lfs", StringComparison.Ordinal);
    }

    /// <summary>Locks a file on the LFS server. Null when locked, else why not (git's words).</summary>
    public static string Lock(string projectRoot, string path) => Git(projectRoot, "lock", path);

    /// <summary>Gives this person's own lock back. Null when unlocked, else why not. Git LFS won't unlock a file with
    /// uncommitted changes unless forced; in a session the changes are everyone's already (they went through the
    /// session), so it's forced then. Only ever called for the caller's own lock.</summary>
    public static string Unlock(string projectRoot, string path)
    {
        string why = Git(projectRoot, "unlock", path);
        if (why != null && why.Contains("uncommitted changes", StringComparison.Ordinal)) why = Git(projectRoot, "unlock", path, "--force");
        return why;
    }

    static string Git(string root, string verb, string path, string flag = null)
    {
        // project paths never start with "-"
        var r = flag == null ? SourceControl.Run(root, "lfs", verb, path) : SourceControl.Run(root, "lfs", verb, flag, path);
        if (r.Code == 0) return null;
        string why = r.Message;
        if (why.Contains("is not a git command", StringComparison.Ordinal)) return "Git LFS isn't installed (git lfs)";
        return why.Length == 0 ? $"git lfs {verb} failed ({r.Code})" : why.Split('\n')[0];
    }
}
