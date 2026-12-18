using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// What the person editing has in mind, readable by any client (panels, VR, scripts, voice, agents), so "this", "it"
    /// and "over there" resolve: the selection, what's under the pointer (the mouse in the editor, a controller's ray in
    /// VR), and what the camera looks at. The editor and VR set the cheap parts each frame (a selection, a ray); hits are
    /// worked out only when someone asks.
    /// </summary>
    public static class EditContext
    {
        public static GameObject Selected;
        /// <summary>The editor's own selection change (so a script or a voice "select" shows in its panels).</summary>
        public static Action<GameObject> SelectHook;
        /// <summary>The pointer's ray this frame and where it comes from ("mouse", "vr"), or no ray.</summary>
        public static Ray PointerRay;
        public static bool HasPointer;
        public static string PointerSource = "mouse";
        /// <summary>Which object is under the pointer (the editor answers with its mesh picking), on demand.</summary>
        public static Func<Ray, GameObject> PickHook;
        /// <summary>The camera's view ray (the editor's free camera in Edit, the game camera in Play), on demand.</summary>
        public static Func<Ray?> ViewHook;

        public static void SetPointer(Ray ray, string source) { PointerRay = ray; HasPointer = true; PointerSource = source; }
        public static void ClearPointer() => HasPointer = false;

        public static void Select(GameObject go)
        {
            Selected = go;
            SelectHook?.Invoke(go);
        }

        /// <summary>The object under the pointer, or null.</summary>
        public static GameObject Hovered => HasPointer ? (PickHook != null ? PickHook(PointerRay) : PhysicsPick(PointerRay)) : null;

        /// <summary>Where the pointer meets the world (colliders and terrain).</summary>
        public static bool PointedAt(out Vector3 point, out GameObject what) => Hit(HasPointer ? PointerRay : (Ray?)null, out point, out what);

        /// <summary>Where the view's centre meets the world.</summary>
        public static bool LookedAt(out Vector3 point, out GameObject what) => Hit(View(), out point, out what);

        static Ray? View()
        {
            var v = ViewHook?.Invoke();
            if (v != null) return v;
            var cam = Camera.main;
            return cam != null ? new Ray(cam.transform.position, cam.transform.forward) : (Ray?)null;
        }

        static bool Hit(Ray? ray, out Vector3 point, out GameObject what)
        {
            point = default; what = null;
            if (ray == null) return false;
            if (UnityEngine.Physics.Raycast(ray.Value, out var hit, 2000f))
            {
                point = hit.point; what = hit.collider != null ? hit.collider.gameObject : null;
                return true;
            }
            return false;
        }

        static GameObject PhysicsPick(Ray ray) => UnityEngine.Physics.Raycast(ray, out var hit, 2000f) && hit.collider != null ? hit.collider.gameObject : null;

        /// <summary>"this", "it", "that", "selected" → the selection, else what's pointed at; "pointed" / "hovered" → under
        /// the pointer; "looked" → what the view centres on; anything else is a name or a hierarchy path.</summary>
        public static GameObject ResolveObject(string word)
        {
            if (string.IsNullOrWhiteSpace(word)) return Selected;
            var w = word.Trim().ToLowerInvariant();
            if (w is "this" or "it" or "that" or "selected" or "selection" or "the selection") return Selected != null ? Selected : Hovered;
            if (w is "pointed" or "hovered" or "that one" or "this one") return Hovered;
            if (w is "looked" or "ahead") return LookedAt(out _, out var g) ? g : null;
            return Find(word.Trim());
        }

        /// <summary>"here" → the pointer's point (else the view's), "there" / "over there" → the same; "x,y,z" → that point;
        /// an object word ("this", "Horse") → where that object is.</summary>
        public static bool ResolvePoint(string word, out Vector3 p)
        {
            p = default;
            var w = (word ?? "there").Trim().ToLowerInvariant();
            var parts = w.Split(',');
            if (parts.Length == 3 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)) { p = new Vector3(x, y, z); return true; }
            if (w is not ("here" or "there" or "over there" or "pointed" or "looked") && ResolveObject(word) is GameObject go) { p = go.transform.position; return true; }
            if (w == "looked") return LookedAt(out p, out _);
            if (PointedAt(out p, out _)) return true;
            return LookedAt(out p, out _);
        }

        /// <summary>A loaded GameObject by exact name or hierarchy path ("Parent/Child"), then by name ignoring case, then the
        /// first whose name starts with the word (active ones first).</summary>
        public static GameObject Find(string name)
        {
            var go = GameObject.Find(name);
            if (go != null) return go;
            GameObject starts = null, inactive = null;
            foreach (var g in Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (g == null) continue;
                if (string.Equals(g.name, name, StringComparison.OrdinalIgnoreCase)) { if (g.activeInHierarchy) return g; inactive ??= g; }
                else if (starts == null && g.activeInHierarchy && g.name.StartsWith(name, StringComparison.OrdinalIgnoreCase)) starts = g;
            }
            return inactive ?? starts;
        }

        /// <summary>The context as JSON (for agents and logs).</summary>
        public static string Describe()
        {
            var sb = new StringBuilder("{");
            sb.Append("\"selected\":").Append(Q(Selected != null ? Path(Selected.transform) : null));
            var h = Hovered;
            sb.Append(",\"hovered\":").Append(Q(h != null ? Path(h.transform) : null));
            sb.Append(",\"pointer\":").Append(Q(HasPointer ? PointerSource : null));
            if (PointedAt(out var pp, out _)) sb.Append(",\"pointedAt\":").Append(V(pp));
            if (LookedAt(out var lp, out var lg)) sb.Append(",\"lookedAt\":").Append(V(lp)).Append(",\"lookedAtObject\":").Append(Q(lg != null ? Path(lg.transform) : null));
            return sb.Append('}').ToString();
        }

        public static string Path(Transform t)
        {
            var s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        internal static string Q(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        internal static string V(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "[{0:0.###},{1:0.###},{2:0.###}]", v.x, v.y, v.z);
    }
}
