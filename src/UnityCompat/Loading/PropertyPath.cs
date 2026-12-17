using System;
using System.Collections;
using System.Reflection;
using Kettle.Assets;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Loading
{
    /// <summary>Applies a prefab override (propertyPath + value/objectReference) to a live object.
    /// Paths look like "m_LocalPosition.x", "m_Materials.Array.data[0]", "list.Array.size", "data.items.Array.data[2].name".</summary>
    public static class PropertyPath
    {
        public static void Apply(object target, string path, string value, YamlNode objectReference, YamlValues.RefResolver resolve)
        {
            if (target is GameObject go) { ApplyGameObject(go, path, value); return; }
            if (target is Transform t && ApplyTransform(t, path, value)) return;
            var parts = path.Split('.');
            try { Set(target, parts, 0, value, objectReference, resolve); }
            catch (Exception e) { Log.Warn($"prefab override {target.GetType().Name}.{path}: {e.Message}"); }
        }

        static void ApplyGameObject(GameObject go, string path, string v)
        {
            switch (path)
            {
                case "m_Name": go.name = v; break;
                case "m_IsActive": go.activeSelfFlag = v == "1"; break;
                case "m_Layer": go.layerValue = int.Parse(v); break;
                case "m_TagString": go.tagValue = v; break;
                case "m_StaticEditorFlags": case "m_Icon": case "m_NavMeshLayer": break;
                default: Log.NotYet("GameObject override " + path); break;
            }
        }

        static bool ApplyTransform(Transform t, string path, string v)
        {
            float f() => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
            switch (path)
            {
                case "m_LocalPosition.x": t.localPos.x = f(); break;
                case "m_LocalPosition.y": t.localPos.y = f(); break;
                case "m_LocalPosition.z": t.localPos.z = f(); break;
                case "m_LocalRotation.x": t.localRot.x = f(); break;
                case "m_LocalRotation.y": t.localRot.y = f(); break;
                case "m_LocalRotation.z": t.localRot.z = f(); break;
                case "m_LocalRotation.w": t.localRot.w = f(); break;
                case "m_LocalScale.x": t.localScl.x = f(); break;
                case "m_LocalScale.y": t.localScl.y = f(); break;
                case "m_LocalScale.z": t.localScl.z = f(); break;
                case "m_RootOrder": case "m_LocalEulerAnglesHint.x": case "m_LocalEulerAnglesHint.y": case "m_LocalEulerAnglesHint.z": case "m_ConstrainProportionsScale": break;
                default: return false;
            }
            t.MarkDirty();
            return true;
        }

        static readonly BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Recursively walks the path, writing value types back on the way out.</summary>
        static object Set(object obj, string[] parts, int i, string value, YamlNode objRef, YamlValues.RefResolver resolve)
        {
            string p = parts[i];
            if (p == "Array" && i + 1 < parts.Length)
            {
                string next = parts[i + 1];
                if (next == "size")
                {
                    int size = int.Parse(value);
                    return Resize(obj, size);
                }
                if (next.StartsWith("data["))
                {
                    int idx = int.Parse(next.Substring(5, next.Length - 6));
                    var list = (IList)obj;
                    var et = obj is Array a ? a.GetType().GetElementType() : obj.GetType().GetGenericArguments()[0];
                    if (idx >= list.Count)
                    {
                        if (obj is Array) { obj = Resize(obj, idx + 1); list = (IList)obj; }
                        else while (list.Count <= idx) list.Add(et.IsValueType ? Activator.CreateInstance(et) : null);
                    }
                    if (i + 2 == parts.Length) list[idx] = Leaf(et, value, objRef, resolve);
                    else
                    {
                        var el = list[idx] ?? Activator.CreateInstance(et, true);
                        list[idx] = Set(el, parts, i + 2, value, objRef, resolve);
                    }
                    return obj;
                }
            }
            var type = obj.GetType();
            var m = YamlValues.FindMember(type, p) ?? FindPlain(type, p);
            if (m == null) { Log.NotYet($"override path {type.Name}.{string.Join('.', parts)}"); return obj; }
            Type mt = m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;
            object cur = m is FieldInfo ff ? ff.GetValue(obj) : ((PropertyInfo)m).CanRead ? ((PropertyInfo)m).GetValue(obj) : null;
            object nv;
            if (i + 1 == parts.Length) nv = Leaf(mt, value, objRef, resolve);
            else
            {
                if (cur == null) cur = mt.IsArray ? Array.CreateInstance(mt.GetElementType(), 0) : Activator.CreateInstance(mt, true);
                nv = Set(cur, parts, i + 1, value, objRef, resolve);
            }
            if (m is FieldInfo fi) fi.SetValue(obj, nv); else ((PropertyInfo)m).SetValue(obj, nv);
            return obj;
        }

        static MemberInfo FindPlain(Type t, string name)
        {
            // Sub-fields of Unity structs: x/y/z/w, r/g/b/a, m_Bits ...
            if (t == typeof(LayerMask) && name == "m_Bits") return typeof(LayerMask).GetField("m_Mask", All);
            for (var x = t; x != null; x = x.BaseType)
            {
                var f = x.GetField(name, All | BindingFlags.DeclaredOnly); if (f != null) return f;
                var pr = x.GetProperty(name, All | BindingFlags.DeclaredOnly); if (pr != null && pr.CanWrite) return pr;
            }
            return null;
        }

        static object Resize(object obj, int size)
        {
            if (obj is Array a)
            {
                var n = Array.CreateInstance(a.GetType().GetElementType(), size);
                Array.Copy(a, n, Math.Min(size, a.Length));
                return n;
            }
            var list = (IList)obj;
            var et = obj.GetType().GetGenericArguments()[0];
            while (list.Count > size) list.RemoveAt(list.Count - 1);
            while (list.Count < size) list.Add(et.IsValueType ? Activator.CreateInstance(et) : et == typeof(string) ? "" : null);
            return obj;
        }

        static object Leaf(Type t, string value, YamlNode objRef, YamlValues.RefResolver resolve)
        {
            if (typeof(Object).IsAssignableFrom(t)) return YamlValues.Convert(objRef, t, resolve);
            return ParseScalar(t, value ?? "");
        }

        static object ParseScalar(Type t, string v)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (t == typeof(string)) return v;
            if (t == typeof(bool)) return v == "1" || v == "true";
            if (t == typeof(float)) return float.Parse(v, inv);
            if (t == typeof(double)) return double.Parse(v, inv);
            if (t == typeof(int)) return int.Parse(v, inv);
            if (t == typeof(long)) return long.Parse(v, inv);
            if (t == typeof(uint)) return uint.Parse(v, inv);
            if (t == typeof(byte)) return byte.Parse(v, inv);
            if (t.IsEnum) return Enum.ToObject(t, long.Parse(v, inv));
            if (t == typeof(LayerMask)) return (LayerMask)int.Parse(v, inv);
            if (t == typeof(Color) || t == typeof(Color32)) return YamlValues.Convert(null, t, null);
            return t.IsValueType ? Activator.CreateInstance(t) : null;
        }
    }
}
