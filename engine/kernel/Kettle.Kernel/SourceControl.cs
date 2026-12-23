using System.Diagnostics;
using System.Text;

namespace Kettle.Kernel;

/// <summary>
/// Source control for a project, through the <c>git</c> program run as a separate process (no library is linked).
/// The project may sit anywhere inside the repository; everything here is limited to the project's folder.
/// Paths given and returned are relative to the project, with '/' separators.
/// </summary>
public sealed class SourceControl
{
    public readonly string ProjectRoot;
    /// <summary>The repository's top folder.</summary>
    public readonly string Top;
    /// <summary>The project folder relative to the repository ("" when they are the same), ending in '/' if not empty.</summary>
    public readonly string Prefix;
    public readonly string GitDir;

    SourceControl(string projectRoot, string top, string gitDir, string prefix)
    {
        ProjectRoot = projectRoot; Top = top; GitDir = gitDir;
        Prefix = prefix.Length == 0 || prefix.EndsWith('/') ? prefix : prefix + "/";
    }

    /// <summary>The project's repository, or null (git missing, or the folder isn't in a repository).</summary>
    public static SourceControl Find(string projectRoot)
    {
        projectRoot = Path.GetFullPath(projectRoot);
        var r = Run(projectRoot, "rev-parse", "--show-toplevel", "--absolute-git-dir", "--show-prefix");
        if (r.Code != 0) return null;
        var lines = r.Out.Replace("\r", "").Split('\n');
        if (lines.Length < 2 || lines[0].Length == 0) return null;
        // git reports the toplevel with symlinks resolved (macOS /var is /private/var), so the
        // project's place in the repository comes from git too, never from comparing the two paths
        string prefix = lines.Length > 2 ? lines[2].Trim() : "";
        return new SourceControl(projectRoot, Path.GetFullPath(lines[0].Trim()), lines[1].Trim(), prefix);
    }

    public readonly record struct Output(int Code, string Out, string Err)
    {
        public string Message => (Err.Length > 0 ? Err : Out).Trim();
    }

    /// <summary>Runs git in <paramref name="folder"/>. Never prompts.</summary>
    public static Output Run(string folder, params string[] args) => RunIn(folder, null, args);

    static Output RunIn(string folder, string input, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // always its own stdin: inheriting ours (kettle mcp's protocol pipe, with a read pending on it) blocks
            // git's start on Windows until the next request comes
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["LC_ALL"] = "C";
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            if (input != null) p.StandardInput.Write(input);
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync();
            string o = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return new Output(p.ExitCode, o, err.Result);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return new Output(-1, "", "git isn't installed or can't run: " + e.Message);
        }
    }

    public Output Git(params string[] args) => Run(Top, args);

    Output Must(params string[] args)
    {
        var r = Git(args);
        if (r.Code != 0) throw new CommandError($"git {args[0]}: {r.Message}");
        return r;
    }

    /// <summary>A project path as the repository names it.</summary>
    public string RepoPath(string projectPath) => Prefix + projectPath;
    /// <summary>A repository path as the project names it (null if it's outside the project).</summary>
    public string ProjectPath(string repoPath) => repoPath.StartsWith(Prefix, StringComparison.Ordinal) ? repoPath[Prefix.Length..] : null;
    string Scope => Prefix.Length == 0 ? "." : Prefix.TrimEnd('/');

    public string Branch => Git("rev-parse", "--abbrev-ref", "HEAD") is { Code: 0 } r ? r.Out.Trim() : null;
    public string Head => Git("rev-parse", "--short", "HEAD") is { Code: 0 } r ? r.Out.Trim() : null;
    public bool Merging => File.Exists(Path.Combine(GitDir, "MERGE_HEAD"));

    /// <summary>A file as it was at <paramref name="rev"/> (a checkpoint, a branch, HEAD), or null if it didn't exist.</summary>
    public string Show(string rev, string projectPath)
    {
        var r = Git("show", rev + ":" + RepoPath(projectPath));
        return r.Code == 0 ? r.Out : null;
    }

    /// <summary>A file's bytes as they were at <paramref name="rev"/>, as a checkout would write them (Git LFS and line
    /// endings applied), or null if it didn't exist.</summary>
    public byte[] ShowBytes(string rev, string projectPath)
    {
        var b = Bytes(null, "cat-file", "--filters", rev + ":" + RepoPath(projectPath));
        // a Git LFS pointer (the smudge filter skipped, as some set-ups do): smudge it from the local store, fetching if needed
        if (b != null && b.AsSpan().StartsWith("version https://git-lfs.github.com/spec/"u8))
            b = Bytes(b, "lfs", "smudge", "--", RepoPath(projectPath)) ?? b;
        return b;
    }

    byte[] Bytes(byte[] input, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = Top, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_LFS_SKIP_SMUDGE"] = "0";
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            var feed = Task.Run(() => { if (input != null) p.StandardInput.BaseStream.Write(input); p.StandardInput.Close(); });
            using var ms = new MemoryStream();
            p.StandardOutput.BaseStream.CopyTo(ms);
            p.WaitForExit();
            feed.Wait(); _ = err.Result;
            return p.ExitCode == 0 ? ms.ToArray() : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Project files that differ between two revisions (<paramref name="to"/> null: the files on disk),
    /// as project paths.</summary>
    public List<string> ChangedBetween(string from, string to)
    {
        var args = new List<string> { "diff", "--name-only", "-z", from };
        if (to != null) args.Add(to);
        args.Add("--"); args.Add(Scope);
        var r = Must(args.ToArray());
        return r.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.StartsWith(Prefix, StringComparison.Ordinal)).Select(p => p[Prefix.Length..]).ToList();
    }

    /// <summary>Changed files in the project (not .kettle/), with git's two-letter status.</summary>
    public List<(string Status, string Path)> Status()
    {
        var r = Must("status", "--porcelain=v1", "-z", "--untracked-files=all", "--", Scope);
        var list = new List<(string, string)>();
        var parts = r.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string st = parts[i][..2], path = parts[i][3..];
            if (st[0] == 'R' || st[0] == 'C') i++;   // the old name follows
            var p = ProjectPath(path);
            if (p == null || p.StartsWith(".kettle/", StringComparison.Ordinal) || p.StartsWith("build/", StringComparison.Ordinal)) continue;
            list.Add((st, p));
        }
        return list;
    }

    /// <summary>Commits everything changed in the project. During a merge it commits the merge.</summary>
    public string Commit(string message)
    {
        Must("add", "-A", "--", Scope);
        var r = Merging ? Git("commit", "-q", "-m", message) : Git("commit", "-q", "-m", message, "--", Scope);
        if (r.Code != 0) throw new CommandError("git commit: " + r.Message);
        return Head;
    }

    public void Stage(string projectPath) => Must("add", "--", RepoPath(projectPath));

    public Output Pull() => Git("pull", "--no-rebase", "--no-edit", "-q");
    public Output Fetch() => Git("fetch", "-q");
    /// <summary>The branch this one shares with ("origin/main"), or null when it shares nowhere.</summary>
    public string Upstream => Git("rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}") is { Code: 0 } r && r.Out.Trim().Length > 0 ? r.Out.Trim() : null;
    public Output Push() => Git("push", "-q", "-u", "origin", "HEAD");
    public Output MergeBranch(string name) => Git("merge", "--no-edit", "-q", name);
    public void NewBranch(string name) => Must("switch", "-q", "-c", name);
    public void SwitchTo(string name) => Must("switch", "-q", name);
    public List<string> Branches() => Must("branch", "--format=%(refname:short)").Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    public readonly record struct Commit_(string Rev, string Date, string Author, string Subject);

    /// <summary>Checkpoints that touched a file, newest first.</summary>
    public List<Commit_> Log(string projectPath, int max = 50)
    {
        var r = Git("log", "-n", max.ToString(System.Globalization.CultureInfo.InvariantCulture), "--format=%h%x1f%ad%x1f%an%x1f%s", "--date=short", "--", RepoPath(projectPath));
        if (r.Code != 0) return new();
        return r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\x1f')).Where(p => p.Length == 4)
            .Select(p => new Commit_(p[0], p[1], p[2], p[3])).ToList();
    }

    /// <summary>Registers Kettle's merge driver in this repository's config (git runs <paramref name="command"/> with
    /// %O %A %B %P), and the .gitattributes lines that use it.</summary>
    public void SetUpMergeDriver(string command)
    {
        Must("config", "merge.kettle.name", "Kettle scenes, prefabs and data files (by object and property)");
        Must("config", "merge.kettle.driver", command + " %O %A %B %P");
    }

    // ---- conflicts left by the merge driver ----

    public string ConflictsFile => Path.Combine(GitDir, "kettle-conflicts.json");

    public List<Conflict> Conflicts()
    {
        if (!File.Exists(ConflictsFile)) return new();
        try { return Value.ParseJson(Disk.ReadText(ConflictsFile, ConflictsFile)).Items.Select(Conflict.FromValue).ToList(); }
        catch (Exception e) when (e is not CommandError && Disk.Unreadable(e))
        {
            throw new CommandError($"the list of conflicts can't be read ({e.Message}): delete {ConflictsFile} once the files are as you want them");
        }
    }

    public void SaveConflicts(List<Conflict> all)
    {
        if (all.Count == 0) { Disk.Delete(ConflictsFile, ConflictsFile); return; }
        Disk.Write(ConflictsFile, Merge.Pretty(Value.Array(all.Select(c => c.ToValue()))), ConflictsFile);
    }

    /// <summary>The merge driver's side: replaces the conflicts recorded for one file (repository path).</summary>
    public static void RecordConflicts(string gitDir, string repoPath, List<Conflict> conflicts)
    {
        string file = Path.Combine(gitDir, "kettle-conflicts.json");
        var all = new List<Conflict>();
        try { if (File.Exists(file)) all = Value.ParseJson(Disk.ReadText(file, file)).Items.Select(Conflict.FromValue).ToList(); }
        catch (Exception e) when (Disk.Unreadable(e)) { Kettle.Log.Warn($"{file} couldn't be read ({e.Message}): written afresh"); }
        all.RemoveAll(c => c.File == repoPath);
        all.AddRange(conflicts);
        if (all.Count == 0) { if (File.Exists(file)) Disk.Delete(file, file); return; }
        Disk.Write(file, Merge.Pretty(Value.Array(all.Select(c => c.ToValue()))), file);
    }

    /// <summary>The .gitattributes Kettle writes in a new project: its files merge by object and property, and big
    /// binary assets (images, models, sounds) go to Git LFS.</summary>
    public const string Attributes = """
        # Kettle: scenes, prefabs and data files merge by object and property (`kettle changes setup` registers the driver)
        *.scene.json merge=kettle
        *.prefab.json merge=kettle
        *.asset.json merge=kettle
        kettle.assets.json merge=kettle
        kettle.project.json merge=kettle
        *.json text eol=lf
        *.kcmd text eol=lf
        *.cs text eol=lf
        # big binary assets live in Git LFS
        *.png filter=lfs diff=lfs merge=lfs -text
        *.jpg filter=lfs diff=lfs merge=lfs -text
        *.jpeg filter=lfs diff=lfs merge=lfs -text
        *.tga filter=lfs diff=lfs merge=lfs -text
        *.psd filter=lfs diff=lfs merge=lfs -text
        *.exr filter=lfs diff=lfs merge=lfs -text
        *.hdr filter=lfs diff=lfs merge=lfs -text
        *.ktx2 filter=lfs diff=lfs merge=lfs -text
        *.glb filter=lfs diff=lfs merge=lfs -text
        *.gltf filter=lfs diff=lfs merge=lfs -text
        *.fbx filter=lfs diff=lfs merge=lfs -text
        *.obj filter=lfs diff=lfs merge=lfs -text
        *.wav filter=lfs diff=lfs merge=lfs -text
        *.ogg filter=lfs diff=lfs merge=lfs -text
        *.flac filter=lfs diff=lfs merge=lfs -text
        *.mp3 filter=lfs diff=lfs merge=lfs -text

        """;

    public const string Ignore = """
        .kettle/
        build/

        """;
}
