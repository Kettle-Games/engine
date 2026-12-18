using System;

namespace Kettle.Cli
{
    /// <summary>`kettle new`: a new project (G2).</summary>
    public static class NewProject
    {
        public static int Create(string folder, string[] args)
        {
            Console.Error.WriteLine("kettle new: not yet");
            return 1;
        }
    }

    /// <summary>A project's script folders compiled as one assembly (G2).</summary>
    public static class ScriptProject
    {
        public static string Write(Kettle.Hosting.KettleProject p) => throw new BuildFailed("script folders: not yet");
    }
}
