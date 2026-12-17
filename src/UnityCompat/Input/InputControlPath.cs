using System;
using System.Collections.Generic;
using System.Text;

namespace UnityEngine.InputSystem
{
    /// <summary>Control paths: "&lt;Gamepad&gt;/leftStick/x", "/Keyboard/space", "*/{Submit}", "&lt;Gamepad&gt;/{Cancel}".
    /// Supported: a device part (&lt;layout&gt; — matches derived layouts —, /deviceName or *), then child names
    /// (case-insensitive, aliases too), {usage} and * per component.</summary>
    public static class InputControlPath
    {
        public const string Wildcard = "*";
        public const string DoubleWildcard = "**";
        public const char Separator = '/';

        [Flags]
        public enum HumanReadableStringOptions { None = 0, OmitDevice = 1 << 1, UseShortNames = 1 << 2 }

        /// <summary>The child of <paramref name="control"/> at a path relative to it ("dpad/up", "{Submit}", "space").</summary>
        public static InputControl TryFindChild(InputControl control, string path, int indexInPath = 0)
        {
            if (control == null || string.IsNullOrEmpty(path)) return null;
            if (indexInPath >= path.Length) return control;
            if (path[indexInPath] == Separator) indexInPath++;
            return FindChild(control, path, indexInPath);
        }

        public static TControl TryFindChild<TControl>(InputControl control, string path, int indexInPath = 0) where TControl : InputControl
            => TryFindChild(control, path, indexInPath) as TControl;

        /// <summary>The first control anywhere under <paramref name="control"/> (a device) matching a full path ("&lt;Gamepad&gt;/buttonSouth").</summary>
        public static InputControl TryFindControl(InputControl control, string path, int indexInPath = 0)
        {
            if (control == null || string.IsNullOrEmpty(path)) return null;
            var device = control.device;
            if (device == null) return null;
            int rest = MatchDevicePart(device, path);
            if (rest < 0) return null;
            return rest >= path.Length ? device : FindChild(device, path, rest);
        }

        public static TControl TryFindControl<TControl>(InputControl control, string path, int indexInPath = 0) where TControl : InputControl
            => TryFindControl(control, path, indexInPath) as TControl;

        public static bool Matches(string expected, InputControl control)
        {
            if (control == null || string.IsNullOrEmpty(expected)) return false;
            var list = new List<InputControl>();
            Resolve(expected, list);
            return list.Contains(control);
        }

        public static string TryGetDeviceLayout(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int i = path[0] == Separator ? 1 : 0;
            if (i < path.Length && path[i] == '<')
            {
                int close = path.IndexOf('>', i);
                if (close > i) return path.Substring(i + 1, close - i - 1);
            }
            return null;
        }

        public static string TryGetControlLayout(string path)
        {
            var list = new List<InputControl>();
            Resolve(path, list);
            return list.Count > 0 ? list[0].layout : null;
        }

        /// <summary>"Space [Keyboard]", "Left Stick [Gamepad]", "Left Button [Mouse]".</summary>
        public static string ToHumanReadableString(string path, HumanReadableStringOptions options = HumanReadableStringOptions.None, InputControl control = null)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            string layout = TryGetDeviceLayout(path);
            InputControl found = control;
            if (found == null)
            {
                var list = new List<InputControl>();
                Resolve(path, list);
                if (list.Count > 0) found = list[0];
            }
            string controlName;
            if (found != null) controlName = (options & HumanReadableStringOptions.UseShortNames) != 0 && found.shortDisplayName != null ? found.shortDisplayName : found.displayName;
            else
            {
                int slash = path.IndexOf('/', path.Length > 0 && path[0] == '/' ? 1 : 0);
                string rest = slash >= 0 ? path.Substring(slash + 1) : path;
                controlName = Humanize(rest.Trim('{', '}'));
            }
            if ((options & HumanReadableStringOptions.OmitDevice) != 0 || layout == null) return controlName;
            return $"{controlName} [{layout}]";
        }

        public static string ToHumanReadableString(string path, out string deviceLayoutName, out string controlPath, HumanReadableStringOptions options = HumanReadableStringOptions.None, InputControl control = null)
        {
            deviceLayoutName = TryGetDeviceLayout(path);
            int slash = path?.IndexOf('/', path.Length > 0 && path[0] == '/' ? 1 : 0) ?? -1;
            controlPath = slash >= 0 ? path.Substring(slash + 1) : path;
            return ToHumanReadableString(path, options | HumanReadableStringOptions.OmitDevice, control);
        }

        static string Humanize(string name)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '/') { sb.Append(' '); continue; }
                if (i == 0) sb.Append(char.ToUpperInvariant(c));
                else if (char.IsUpper(c) && !char.IsUpper(name[i - 1])) sb.Append(' ').Append(c);
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- resolution (binding paths → controls)

        /// <summary>Adds every control of every connected device matching a full path. Returns how many were added.</summary>
        internal static int Resolve(string path, List<InputControl> results)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            int count = 0;
            foreach (var device in InputSystem.devices)
            {
                int rest = MatchDevicePart(device, path);
                if (rest < 0) continue;
                if (rest >= path.Length) { results.Add(device); count++; continue; }
                count += FindAll(device, path, rest, results);
            }
            return count;
        }

        /// <summary>Matches the device part of a path; returns the index of the first child component, or -1.</summary>
        static int MatchDevicePart(InputDevice device, string path)
        {
            int i = 0;
            if (path[0] == Separator) i = 1;
            if (i >= path.Length) return -1;
            int end = path.IndexOf(Separator, i);
            if (end < 0) end = path.Length;
            var part = path.AsSpan(i, end - i);
            if (part.Length > 0 && part[0] == '<')
            {
                int close = part.IndexOf('>');
                if (close < 0) return -1;
                string layout = part.Slice(1, close - 1).ToString();
                if (!InputSystem.IsLayoutOrBasedOn(device.layout, layout)) return -1;
                var after = part.Slice(close + 1); // "{LeftHand}" device usages: Kettle devices have none
                if (after.Length > 0 && after[0] == '{') return -1;
            }
            else if (part.Length == 1 && part[0] == '*') { }
            else if (part.Length > 0 && part[0] == '{') return -1; // device by usage
            else if (!part.Equals(device.name.AsSpan(), StringComparison.OrdinalIgnoreCase)) return -1;
            return end + 1;
        }

        static InputControl FindChild(InputControl parent, string path, int start)
        {
            int end = path.IndexOf(Separator, start);
            if (end < 0) end = path.Length;
            var part = path.AsSpan(start, end - start);
            var children = parent.m_Children;
            for (int i = 0; i < children.Length; i++)
            {
                var c = children[i];
                if (!MatchesComponent(c, part)) continue;
                if (end >= path.Length) return c;
                var found = FindChild(c, path, end + 1);
                if (found != null) return found;
            }
            // a usage may sit deeper than the first level
            if (part.Length > 1 && part[0] == '{')
                for (int i = 0; i < children.Length; i++)
                {
                    var found = FindChild(children[i], path, start);
                    if (found != null) return found;
                }
            return null;
        }

        static int FindAll(InputControl parent, string path, int start, List<InputControl> results)
        {
            int end = path.IndexOf(Separator, start);
            if (end < 0) end = path.Length;
            var part = path.AsSpan(start, end - start);
            int count = 0;
            var children = parent.m_Children;
            for (int i = 0; i < children.Length; i++)
            {
                var c = children[i];
                if (!MatchesComponent(c, part)) continue;
                if (end >= path.Length) { if (!results.Contains(c)) { results.Add(c); count++; } }
                else count += FindAll(c, path, end + 1, results);
            }
            if (count == 0 && part.Length > 1 && part[0] == '{')
                for (int i = 0; i < children.Length; i++) count += FindAll(children[i], path, start, results);
            return count;
        }

        static bool MatchesComponent(InputControl c, ReadOnlySpan<char> part)
        {
            if (part.Length == 1 && part[0] == '*') return true;
            if (part.Length > 2 && part[0] == '{' && part[part.Length - 1] == '}')
                return c.HasUsage(part.Slice(1, part.Length - 2).ToString());
            if (part.Length > 0 && part[0] == '#') // #(display name)
            {
                var inner = part.Length > 3 && part[1] == '(' ? part.Slice(2, part.Length - 3) : part.Slice(1);
                return inner.Equals(c.displayName.AsSpan(), StringComparison.OrdinalIgnoreCase);
            }
            if (part.Equals(c.m_Name.AsSpan(), StringComparison.OrdinalIgnoreCase)) return true;
            var aliases = c.m_Aliases;
            for (int i = 0; i < aliases.Length; i++) if (part.Equals(aliases[i].AsSpan(), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
