using System.Globalization;
using System.Numerics;
using System.Text;

namespace Kettle.Capture;

/// <summary>
/// A cinematic camera's path, as a small versioned text file (diffs and merges like code):
/// <code>
/// kettle-camera 1
/// # frame  position        rotation (Unity Euler degrees)  fov  [focus distance]
/// key 0    0 8 -12         30 0 0                          60
/// key 120  6 4 -6          20 -40 0                        45   8
/// </code>
/// Positions follow a Catmull-Rom curve through the keys; rotations turn the short way between keys; field of view
/// and focus ease linearly. Before the first key and after the last, the camera holds still.
/// </summary>
public sealed class CameraPath
{
    public struct Key { public float Frame; public Vector3 Position; public Vector3 Euler; public float Fov; public float Focus; }

    public readonly List<Key> Keys = new();
    public string Name = "camera";

    public struct Pose { public Vector3 Position; public Quaternion Rotation; public float Fov; public float Focus; }

    public Pose At(float frame)
    {
        if (Keys.Count == 0) throw new InvalidOperationException("a camera path needs at least one key");
        if (frame <= Keys[0].Frame || Keys.Count == 1) return PoseOf(Keys[0]);
        if (frame >= Keys[^1].Frame) return PoseOf(Keys[^1]);
        int i = 0;
        while (Keys[i + 1].Frame < frame) i++;
        var k1 = Keys[i]; var k2 = Keys[i + 1];
        var k0 = i > 0 ? Keys[i - 1] : k1;
        var k3 = i + 2 < Keys.Count ? Keys[i + 2] : k2;
        float t = (frame - k1.Frame) / Math.Max(1e-6f, k2.Frame - k1.Frame);
        return new Pose
        {
            Position = CatmullRom(k0.Position, k1.Position, k2.Position, k3.Position, t),
            Rotation = Quaternion.Slerp(Kettle.Euler.ToQuaternion(k1.Euler), Kettle.Euler.ToQuaternion(k2.Euler), t),
            Fov = k1.Fov + (k2.Fov - k1.Fov) * t,
            Focus = k1.Focus + (k2.Focus - k1.Focus) * t,
        };
    }

    static Pose PoseOf(in Key k) => new() { Position = k.Position, Rotation = Kettle.Euler.ToQuaternion(k.Euler), Fov = k.Fov, Focus = k.Focus };

    static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * (2 * p1 + (p2 - p0) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (3 * p1 - p0 - 3 * p2 + p3) * t3);
    }

    public string ToText()
    {
        var sb = new StringBuilder("kettle-camera 1\n");
        foreach (var k in Keys)
        {
            sb.Append(CultureInfo.InvariantCulture, $"key {N(k.Frame)}  {N(k.Position.X)} {N(k.Position.Y)} {N(k.Position.Z)}  {N(k.Euler.X)} {N(k.Euler.Y)} {N(k.Euler.Z)}  {N(k.Fov)}");
            if (k.Focus != 0) sb.Append("  ").Append(N(k.Focus));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    static string N(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);

    public static CameraPath Load(string path)
    {
        var p = Parse(File.ReadAllText(path), path);
        p.Name = System.IO.Path.GetFileNameWithoutExtension(path);
        return p;
    }

    public static CameraPath Parse(string text, string where = "camera path")
    {
        var p = new CameraPath();
        var lines = text.Split('\n');
        int n = 0;
        foreach (var raw in lines)
        {
            n++;
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var w = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Keys.Count == 0 && n == 1)
            {
                if (w.Length != 2 || w[0] != "kettle-camera" || w[1] != "1") throw new FormatException($"{where}: expected \"kettle-camera 1\" on the first line");
                continue;
            }
            if (w[0] != "key" || w.Length is < 9 or > 10) throw new FormatException($"{where}:{n}: expected `key FRAME x y z  rx ry rz  FOV [FOCUS]`");
            float F(int i) => float.Parse(w[i], NumberStyles.Float, CultureInfo.InvariantCulture);
            var k = new Key { Frame = F(1), Position = new(F(2), F(3), F(4)), Euler = new(F(5), F(6), F(7)), Fov = F(8), Focus = w.Length == 10 ? F(9) : 0 };
            if (p.Keys.Count > 0 && k.Frame <= p.Keys[^1].Frame) throw new FormatException($"{where}:{n}: keys must go forward in frames");
            p.Keys.Add(k);
        }
        if (p.Keys.Count == 0) throw new FormatException($"{where}: no keys");
        return p;
    }
}

/// <summary>
/// A shot list: which frames of a replay to render, from which camera, as text:
/// <code>
/// kettle-shots 1
/// shot NAME  from 0 to 240  [camera FILE.camera]
/// shot jump  from mark:jump to +90                # a mark in the recording, and a length
/// </code>
/// Without a camera the scene's own camera is used. Frames count from the replay's first frame.
/// </summary>
public sealed class ShotList
{
    public sealed class Shot { public string Name; public int From, To; public string Camera; public CameraPath Path; }

    public readonly List<Shot> Shots = new();

    public int LastFrame => Shots.Count == 0 ? 0 : Shots.Max(s => s.To);

    public static ShotList Load(string path, IReadOnlyDictionary<string, int> marks = null)
    {
        var list = Parse(File.ReadAllText(path), path, marks);
        string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        foreach (var s in list.Shots) if (s.Camera != null) s.Path = CameraPath.Load(System.IO.Path.Combine(dir, s.Camera));
        return list;
    }

    public static ShotList Parse(string text, string where = "shot list", IReadOnlyDictionary<string, int> marks = null)
    {
        var list = new ShotList();
        int n = 0;
        bool header = false;
        foreach (var raw in text.Split('\n'))
        {
            n++;
            string line = raw;
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash];
            line = line.Trim();
            if (line.Length == 0) continue;
            var w = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (!header)
            {
                if (w.Length != 2 || w[0] != "kettle-shots" || w[1] != "1") throw new FormatException($"{where}: expected \"kettle-shots 1\" first");
                header = true;
                continue;
            }
            if (w[0] != "shot" || w.Length < 6 || w[2] != "from" || w[4] != "to") throw new FormatException($"{where}:{n}: expected `shot NAME from F to F [camera FILE]`");
            int Frame(string s, int after)
            {
                if (s.StartsWith("mark:", StringComparison.Ordinal))
                    return marks != null && marks.TryGetValue(s[5..], out int m) ? m : throw new FormatException($"{where}:{n}: the recording has no mark \"{s[5..]}\"");
                if (s[0] == '+') return after + int.Parse(s.AsSpan(1), CultureInfo.InvariantCulture);
                return int.Parse(s, CultureInfo.InvariantCulture);
            }
            var shot = new Shot { Name = w[1] };
            shot.From = Frame(w[3], 0);
            shot.To = Frame(w[5], shot.From);
            if (shot.To <= shot.From) throw new FormatException($"{where}:{n}: a shot ends after it starts");
            if (list.Shots.Any(s => s.Name == shot.Name)) throw new FormatException($"{where}:{n}: two shots called {shot.Name}");
            for (int i = 6; i < w.Length; i++)
            {
                if (w[i] == "camera" && i + 1 < w.Length) shot.Camera = w[++i];
                else throw new FormatException($"{where}:{n}: unknown \"{w[i]}\"");
            }
            list.Shots.Add(shot);
        }
        if (!header) throw new FormatException($"{where}: empty");
        return list;
    }
}
