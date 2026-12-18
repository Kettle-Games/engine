using System;
using System.IO;
using System.Linq;
using Kettle.Hosting;

namespace Kettle.Cli
{
    /// <summary>
    /// kettle run &lt;folder&gt; [engine options]   plays a project (its code built first)
    /// kettle edit &lt;folder&gt; [engine options]  the same, opened in the editor
    /// kettle build &lt;folder&gt; [--out dir] [--version v]   a standalone build players run without .NET or the project
    /// kettle new &lt;folder&gt; [--name n]          a new project with a scene, a script and settings
    /// With a kettle.project.json beside it (a shipped build), it plays that game.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            // a shipped build: the game beside the program
            var beside = Path.Combine(AppContext.BaseDirectory, KettleProject.FileName);
            if (File.Exists(beside) && (args.Length == 0 || args[0].StartsWith("-")))
                return KettleHost.Run(KettleProject.Load(beside), args);

            if (args.Length < 2 || args[0] is "-h" or "--help" or "help") return Usage();
            string verb = args[0], folder = Path.GetFullPath(args[1]);
            var rest = args.Skip(2).ToArray();
            try
            {
                switch (verb)
                {
                    case "run": return Run(folder, rest, edit: false);
                    case "edit": return Run(folder, rest, edit: true);
                    case "build": return Builder.Build(folder, rest);
                    case "new": return NewProject.Create(folder, rest);
                    default: return Usage();
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or BuildFailed)
            {
                Console.Error.WriteLine("kettle: " + e.Message);
                return 2;
            }
        }

        static int Run(string folder, string[] args, bool edit)
        {
            var project = KettleProject.Load(folder);
            // --code dir: the game's assemblies already built there (a build's trace runs); --no-build: last build's
            int ci = Array.IndexOf(args, "--code");
            string bin = ci >= 0 && ci + 1 < args.Length ? args[ci + 1]
                : args.Contains("--no-build") ? Builder.OutputFolder(project, release: false) : Builder.BuildCode(project, release: false);
            if (ci >= 0) args = args.Take(ci).Concat(args.Skip(ci + 2)).ToArray();
            args = args.Where(a => a != "--no-build").ToArray();
            if (edit && !args.Contains("--editor")) args = args.Append("--editor").ToArray();
            return KettleHost.Run(project, args, bin);
        }

        static int Usage()
        {
            Console.WriteLine("kettle run <folder> [options]     play a project (its code is built first; --no-build skips that)");
            Console.WriteLine("kettle edit <folder> [options]    the same, opened in the editor");
            Console.WriteLine("kettle build <folder> [--out dir] [--version v] [--no-check]");
            Console.WriteLine("                                  a standalone Windows build: a folder players run without .NET");
            Console.WriteLine("kettle new <folder> [--name n]    a new project: a scene with a camera, a light and ground, a script, settings");
            Console.WriteLine("options: --headless --frames n --shot file.png --scene path --camera x,y,z,yaw,pitch --fixed-dt s …");
            return 1;
        }
    }

    public sealed class BuildFailed : Exception { public BuildFailed(string m) : base(m) { } }
}
