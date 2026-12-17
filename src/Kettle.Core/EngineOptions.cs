using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kettle
{
    /// <summary>Command line: --headless --frames N --shot path [--shot-at N] --camera x,y,z,yaw,pitch
    /// --size WxH --fixed-dt S --scene path --project path --record/--replay file.</summary>
    public sealed class EngineOptions
    {
        public bool Headless;
        public int Frames = -1;                 // -1 = run until quit
        public List<(string path, int frame)> Shots = new List<(string, int)>();
        public float[] Camera;                  // x,y,z,yaw,pitch (degrees)
        public int Width = 1600, Height = 900;
        public float FixedDeltaTime = 0;        // 0 = real time
        public string Scene;
        public string Project;
        public string Record, Replay;
        public bool EditorOpen;
        public Dictionary<string, string> Extra = new Dictionary<string, string>();

        public static EngineOptions Parse(string[] args)
        {
            var o = new EngineOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("missing value after " + a);
                switch (a)
                {
                    case "--headless": o.Headless = true; break;
                    case "--frames": o.Frames = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--shot": o.Shots.Add((Next(), -1)); break;
                    case "--shot-at":
                        if (o.Shots.Count == 0) throw new ArgumentException("--shot-at needs a --shot before it");
                        o.Shots[^1] = (o.Shots[^1].path, int.Parse(Next(), CultureInfo.InvariantCulture)); break;
                    case "--camera":
                        var parts = Next().Split(',');
                        o.Camera = new float[5];
                        for (int k = 0; k < parts.Length && k < 5; k++) o.Camera[k] = float.Parse(parts[k], CultureInfo.InvariantCulture);
                        break;
                    case "--size":
                        var wh = Next().Split('x');
                        o.Width = int.Parse(wh[0]); o.Height = int.Parse(wh[1]); break;
                    case "--fixed-dt": o.FixedDeltaTime = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--scene": o.Scene = Next(); break;
                    case "--project": o.Project = Next(); break;
                    case "--record": o.Record = Next(); break;
                    case "--replay": o.Replay = Next(); break;
                    case "--editor": o.EditorOpen = true; break;
                    default:
                        if (a.StartsWith("--"))
                        {
                            string key = a.Substring(2);
                            o.Extra[key] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
                        }
                        break;
                }
            }
            if (o.Headless && o.FixedDeltaTime == 0) o.FixedDeltaTime = 1f / 60f;
            if (o.Headless && o.Frames < 0) o.Frames = 120;
            return o;
        }

        /// <summary>Frame at which a shot with frame -1 is taken: the last frame.</summary>
        public int ShotFrame(int index) => Shots[index].frame >= 0 ? Shots[index].frame : Math.Max(0, Frames - 1);
    }
}
