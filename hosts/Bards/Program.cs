using System;
using System.IO;
using Kettle.Hosting;

// Bards on Kettle, for development: the generic host running projects/bards, with the game and its plug-in built in.
//   dotnet run --project hosts/Bards [-- --headless --frames 300 --shot docs/status/x.png --camera x,y,z,yaw,pitch --scene Assets/Overworld.unity]
// BARDS_ROOT (or --project) points at another copy of the Unity folder.
namespace Bards.Host
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            var root = KettleHost.FindEngineRoot() ?? Directory.GetCurrentDirectory();
            var project = KettleProject.Load(Path.Combine(root, "projects", "bards"));
            if (Environment.GetEnvironmentVariable("BARDS_ROOT") is string unity && unity.Length > 0) project.UnityRoot = unity.Replace('\\', '/');
            return KettleHost.Run(project, args);
        }
    }
}
