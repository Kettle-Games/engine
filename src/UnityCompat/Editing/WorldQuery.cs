using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Asks the running world things without a screenshot (M12): objects near a point, the zones (trigger volumes) and
    /// ground at a point, an object's saved values, and frame time by system. Answers are JSON, for agents and logs.
    /// </summary>
    public static class WorldQuery
    {
        public static string Run(string[] a)
        {
            if (a.Length == 0) return Commands.No + "query near|zone|values|frame";
            switch (a[0].ToLowerInvariant())
            {
                case "near":
                {
                    if (a.Length < 2 || !EditContext.ResolvePoint(a[1], out var p)) return Commands.No + "near <point> [radius]";
                    float r = a.Length > 2 ? float.Parse(a[2], CultureInfo.InvariantCulture) : 10f;
                    return Near(p, r, 20);
                }
                case "zone":
                {
                    if (a.Length < 2 || !EditContext.ResolvePoint(a[1], out var p)) return Commands.No + "zone <point>";
                    return Zone(p);
                }
                case "values":
                {
                    if (a.Length < 2) return Commands.No + "values <object> [Component]";
                    var go = EditContext.ResolveObject(a[1]);
                    if (go == null) return Commands.No + $"nothing called '{a[1]}'";
                    return Values(go, a.Length > 2 ? a[2] : null);
                }
                case "frame": return Frame();
                default: return Commands.No + $"no query '{a[0]}'";
            }
        }

        /// <summary>Named objects with something to see or touch (a renderer or collider) within a radius, nearest first.</summary>
        public static string Near(Vector3 p, float radius, int max)
        {
            var found = new List<(float d, GameObject go)>();
            var seen = new HashSet<GameObject>();
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None)) Consider(r.gameObject, r.bounds.ClosestPoint(p));
            foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsSortMode.None)) if (!(c is TerrainCollider)) Consider(c.gameObject, c.bounds.ClosestPoint(p));
            void Consider(GameObject go, Vector3 closest)
            {
                if (go == null || !go.activeInHierarchy) return;
                // report the object, not its parts: climb to the outermost parent that is itself near (not a folder of
                // many things, and not the scene's grouping objects far away)
                var t = go.transform;
                while (t.parent != null && t.parent.childCount <= 32 && Vector3.Distance(t.parent.position, p) <= radius) t = t.parent;
                go = t.gameObject;
                float d = Vector3.Distance(p, closest);
                if (d > radius || !seen.Add(go)) return;
                found.Add((d, go));
            }
            found.Sort((x, y) => x.d.CompareTo(y.d));
            var sb = new StringBuilder("{\"at\":").Append(EditContext.V(p)).Append(",\"radius\":").Append(radius.ToString("0.##", CultureInfo.InvariantCulture)).Append(",\"objects\":[");
            for (int i = 0; i < found.Count && i < max; i++)
            {
                if (i > 0) sb.Append(',');
                var t = found[i].go.transform;
                sb.Append("{\"name\":").Append(EditContext.Q(EditContext.Path(t))).Append(",\"distance\":").Append(found[i].d.ToString("0.##", CultureInfo.InvariantCulture))
                  .Append(",\"position\":").Append(EditContext.V(t.position)).Append('}');
            }
            return sb.Append("],\"count\":").Append(found.Count).Append('}').ToString();
        }

        /// <summary>The trigger volumes that hold a point, and the ground height under it.</summary>
        public static string Zone(Vector3 p)
        {
            var sb = new StringBuilder("{\"at\":").Append(EditContext.V(p)).Append(",\"zones\":[");
            bool first = true;
            foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsSortMode.None))
            {
                if (c == null || !c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy || !c.bounds.Contains(p)) continue;
                if (c is not BoxCollider && c is not SphereCollider && c is not CapsuleCollider) { }
                else if ((c.ClosestPoint(p) - p).sqrMagnitude > 1e-4f) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"name\":").Append(EditContext.Q(EditContext.Path(c.transform))).Append(",\"behaviours\":[");
                bool f2 = true;
                foreach (var mb in c.GetComponents<MonoBehaviour>()) { if (mb == null) continue; if (!f2) sb.Append(','); f2 = false; sb.Append(EditContext.Q(mb.GetType().Name)); }
                sb.Append("]}");
            }
            sb.Append(']');
            var terrain = Terrain.activeTerrain;
            foreach (var t in Terrain.activeTerrains)
            {
                var tp = t.GetPosition(); var sz = t.terrainData != null ? t.terrainData.size : Vector3.zero;
                if (p.x >= tp.x && p.z >= tp.z && p.x <= tp.x + sz.x && p.z <= tp.z + sz.z) { terrain = t; break; }
            }
            if (terrain != null) sb.Append(",\"terrain\":").Append(EditContext.Q(terrain.name)).Append(",\"ground\":").Append((terrain.SampleHeight(p) + terrain.GetPosition().y).ToString("0.##", CultureInfo.InvariantCulture));
            return sb.Append('}').ToString();
        }

        /// <summary>An object's saved values, per component (or one component).</summary>
        public static string Values(GameObject go, string component)
        {
            var sb = new StringBuilder("{\"object\":").Append(EditContext.Q(EditContext.Path(go.transform)))
                .Append(",\"active\":").Append(go.activeSelf ? "true" : "false").Append(",\"position\":").Append(EditContext.V(go.transform.position)).Append(",\"components\":{");
            bool first = true;
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                if (component != null && !string.Equals(c.GetType().Name, component, StringComparison.OrdinalIgnoreCase)) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append(EditContext.Q(c.GetType().Name)).Append(":{");
                bool f2 = true;
                if (c is MonoBehaviour)
                    foreach (var f in EditCommands.SerializedFieldsOf(c.GetType()))
                    {
                        if (!f2) sb.Append(',');
                        f2 = false;
                        object v; try { v = f.GetValue(c); } catch { v = null; }
                        sb.Append(EditContext.Q(f.Name)).Append(':').Append(EditContext.Q(Commands.Format(v)));
                    }
                else if (c is Behaviour b) sb.Append("\"m_Enabled\":").Append(b.enabled ? "true" : "false");
                sb.Append('}');
            }
            return sb.Append("}}").ToString();
        }

        /// <summary>Frame time by system (milliseconds, smoothed over about ten frames).</summary>
        public static string Frame()
        {
            var sb = new StringBuilder("{\"frameMs\":").Append(FrameTimes.AverageFrameMs.ToString("0.##", CultureInfo.InvariantCulture)).Append(",\"systems\":{");
            for (int i = 0; i < (int)FrameTimes.Section.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(EditContext.Q(FrameTimes.Names[i])).Append(':').Append(FrameTimes.Ms((FrameTimes.Section)i).ToString("0.##", CultureInfo.InvariantCulture));
            }
            var r = RenderBridge.Instance?.Renderer;
            sb.Append("},\"draws\":").Append(r?.DrawCallsLastFrame ?? 0).Append(",\"gcGen0\":").Append(GC.CollectionCount(0));
            return sb.Append('}').ToString();
        }
    }
}
