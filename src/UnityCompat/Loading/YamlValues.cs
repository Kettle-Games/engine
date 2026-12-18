using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Kettle.Assets;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Loading
{
    /// <summary>Converts YAML nodes into C# values following Unity's serialization rules, and sets members by Unity's
    /// serialized names (m_Foo → field m_Foo / foo, property foo; FormerlySerializedAs).</summary>
    public static class YamlValues
    {
        /// <summary>Resolves an object reference node to a live object (local fileID or asset).</summary>
        public delegate Object RefResolver(ObjectRef r, Type expected);

        static readonly Dictionary<(Type, string), MemberInfo> memberCache = new Dictionary<(Type, string), MemberInfo>();
        static readonly HashSet<(Type, string)> missingLogged = new HashSet<(Type, string)>();

        /// <summary>Custom handlers for built-in component keys whose Unity name doesn't map to a member by the generic rule.</summary>
        public static readonly Dictionary<(Type, string), Action<object, YamlNode, RefResolver>> Special = new Dictionary<(Type, string), Action<object, YamlNode, RefResolver>>();

        static YamlValues()
        {
            // Line and trail renderers keep their settings in a nested "m_Parameters" block (plain property names)
            Action<object, YamlNode, RefResolver> parameters = (t, n, r) =>
            {
                var type = t.GetType();
                for (int i = 0; i < n.Count; i++)
                {
                    string k = n.KeyAt(i);
                    if (k == "serializedVersion") continue;
                    SetMember(t, type, "m_" + k, n[i], r);
                }
            };
            Special[(typeof(LineRenderer), "m_Parameters")] = parameters;
            // a light's shadow settings are one nested mapping in the file
            Special[(typeof(Light), "m_Shadows")] = (t, n, r) =>
            {
                var l = (Light)t;
                l.shadows = (LightShadows)n.GetInt("m_Type", 0);
                l.shadowStrength = F(n, "m_Strength", 1);
                l.shadowBias = F(n, "m_Bias", 0.05f);
                l.shadowNormalBias = F(n, "m_NormalBias", 0.4f);
                l.shadowNearPlane = F(n, "m_NearPlane", 0.2f);
            };
            Special[(typeof(TrailRenderer), "m_Parameters")] = parameters;
            // AudioSource keeps 3D settings as curves; Kettle has the single values (first key)
            float FirstKey(YamlNode n, float fallback) { var c = n["m_Curve"]; return c != null && c.Count > 0 ? c[0]["value"]?.ToFloat(fallback) ?? fallback : fallback; }
            Special[(typeof(AudioSource), "panLevelCustomCurve")] = (t, n, r) => ((AudioSource)t).spatialBlend = FirstKey(n, 0f);
            Special[(typeof(AudioSource), "spreadCustomCurve")] = (t, n, r) => ((AudioSource)t).spread = FirstKey(n, 0f) * 360f;
            Special[(typeof(AudioSource), "reverbZoneMixCustomCurve")] = (t, n, r) => ((AudioSource)t).reverbZoneMix = FirstKey(n, 1f);
            Special[(typeof(AudioSource), "rolloffCustomCurve")] = (t, n, r) => { };
            Special[(typeof(LineRenderer), "m_Positions")] = (t, n, r) =>
            {
                var pts = (Vector3[])Convert(n, typeof(Vector3[]), r);
                var lr = (LineRenderer)t;
                lr.positionCount = pts?.Length ?? 0;
                if (pts != null) lr.SetPositions(pts);
            };
        }
        /// <summary>Keys to ignore for every type (bookkeeping Unity writes).</summary>
        static readonly HashSet<string> ignoredKeys = new HashSet<string>
        {
            "m_ObjectHideFlags", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "m_GameObject", "m_Script",
            "m_EditorHideFlags", "m_EditorClassIdentifier", "serializedVersion", "m_Name", "m_Father", "m_Children", "m_RootOrder",
            "m_LocalEulerAnglesHint", "m_ConstrainProportionsScale", "m_StaticEditorFlags", "m_Icon", "m_NavMeshLayer",
            // renderer/terrain settings for features Kettle doesn't have (lightmapping, ray tracing, static batching, editor state)
            "m_DynamicOccludee", "m_RayTraceProcedural", "m_RayTracingAccelStructBuildFlagsOverride", "m_RayTracingAccelStructBuildFlags",
            "m_SmallMeshCulling", "m_ForceMeshLod", "m_MeshLodSelectionBias", "m_StaticBatchInfo", "m_StaticBatchRoot",
            "m_LightProbeVolumeOverride", "m_PreserveUVs", "m_IgnoreNormalsForChartDetection", "m_ImportantGI",
            "m_SelectedEditorRenderState", "m_MinimumChartSize", "m_AutoUVMaxDistance", "m_AutoUVMaxAngle", "m_LightmapParameters",
            "m_GlobalIlluminationMeshLod", "m_MaskInteraction", "m_SortingLayer", "m_SplatMapDistance", "m_StaticShadowCaster", "m_IgnoreQualitySettings",
            "m_DeringLightProbesForTrees", "m_ReceiveGI", "m_ScaleInLightmap", "m_EnableTreesAndDetailsRayTracing",
            "m_EnableHeightmapLODFrustumCulling", "m_TreeMotionVectorModeOverride", "m_StitchLightmapSeams", "m_ApplyActiveColorSpace",
            "m_Resource", "SpatializePostEffects", "m_ReceivesEvents", "m_SortingBucketNormalizedSize",
        };
        /// <summary>Serialized names whose API property isn't simply the name without "m_".</summary>
        static readonly Dictionary<string, string> renamed = new Dictionary<string, string>
        {
            { "m_CastShadows", "shadowCastingMode" },
            { "OutputAudioMixerGroup", "outputAudioMixerGroup" }, { "m_audioClip", "clip" }, { "Loop", "loop" }, { "Mute", "mute" },
            { "Spatialize", "spatialize" }, { "Priority", "priority" }, { "DopplerLevel", "dopplerLevel" }, { "MinDistance", "minDistance" },
            { "MaxDistance", "maxDistance" }, { "Pan2D", "panStereo" }, { "BypassEffects", "bypassEffects" },
            { "BypassListenerEffects", "bypassListenerEffects" }, { "BypassReverbZones", "bypassReverbZones" }, { "m_BackGroundColor", "backgroundColor" },
            { "field of view", "fieldOfView" }, { "near clip plane", "nearClipPlane" }, { "far clip plane", "farClipPlane" },
            { "orthographic", "orthographic" }, { "orthographic size", "orthographicSize" }, { "m_NormalizedViewPortRect", "rect" },
        };

        public static void ApplyMapping(object target, YamlNode body, RefResolver resolve)
        {
            var type = target.GetType();
            for (int i = 0; i < body.Count; i++)
            {
                string key = body.KeyAt(i);
                if (ignoredKeys.Contains(key)) continue;
                if (key == "m_Enabled" && (target is Behaviour || target is ScriptableObject)) continue;   // the loader sets Behaviour.enabled itself
                if ((key == "m_Active" || key == "m_Version") && target is UnityEngine.Rendering.Universal.ScriptableRendererFeature) continue;   // set by the pipeline importer
                SetMember(target, type, key, body[i], resolve);
            }
        }

        public static bool SetMember(object target, Type type, string key, YamlNode node, RefResolver resolve)
        {
            if (Special.TryGetValue((type, key), out var special) || TryBaseSpecial(type, key, out special))
            {
                try { special(target, node, resolve); } catch (Exception e) { Log.Warn($"load {type.Name}.{key}: {e.Message}"); }
                return true;
            }
            var m = FindMember(type, key);
            if (m == null)
            {
                if (missingLogged.Add((type, key)))
                {
                    // a key the game's own script no longer has is stale data, which Unity skips too; one of ours is a gap
                    if (type.Assembly.Equals(typeof(Object).Assembly)) Log.NotYet($"serialized {type.Name}.{key}");
                    else if (!(target is MonoBehaviour)) Log.Info($"load: {type.Name}.{key} is in the data but not in the script (skipped, as Unity does)");
                }
                return false;
            }
            try
            {
                var mt = m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;
                object existing = m is FieldInfo ff ? ff.GetValue(target) : null;
                var value = Convert(node, mt, resolve, existing);
                if (m is FieldInfo fi) fi.SetValue(target, value);
                else ((PropertyInfo)m).SetValue(target, value);
            }
            catch (Exception e)
            {
                if (missingLogged.Add((type, "!" + key))) Log.Warn($"load {type.Name}.{key}: {(e is TargetInvocationException t ? t.InnerException?.Message : e.Message)}");
            }
            return true;
        }

        static bool TryBaseSpecial(Type type, string key, out Action<object, YamlNode, RefResolver> a)
        {
            for (var t = type.BaseType; t != null && t != typeof(object); t = t.BaseType)
                if (Special.TryGetValue((t, key), out a)) return true;
            a = null;
            return false;
        }

        public static MemberInfo FindMember(Type type, string key)
        {
            if (memberCache.TryGetValue((type, key), out var m)) return m;
            m = Lookup(type, key);
            memberCache[(type, key)] = m;
            return m;
        }

        static MemberInfo Lookup(Type type, string key)
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            bool script = typeof(MonoBehaviour).IsAssignableFrom(type) || typeof(ScriptableObject).IsAssignableFrom(type) || !typeof(Object).IsAssignableFrom(type);
            bool engineType = type.Assembly == typeof(Object).Assembly;
            for (var t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                var f = t.GetField(key, all | BindingFlags.DeclaredOnly);
                if (f != null && !f.IsStatic && (!script || engineType || SerializedFields.IsSerialized(f))) return f;
                foreach (var ff in t.GetFields(all | BindingFlags.DeclaredOnly))
                    foreach (UnityEngine.Serialization.FormerlySerializedAsAttribute fs in ff.GetCustomAttributes(typeof(UnityEngine.Serialization.FormerlySerializedAsAttribute), false))
                        if (fs.oldName == key) return ff;
            }
            if (!engineType && script) return null;
            // Built-in components: m_Foo → property foo / field foo
            if ((key.StartsWith("m_") && key.Length > 2) || renamed.ContainsKey(key))
            {
                string n = renamed.TryGetValue(key, out var rn) ? rn : char.ToLowerInvariant(key[2]) + key.Substring(3);
                for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                {
                    var p = t.GetProperty(n, all | BindingFlags.DeclaredOnly);
                    if (p != null && p.CanWrite && p.GetIndexParameters().Length == 0) return p;
                    var f = t.GetField(n, all | BindingFlags.DeclaredOnly);
                    if (f != null && !f.IsStatic) return f;
                }
            }
            else
            {
                for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                {
                    var p = t.GetProperty(key, all | BindingFlags.DeclaredOnly);
                    if (p != null && p.CanWrite && p.GetIndexParameters().Length == 0) return p;
                }
            }
            return null;
        }

        static float F(YamlNode n, string k, float d = 0) => n != null && n.TryGet(k, out var c) ? c.ToFloat(d) : d;

        /// <summary>YAML → value of type t. 'existing' lets serializable class instances be filled in place.</summary>
        public static object Convert(YamlNode n, Type t, RefResolver resolve, object existing = null)
        {
            if (n == null) return t.IsValueType ? Activator.CreateInstance(t) : null;
            if (t == typeof(string)) return n.IsScalar ? n.Value : null;
            if (t == typeof(bool)) return n.ToInt(0) != 0 || n.Value == "true";
            // bitmasks (m_CullingMask, m_RenderingLayerMask...) are written as {m_Bits: 4294967295}; keep the bits
            if (!n.IsScalar && n["m_Bits"] is YamlNode bits) n = bits;
            if (t == typeof(int)) return unchecked((int)n.ToLong(0));
            if (t == typeof(float)) return n.ToFloat(0);
            if (t == typeof(double)) return n.ToDouble(0);
            if (t == typeof(long)) return n.ToLong(0);
            if (t == typeof(uint)) return unchecked((uint)n.ToLong(0));
            if (t == typeof(ulong)) return n.ToULong(0);
            if (t == typeof(short)) return (short)n.ToInt(0);
            if (t == typeof(ushort)) return (ushort)n.ToInt(0);
            if (t == typeof(byte)) return (byte)n.ToInt(0);
            if (t == typeof(sbyte)) return (sbyte)n.ToInt(0);
            if (t == typeof(char)) return (char)n.ToInt(0);
            if (t.IsEnum)
            {
                if (n.IsScalar && long.TryParse(n.Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv)) return Enum.ToObject(t, lv);
                return n.IsScalar && Enum.TryParse(t, n.Value, true, out var ev) ? ev : Activator.CreateInstance(t);
            }
            if (t == typeof(Vector2)) return new Vector2(F(n, "x"), F(n, "y"));
            if (t == typeof(Vector3)) return new Vector3(F(n, "x"), F(n, "y"), F(n, "z"));
            if (t == typeof(Vector4)) return new Vector4(F(n, "x"), F(n, "y"), F(n, "z"), F(n, "w"));
            if (t == typeof(Quaternion)) return new Quaternion(F(n, "x"), F(n, "y"), F(n, "z"), F(n, "w", 1));
            if (t == typeof(Vector2Int)) return new Vector2Int((int)F(n, "x"), (int)F(n, "y"));
            if (t == typeof(Vector3Int)) return new Vector3Int((int)F(n, "x"), (int)F(n, "y"), (int)F(n, "z"));
            if (t == typeof(Color))
            {
                if (n.IsScalar) return (Color)Color32FromUint((uint)n.ToULong(0));
                return new Color(F(n, "r"), F(n, "g"), F(n, "b"), F(n, "a", 1));
            }
            if (t == typeof(Color32))
            {
                if (n.IsScalar) return Color32FromUint((uint)n.ToULong(0));
                return (Color32)new Color(F(n, "r"), F(n, "g"), F(n, "b"), F(n, "a", 1));
            }
            if (t == typeof(Rect)) return new Rect(F(n, "x"), F(n, "y"), F(n, "width"), F(n, "height"));
            if (t == typeof(RectInt)) return new RectInt((int)F(n, "x"), (int)F(n, "y"), (int)F(n, "width"), (int)F(n, "height"));
            if (t == typeof(Bounds)) return new Bounds(Vec3(n["m_Center"]), Vec3(n["m_Extent"]) * 2);
            if (t == typeof(LayerMask)) return (LayerMask)(int)(n.IsScalar ? n.ToLong(0) : n["m_Bits"]?.ToLong(0) ?? 0);
            if (t == typeof(Matrix4x4))
            {
                var m = new Matrix4x4();
                for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) m[r, c] = F(n, $"e{r}{c}");
                return m;
            }
            if (t == typeof(AnimationCurve)) return Curve(n);
            if (t == typeof(Gradient)) return GradientOf(n);
            if (t == typeof(RectOffset)) return new RectOffset((int)F(n, "m_Left"), (int)F(n, "m_Right"), (int)F(n, "m_Top"), (int)F(n, "m_Bottom"));
            if (typeof(Object).IsAssignableFrom(t))
            {
                if (!ObjectRef.TryParse(n, out var r) || r.IsNull) return null;
                var o = resolve?.Invoke(r, t);
                if (o == null) return null;
                if (t.IsInstanceOfType(o)) return o;
                // A GameObject reference where a component is expected (or vice versa)
                if (o is GameObject g && typeof(Component).IsAssignableFrom(t)) return g.GetComponent(t);
                if (o is Component c && t == typeof(GameObject)) return c.gameObject;
                return null;
            }
            if (t.IsArray)
            {
                var et = t.GetElementType();
                if (n.IsScalar && TryHexArray(n.Value, et, out var packed)) return packed;
                if (!n.IsSequence) return Array.CreateInstance(et, 0);
                var a = Array.CreateInstance(et, n.Count);
                for (int i = 0; i < n.Count; i++) a.SetValue(Convert(n[i], et, resolve), i);
                return a;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                var et = t.GetGenericArguments()[0];
                var list = (IList)Activator.CreateInstance(t);
                if (n.IsScalar && TryHexArray(n.Value, et, out var packed)) { foreach (var x in packed) list.Add(x); return list; }
                if (n.IsSequence) for (int i = 0; i < n.Count; i++) list.Add(Convert(n[i], et, resolve));
                return list;
            }
            if (n.IsMapping)
            {
                object obj = existing != null && !t.IsValueType && t.IsInstanceOfType(existing) ? existing : CreateInstance(t);
                if (obj == null) return null;
                ApplyMapping(obj, n, resolve);
                return obj;
            }
            return t.IsValueType ? Activator.CreateInstance(t) : existing;
        }

        /// <summary>Unity writes arrays and lists of plain numbers as one hex string of their little-endian bytes
        /// (<c>notes: 3c0000003e000000…</c> is int[] { 60, 62, … }).</summary>
        static bool TryHexArray(string hex, Type et, out Array result)
        {
            result = null;
            if (!et.IsPrimitive || et == typeof(bool) || et == typeof(char) || et == typeof(IntPtr) || et == typeof(UIntPtr)) return false;
            hex = hex?.Trim();
            if (string.IsNullOrEmpty(hex)) { result = Array.CreateInstance(et, 0); return true; }
            int size = System.Runtime.InteropServices.Marshal.SizeOf(et);
            if (hex.Length % (size * 2) != 0) return false;
            byte[] bytes;
            try { bytes = System.Convert.FromHexString(hex); } catch (FormatException) { return false; }
            result = Array.CreateInstance(et, bytes.Length / size);
            Buffer.BlockCopy(bytes, 0, result, 0, bytes.Length);   // little-endian on x64, as Unity writes it
            return true;
        }

        static object CreateInstance(Type t)
        {
            if (t.IsAbstract || t.IsInterface) return null;
            try { return Activator.CreateInstance(t, nonPublic: true); }
            catch { return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t); }
        }

        public static Vector3 Vec3(YamlNode n) => new Vector3(F(n, "x"), F(n, "y"), F(n, "z"));
        static Color32 Color32FromUint(uint v) => new Color32((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF), (byte)(v >> 24));

        public static AnimationCurve Curve(YamlNode n)
        {
            var keys = new List<Keyframe>();
            var seq = n?["m_Curve"];
            if (seq != null && seq.IsSequence)
                for (int i = 0; i < seq.Count; i++)
                {
                    var k = seq[i];
                    keys.Add(new Keyframe(F(k, "time"), F(k, "value"), F(k, "inSlope"), F(k, "outSlope"), F(k, "inWeight", 1f / 3), F(k, "outWeight", 1f / 3)));
                }
            var c = new AnimationCurve(keys.ToArray());
            c.preWrapMode = WrapFromInfinity((int)F(n, "m_PreInfinity", 2));
            c.postWrapMode = WrapFromInfinity((int)F(n, "m_PostInfinity", 2));
            return c;
        }
        static WrapMode WrapFromInfinity(int v) => v == 0 ? WrapMode.PingPong : v == 1 ? WrapMode.Loop : WrapMode.ClampForever;

        public static Gradient GradientOf(YamlNode n)
        {
            var g = new Gradient();
            if (n == null) return g;
            int nc = (int)F(n, "m_NumColorKeys", 2), na = (int)F(n, "m_NumAlphaKeys", 2);
            var ck = new GradientColorKey[Math.Max(1, nc)];
            var ak = new GradientAlphaKey[Math.Max(1, na)];
            for (int i = 0; i < ck.Length; i++)
            {
                var k = n["key" + i];
                ck[i] = new GradientColorKey(new Color(F(k, "r"), F(k, "g"), F(k, "b"), 1), F(n, "ctime" + i) / 65535f);
            }
            for (int i = 0; i < ak.Length; i++) ak[i] = new GradientAlphaKey(F(n["key" + i], "a", 1), F(n, "atime" + i) / 65535f);
            g.SetKeys(ck, ak);
            g.mode = (GradientMode)(int)F(n, "m_Mode");
            return g;
        }
    }
}
