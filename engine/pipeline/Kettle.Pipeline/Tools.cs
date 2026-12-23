using System.ComponentModel;
using System.Diagnostics;

namespace Kettle.Pipeline;

/// <summary>Running the programs a build needs (dotnet, git, codesign) and clearing the folders it makes.</summary>
public static class Tools
{
    public sealed record Ran(int Code, string Output, string Error);

    /// <summary>Runs a program to its end and returns all it printed. Both pipes are read at once: a program that fills
    /// one while only the other is read waits forever, and so would we. One that can't be started (not installed, not on
    /// PATH) is an <see cref="InvalidOperationException"/> naming it.</summary>
    public static Ran Run(ProcessStartInfo psi)
    {
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Win32Exception e) { throw new InvalidOperationException($"{psi.FileName} couldn't be started ({e.Message}): is it installed and on PATH?"); }
        using (p)
        {
            var err = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            string error = err.GetAwaiter().GetResult();
            p.WaitForExit();
            return new Ran(p.ExitCode, output, error);
        }
    }

    /// <summary>An MSBuild property on the command line. <c>;</c> and <c>,</c> would start another property and <c>%</c>
    /// an escape, and all three may be in a game's name or its folder's path.</summary>
    public static string Property(string name, string value)
        => $"-p:{name}={value.Replace("%", "%25").Replace(";", "%3B").Replace(",", "%2C")}";

    /// <summary>Deletes a folder Kettle made, with its read-only files (copies keep a source's read-only mark, and
    /// Windows won't delete those). A file still in use after a second is an <see cref="IOException"/> saying what to
    /// close.</summary>
    public static void DeleteFolder(string folder)
    {
        for (int tries = 0; Directory.Exists(folder); tries++)
        {
            try { Directory.Delete(folder, true); return; }
            catch (DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tries >= 10) throw new IOException($"{folder} can't be replaced ({e.Message.TrimEnd()}): close the game or program using it, then try again", e);
                if (tries == 0) Writable(folder); else Thread.Sleep(100);
            }
        }
    }

    /// <summary>Deletes one file Kettle made, read-only or not.</summary>
    public static void DeleteFile(string file)
    {
        try
        {
            if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
        catch (UnauthorizedAccessException e) { throw new IOException($"{file} can't be replaced ({e.Message.TrimEnd()}): close the program using it, then try again", e); }
    }

    // links are left alone: what they point at isn't Kettle's
    static void Writable(string folder)
    {
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // said by the delete that follows
    }
}
