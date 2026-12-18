using UnityEngine;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using Kettle;
using Kettle.Compat;

namespace UnityEngine.Rendering
{
    // ---- parameters ----

    public abstract class VolumeParameter
    {
        public const string k_DebuggerDisplay = "{m_Value} ({m_OverrideState})";
        protected bool m_OverrideState;
        public virtual bool overrideState { get => m_OverrideState; set => m_OverrideState = value; }
        internal abstract void Interp(VolumeParameter from, VolumeParameter to, float t);
        public abstract void SetValue(VolumeParameter parameter);
        internal abstract object BoxedValue { get; }
        public T GetValue<T>() => ((VolumeParameter<T>)this).value;
        public virtual void Release() { }
        protected internal virtual void OnEnable() { }
        protected internal virtual void OnDisable() { }
        public static bool IsObjectParameter(Type type) => false;
    }

    [Serializable]
    public class VolumeParameter<T> : VolumeParameter, IEquatable<VolumeParameter<T>>
    {
        protected T m_Value;
        public virtual T value { get => m_Value; set => m_Value = value; }
        public VolumeParameter() : this(default, false) { }
        protected VolumeParameter(T value, bool overrideState) { m_Value = value; m_OverrideState = overrideState; }
        public void Override(T x) { overrideState = true; value = x; }
        public virtual void Interp(T from, T to, float t) => m_Value = t > 0f ? to : from;
        internal override void Interp(VolumeParameter from, VolumeParameter to, float t) => Interp(((VolumeParameter<T>)from).value, ((VolumeParameter<T>)to).value, t);
        public override void SetValue(VolumeParameter parameter) => m_Value = ((VolumeParameter<T>)parameter).m_Value;
        internal override object BoxedValue => m_Value;
        public bool Equals(VolumeParameter<T> other) => other != null && EqualityComparer<T>.Default.Equals(m_Value, other.m_Value) && m_OverrideState == other.m_OverrideState;
        public override string ToString() => $"{value} ({overrideState})";
        public static explicit operator T(VolumeParameter<T> prop) => prop.m_Value;
    }

    [Serializable] public class BoolParameter : VolumeParameter<bool>
    {
        public enum DisplayType { Checkbox, EnumPopup }
        public DisplayType displayType;
        public BoolParameter(bool value, bool overrideState = false) : base(value, overrideState) { }
        public BoolParameter(bool value, DisplayType displayType, bool overrideState = false) : base(value, overrideState) { this.displayType = displayType; }
    }
    [Serializable] public class LayerMaskParameter : VolumeParameter<LayerMask> { public LayerMaskParameter(LayerMask value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class IntParameter : VolumeParameter<int>
    {
        public IntParameter(int value, bool overrideState = false) : base(value, overrideState) { }
        public override void Interp(int from, int to, float t) => m_Value = (int)(from + (to - from) * t);
    }
    [Serializable] public class NoInterpIntParameter : VolumeParameter<int> { public NoInterpIntParameter(int value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class MinIntParameter : IntParameter
    {
        public int min;
        public MinIntParameter(int value, int min, bool overrideState = false) : base(value, overrideState) { this.min = min; }
        public override int value { get => m_Value; set => m_Value = Math.Max(value, min); }
    }
    [Serializable] public class MaxIntParameter : IntParameter
    {
        public int max;
        public MaxIntParameter(int value, int max, bool overrideState = false) : base(value, overrideState) { this.max = max; }
        public override int value { get => m_Value; set => m_Value = Math.Min(value, max); }
    }
    [Serializable] public class ClampedIntParameter : IntParameter
    {
        public int min, max;
        public ClampedIntParameter(int value, int min, int max, bool overrideState = false) : base(value, overrideState) { this.min = min; this.max = max; }
        public override int value { get => m_Value; set => m_Value = Mathf.Clamp(value, min, max); }
    }
    [Serializable] public class FloatParameter : VolumeParameter<float>
    {
        public FloatParameter(float value, bool overrideState = false) : base(value, overrideState) { }
        public override void Interp(float from, float to, float t) => m_Value = from + (to - from) * t;
    }
    [Serializable] public class NoInterpFloatParameter : VolumeParameter<float> { public NoInterpFloatParameter(float value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class MinFloatParameter : FloatParameter
    {
        public float min;
        public MinFloatParameter(float value, float min, bool overrideState = false) : base(value, overrideState) { this.min = min; }
        public override float value { get => m_Value; set => m_Value = Mathf.Max(value, min); }
    }
    [Serializable] public class MaxFloatParameter : FloatParameter
    {
        public float max;
        public MaxFloatParameter(float value, float max, bool overrideState = false) : base(value, overrideState) { this.max = max; }
        public override float value { get => m_Value; set => m_Value = Mathf.Min(value, max); }
    }
    [Serializable] public class ClampedFloatParameter : FloatParameter
    {
        public float min, max;
        public ClampedFloatParameter(float value, float min, float max, bool overrideState = false) : base(value, overrideState) { this.min = min; this.max = max; }
        public override float value { get => m_Value; set => m_Value = Mathf.Clamp(value, min, max); }
    }
    [Serializable] public class FloatRangeParameter : VolumeParameter<Vector2>
    {
        public float min, max;
        public FloatRangeParameter(Vector2 value, float min, float max, bool overrideState = false) : base(value, overrideState) { this.min = min; this.max = max; }
        public override void Interp(Vector2 from, Vector2 to, float t) => m_Value = Vector2.Lerp(from, to, t);
    }
    [Serializable] public class ColorParameter : VolumeParameter<Color>
    {
        public bool hdr, showAlpha = true, showEyeDropper = true;
        public ColorParameter(Color value, bool overrideState = false) : base(value, overrideState) { }
        public ColorParameter(Color value, bool hdr, bool showAlpha, bool showEyeDropper, bool overrideState = false) : base(value, overrideState) { this.hdr = hdr; this.showAlpha = showAlpha; this.showEyeDropper = showEyeDropper; }
        public override void Interp(Color from, Color to, float t) => m_Value = new Color(from.r + (to.r - from.r) * t, from.g + (to.g - from.g) * t, from.b + (to.b - from.b) * t, from.a + (to.a - from.a) * t);
    }
    [Serializable] public class Vector2Parameter : VolumeParameter<Vector2>
    {
        public Vector2Parameter(Vector2 value, bool overrideState = false) : base(value, overrideState) { }
        public override void Interp(Vector2 from, Vector2 to, float t) => m_Value = from + (to - from) * t;
    }
    [Serializable] public class Vector3Parameter : VolumeParameter<Vector3>
    {
        public Vector3Parameter(Vector3 value, bool overrideState = false) : base(value, overrideState) { }
        public override void Interp(Vector3 from, Vector3 to, float t) => m_Value = from + (to - from) * t;
    }
    [Serializable] public class Vector4Parameter : VolumeParameter<Vector4>
    {
        public Vector4Parameter(Vector4 value, bool overrideState = false) : base(value, overrideState) { }
        public override void Interp(Vector4 from, Vector4 to, float t) => m_Value = from + (to - from) * t;
    }
    [Serializable] public class TextureParameter : VolumeParameter<Texture>
    {
        public TextureDimension dimension;
        public TextureParameter(Texture value, bool overrideState = false) : base(value, overrideState) { }
        public TextureParameter(Texture value, TextureDimension dimension, bool overrideState = false) : base(value, overrideState) { this.dimension = dimension; }
    }
    [Serializable] public class NoInterpTextureParameter : VolumeParameter<Texture> { public NoInterpTextureParameter(Texture value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class Texture2DParameter : VolumeParameter<Texture> { public Texture2DParameter(Texture value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class RenderTextureParameter : VolumeParameter<RenderTexture> { public RenderTextureParameter(RenderTexture value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class CubemapParameter : VolumeParameter<Texture> { public CubemapParameter(Texture value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class AnimationCurveParameter : VolumeParameter<AnimationCurve> { public AnimationCurveParameter(AnimationCurve value, bool overrideState = false) : base(value, overrideState) { } }
    [Serializable] public class TextureCurveParameter : VolumeParameter<TextureCurve>
    {
        public TextureCurveParameter(TextureCurve value, bool overrideState = false) : base(value, overrideState) { }
        public override void Release() => m_Value?.Release();
    }
    [Serializable] public sealed class EnumParameter<T> : VolumeParameter<T> where T : Enum { public EnumParameter(T value, bool overrideState = false) : base(value, overrideState) { } }

    /// <summary>A curve the color-grading shaders sample (Unity bakes it to a 128-texel texture; here it's evaluated on the CPU
    /// and the renderer can bake <see cref="Bake"/>). Empty = flat at zeroValue. Looping curves wrap across the bounds.</summary>
    [Serializable]
    public class TextureCurve : IDisposable
    {
        const int k_Precision = 128;
        AnimationCurve curve;
        AnimationCurve loopingCurve;
        bool loop;
        float zeroValue;
        Vector2 range;
        bool dirty = true;
        float[] baked;
        public int version;
        public int length => curve.length;
        public Keyframe this[int index] => curve[index];
        public TextureCurve(AnimationCurve baseCurve, float zeroValue, bool loop, in Vector2 bounds) : this(baseCurve.keys, zeroValue, loop, bounds) { }
        public TextureCurve(Keyframe[] keys, float zeroValue, bool loop, in Vector2 bounds)
        {
            curve = new AnimationCurve(keys ?? new Keyframe[0]);
            this.zeroValue = zeroValue;
            this.loop = loop;
            range = new Vector2(bounds.x, bounds.y);
            SetDirty();
        }
        public void SetDirty() { dirty = true; version++; }
        public int AddKey(float time, float value) { int r = curve.AddKey(time, value); SetDirty(); return r; }
        public int MoveKey(int index, in Keyframe key) { int r = curve.MoveKey(index, key); SetDirty(); return r; }
        public void RemoveKey(int index) { curve.RemoveKey(index); SetDirty(); }
        public void Release() { baked = null; }
        public void Dispose() => Release();
        public void Interp(TextureCurve from, TextureCurve to, float t)
        {
            var src = t > 0f ? to : from;
            curve = new AnimationCurve(src.curve.keys);
            zeroValue = src.zeroValue; loop = src.loop; range = src.range;
            SetDirty();
        }

        AnimationCurve Effective()
        {
            if (!loop || curve.length < 2) return curve;
            if (!dirty && loopingCurve != null) return loopingCurve;
            var keys = curve.keys;
            float span = range.y - range.x;
            var l = new List<Keyframe>(keys.Length + 2);
            var first = keys[0]; var last = keys[keys.Length - 1];
            last.time -= span; l.Add(last);
            l.AddRange(keys);
            first.time += span; l.Add(first);
            loopingCurve = new AnimationCurve(l.ToArray());
            return loopingCurve;
        }
        public float Evaluate(float time)
        {
            if (curve.length == 0) return zeroValue;
            if (!loop || curve.length == 1) return curve.Evaluate(time);
            var e = Effective();
            dirty = false;
            return e.Evaluate(time);
        }
        /// <summary>128 samples over the bounds (what Unity's curve texture holds).</summary>
        public float[] Bake()
        {
            if (baked != null && !dirty) return baked;
            baked ??= new float[k_Precision];
            for (int i = 0; i < k_Precision; i++)
                baked[i] = Evaluate(range.x + (range.y - range.x) * i / (k_Precision - 1f));
            dirty = false;
            return baked;
        }
        public Texture2D GetTexture()
        {
            var vals = Bake();
            var t = new Texture2D(k_Precision, 1, TextureFormat.RFloat, false, true) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            for (int i = 0; i < k_Precision; i++) t.PixelsHDR[i] = new Color(vals[i], vals[i], vals[i], 1);
            t.Apply(false, false);
            return t;
        }
    }

    // ---- components & profiles ----

    /// <summary>A set of volume parameters (Bloom, Tonemapping...). Parameters are the instance's VolumeParameter fields,
    /// found by reflection once per type.</summary>
    [Serializable]
    public class VolumeComponent : ScriptableObject
    {
        static readonly Dictionary<Type, FieldInfo[]> fieldsByType = new Dictionary<Type, FieldInfo[]>();
        internal static void ClearFieldCache() => fieldsByType.Clear();
        List<VolumeParameter> paramList;
        public bool active = true;
        public string displayName { get; protected set; } = "";
        public ReadOnlyCollection<VolumeParameter> parameters => Params().AsReadOnly();

        internal List<VolumeParameter> Params()
        {
            if (paramList != null) return paramList;
            var t = GetType();
            if (!fieldsByType.TryGetValue(t, out var fields))
            {
                var l = new List<FieldInfo>();
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (typeof(VolumeParameter).IsAssignableFrom(f.FieldType)) l.Add(f);
                l.Sort((a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
                fieldsByType[t] = fields = l.ToArray();
            }
            paramList = new List<VolumeParameter>(fields.Length);
            foreach (var f in fields) paramList.Add((VolumeParameter)f.GetValue(this));
            return paramList;
        }
        /// <summary>Re-reads the parameter fields (after a field was replaced by assignment).</summary>
        internal void RefreshParams() => paramList = null;

        public virtual void Override(VolumeComponent state, float interpFactor)
        {
            var mine = Params(); var theirs = state.Params();
            for (int i = 0; i < mine.Count; i++)
            {
                var p = mine[i];
                if (!p.overrideState) continue;
                var s = theirs[i];
                s.overrideState = true;
                s.Interp(s, p, interpFactor);
            }
        }
        public void SetAllOverridesTo(bool state) { foreach (var p in Params()) p.overrideState = state; }
        public bool AnyPropertiesIsOverridden() { foreach (var p in Params()) if (p.overrideState) return true; return false; }
        public virtual void Release() { foreach (var p in Params()) p?.Release(); }
        protected virtual void OnEnable() { }
        protected virtual void OnDisable() { }
        public override int GetHashCode() => base.GetHashCode();
    }

    [Serializable]
    public sealed class VolumeProfile : ScriptableObject
    {
        public List<VolumeComponent> components = new List<VolumeComponent>();
        public bool isDirty = true;
        public int version;
        public void Reset() { isDirty = true; version++; }
        public T Add<T>(bool overrides = false) where T : VolumeComponent => (T)Add(typeof(T), overrides);
        public VolumeComponent Add(Type type, bool overrides = false)
        {
            if (Has(type)) throw new InvalidOperationException("Component already exists in the volume");
            var c = (VolumeComponent)CreateInstance(type);
            c.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            c.name = type.Name;
            c.SetAllOverridesTo(overrides);
            components.Add(c);
            isDirty = true; version++;
            return c;
        }
        public void Remove<T>() where T : VolumeComponent => Remove(typeof(T));
        public void Remove(Type type)
        {
            int i = components.FindIndex(c => c != null && c.GetType() == type);
            if (i >= 0) { components.RemoveAt(i); isDirty = true; version++; }
        }
        public bool Has<T>() where T : VolumeComponent => Has(typeof(T));
        public bool Has(Type type) { foreach (var c in components) if (c != null && c.GetType() == type) return true; return false; }
        public bool HasSubclassOf(Type type) { foreach (var c in components) if (c != null && c.GetType().IsSubclassOf(type)) return true; return false; }
        public bool TryGet<T>(out T component) where T : VolumeComponent
        {
            foreach (var c in components) if (c is T t && c.GetType() == typeof(T)) { component = t; return true; }
            component = null; return false;
        }
        public bool TryGet<T>(Type type, out T component) where T : VolumeComponent
        {
            foreach (var c in components) if (c != null && c.GetType() == type) { component = (T)c; return true; }
            component = null; return false;
        }
        public bool TryGetSubclassOf<T>(Type type, out T component) where T : VolumeComponent
        {
            foreach (var c in components) if (c != null && c.GetType().IsSubclassOf(type)) { component = (T)c; return true; }
            component = null; return false;
        }
        public bool TryGetAllSubclassOf<T>(Type type, List<T> result) where T : VolumeComponent
        {
            int n = result.Count;
            foreach (var c in components) if (c != null && c.GetType().IsSubclassOf(type)) result.Add((T)c);
            return result.Count > n;
        }
    }

    /// <summary>A volume. Only global volumes are blended for now (local ones, blended by distance to their colliders: not yet).</summary>
    public class Volume : MonoBehaviour
    {
        VolumeProfile shared, instance;
        public bool isGlobal = true;
        public float priority;
        public float blendDistance;
        [Range(0f, 1f)] public float weight = 1f;
        public bool runInEditMode;
        public VolumeProfile sharedProfile { get => shared; set { shared = value; instance = null; } }
        /// <summary>Like Unity: reading it instantiates a copy of the shared profile owned by this volume.</summary>
        public VolumeProfile profile
        {
            get
            {
                if (instance != null) return instance;
                instance = ScriptableObject.CreateInstance<VolumeProfile>();
                if (shared != null)
                {
                    instance.name = shared.name;
                    foreach (var c in shared.components)
                    {
                        if (c == null) continue;
                        var copy = (VolumeComponent)Instantiate(c);
                        copy.RefreshParams();
                        instance.components.Add(copy);
                    }
                }
                return instance;
            }
            set { instance = value; }
        }
        public bool HasInstantiatedProfile() => instance != null;
        /// <summary>The profile actually used: the instantiated one if any, else the shared one.</summary>
        public VolumeProfile profileRef => instance != null ? instance : shared;
        void OnEnable() { if (!VolumeRegistry.Volumes.Contains(this)) VolumeRegistry.Volumes.Add(this); }
        void OnDisable() { VolumeRegistry.Volumes.Remove(this); }
    }

    internal static class VolumeRegistry
    {
        public static readonly List<Volume> Volumes = new List<Volume>();
    }

    /// <summary>The blended result for a camera: one component instance per type, reset to defaults then overridden by the volumes.</summary>
    public sealed class VolumeStack : IDisposable
    {
        internal readonly Dictionary<Type, VolumeComponent> components = new Dictionary<Type, VolumeComponent>();
        internal readonly Dictionary<Type, VolumeComponent> defaults = new Dictionary<Type, VolumeComponent>();
        public bool isValid => true;
        public T GetComponent<T>() where T : VolumeComponent => (T)GetComponent(typeof(T));
        public VolumeComponent GetComponent(Type type)
        {
            if (components.TryGetValue(type, out var c)) return c;
            c = (VolumeComponent)ScriptableObject.CreateInstance(type);
            c.hideFlags = HideFlags.HideAndDontSave;
            components[type] = c;
            var d = (VolumeComponent)ScriptableObject.CreateInstance(type);
            d.hideFlags = HideFlags.HideAndDontSave;
            defaults[type] = d;
            return c;
        }
        internal void ResetToDefaults()
        {
            foreach (var kv in components)
            {
                var cur = kv.Value.Params(); var def = defaults[kv.Key].Params();
                for (int i = 0; i < cur.Count; i++) { cur[i].SetValue(def[i]); cur[i].overrideState = false; }
            }
        }
        public void Dispose() { components.Clear(); defaults.Clear(); }
    }

    public sealed class VolumeManager
    {
        public static VolumeManager instance { get; } = new VolumeManager();
        public VolumeStack stack { get; set; } = new VolumeStack();
        public VolumeStack CreateStack() => new VolumeStack();
        public void DestroyStack(VolumeStack s) => s?.Dispose();
        public bool isInitialized => true;
        public void Update(Transform trigger, LayerMask layerMask) => Kettle.Compat.VolumeStackEvaluator.Evaluate(stack);
        public void Update(VolumeStack s, Transform trigger, LayerMask layerMask) => Kettle.Compat.VolumeStackEvaluator.Evaluate(s);
        public Volume[] GetVolumes(LayerMask layerMask) => VolumeRegistry.Volumes.ToArray();
    }
}

namespace Kettle.Compat
{
    using UnityEngine;
    using UnityEngine.Rendering;
    using UnityEngine.Rendering.Universal;

    /// <summary>Blends volumes into a stack: global ones always, local ones by distance (blendDistance) from the volume's
    /// position — Unity uses the volume's colliders; with no physics here a local volume counts as a point/sphere of radius 0
    /// (local volumes: not yet). Volumes are applied in priority order (lowest first), each lerping by its weight.
    /// Allocation-free once the stack has seen every component type.</summary>
    public static class VolumeStackEvaluator
    {
        static readonly List<Volume> sorted = new List<Volume>();
        static readonly List<float> weights = new List<float>();
        static readonly Dictionary<Camera, UnityEngine.Rendering.VolumeStack> perCamera = new Dictionary<Camera, UnityEngine.Rendering.VolumeStack>();

        /// <summary>The camera's own stack, evaluated at its position with its URP volume layer mask.</summary>
        public static UnityEngine.Rendering.VolumeStack Evaluate(Camera camera)
        {
            if (camera == null) return Evaluate(VolumeManager.instance.stack, Vector3.zero, -1);
            if (!perCamera.TryGetValue(camera, out var s)) { s = new UnityEngine.Rendering.VolumeStack(); perCamera[camera] = s; }
            var urp = camera.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            int mask = urp != null ? urp.volumeLayerMask.value : 1;
            var trigger = urp != null && urp.volumeTrigger != null ? urp.volumeTrigger : camera.transform;
            return Evaluate(s, trigger.position, mask);
        }

        public static UnityEngine.Rendering.VolumeStack Evaluate(UnityEngine.Rendering.VolumeStack stack) => Evaluate(stack, Vector3.zero, -1);

        public static UnityEngine.Rendering.VolumeStack Evaluate(UnityEngine.Rendering.VolumeStack stack, Vector3 position, int layerMask)
        {
            sorted.Clear();
            foreach (var v in VolumeRegistry.Volumes)
            {
                if (v == null || !v.isActiveAndEnabled || v.weight <= 0f || v.profileRef == null) continue;
                if ((layerMask & (1 << v.gameObject.layer)) == 0) continue;
                sorted.Add(v);
            }
            // insertion sort by priority (stable)
            for (int i = 1; i < sorted.Count; i++)
            {
                var x = sorted[i]; int j = i - 1;
                while (j >= 0 && sorted[j].priority > x.priority) { sorted[j + 1] = sorted[j]; j--; }
                sorted[j + 1] = x;
            }
            // make sure every component type that appears has a slot, then reset
            foreach (var v in sorted)
                foreach (var c in v.profileRef.components)
                    if (c != null && !stack.components.ContainsKey(c.GetType())) stack.GetComponent(c.GetType());
            stack.ResetToDefaults();
            foreach (var v in sorted)
            {
                float w = Mathf.Clamp01(v.weight);
                if (!v.isGlobal)
                {
                    float d = (v.transform.position - position).magnitude;
                    if (d > v.blendDistance) continue;
                    if (v.blendDistance > 0f) w *= 1f - d / v.blendDistance;
                }
                foreach (var c in v.profileRef.components)
                {
                    if (c == null || !c.active) continue;
                    c.Override(stack.components[c.GetType()], w);
                }
            }
            return stack;
        }

        /// <summary>Evaluates at a position/layer mask and flattens the result into <paramref name="result"/> (no allocation).</summary>
        public static void Evaluate(Vector3 position, int layerMask, ref PostResult result)
        {
            var s = Evaluate(VolumeManager.instance.stack, position, layerMask);
            PostResult.From(s, ref result);
        }
        /// <summary>Evaluates for a camera (its own stack) and flattens the result.</summary>
        public static void Evaluate(Camera camera, ref PostResult result) => PostResult.From(Evaluate(camera), ref result);

        /// <summary>Forget a camera's stack (when it's destroyed).</summary>
        public static void Forget(Camera camera) => perCamera.Remove(camera);
    }

    /// <summary>The evaluated post-processing state as plain fields (names match Kettle.Render.PostSettings), for the bridge to copy.
    /// "On" flags follow URP's IsActive() checks. Colours are linear as authored (Unity's colour parameters are sRGB-authored
    /// values used as-is by URP's shaders, which linearise where needed).</summary>
    public struct PostResult
    {
        // Bloom
        public bool BloomOn; public float BloomThreshold, BloomIntensity, BloomScatter, BloomClamp; public Color BloomTint; public bool BloomHighQuality;
        // Tonemapping
        public bool TonemapNeutral, TonemapAces;
        // Colour adjustments
        public float PostExposure, Contrast, Saturation, HueShift; public Color ColorFilter;
        /// <summary>ColorCurves.satVsSat approximated as one vibrance amount (curve value at sat 0.3 = 0.5 × (1 + vibrance)); 0 when
        /// flat. Exact only for a one-bump curve; not yet: sampling <see cref="SatVsSat"/> as a lookup in post.</summary>
        public float Vibrance;
        /// <summary>The full sat-vs-sat curve (null when absent/flat) if the renderer wants it exactly: TextureCurve.Bake() → 128 samples.</summary>
        public TextureCurve SatVsSat;
        public bool ColorCurvesOn;
        // White balance
        public bool WhiteBalanceOn; public float WhiteBalanceTemp, WhiteBalanceTint;
        // Split toning
        public bool SplitToningOn; public Color SplitShadows, SplitHighlights; public float SplitBalance;
        // Vignette
        public bool VignetteOn; public float VignetteIntensity, VignetteSmoothness; public Color VignetteColor; public Vector2 VignetteCenter; public bool VignetteRounded;
        // Depth of field (Gaussian)
        public bool DofOn, DofGaussian, DofHighQuality; public float DofGaussianStart, DofGaussianEnd, DofGaussianMaxRadius;
        public float DofFocusDistance, DofAperture, DofFocalLength;
        /// <summary>Bumped each From() so consumers can tell a fresh evaluation.</summary>
        public int Serial;

        public static void From(UnityEngine.Rendering.VolumeStack s, ref PostResult r)
        {
            var bloom = s.GetComponent<Bloom>();
            r.BloomThreshold = bloom.threshold.value; r.BloomIntensity = bloom.intensity.value; r.BloomScatter = bloom.scatter.value;
            r.BloomClamp = bloom.clamp.value; r.BloomTint = bloom.tint.value; r.BloomHighQuality = bloom.highQualityFiltering.value;
            r.BloomOn = bloom.active && bloom.IsActive();

            var tone = s.GetComponent<Tonemapping>();
            r.TonemapNeutral = tone.active && tone.mode.value == TonemappingMode.Neutral;
            r.TonemapAces = tone.active && tone.mode.value == TonemappingMode.ACES;

            var ca = s.GetComponent<ColorAdjustments>();
            r.PostExposure = ca.postExposure.value; r.Contrast = ca.contrast.value; r.Saturation = ca.saturation.value;
            r.HueShift = ca.hueShift.value; r.ColorFilter = ca.colorFilter.value;

            var cc = s.GetComponent<ColorCurves>();
            var sat = cc.satVsSat.value;
            r.ColorCurvesOn = cc.active && cc.satVsSat.overrideState;
            if (sat != null && sat.length > 0 && r.ColorCurvesOn) { r.SatVsSat = sat; r.Vibrance = 2f * sat.Evaluate(0.3f) - 1f; }
            else { r.SatVsSat = null; r.Vibrance = 0f; }

            var wb = s.GetComponent<WhiteBalance>();
            r.WhiteBalanceTemp = wb.temperature.value; r.WhiteBalanceTint = wb.tint.value;
            r.WhiteBalanceOn = wb.active && wb.IsActive();

            var st = s.GetComponent<SplitToning>();
            r.SplitShadows = st.shadows.value; r.SplitHighlights = st.highlights.value; r.SplitBalance = st.balance.value;
            r.SplitToningOn = st.active && st.IsActive();

            var vg = s.GetComponent<Vignette>();
            r.VignetteIntensity = vg.intensity.value; r.VignetteSmoothness = vg.smoothness.value; r.VignetteColor = vg.color.value;
            r.VignetteCenter = vg.center.value; r.VignetteRounded = vg.rounded.value;
            r.VignetteOn = vg.active && vg.IsActive();

            var dof = s.GetComponent<DepthOfField>();
            r.DofGaussian = dof.mode.value == DepthOfFieldMode.Gaussian;
            r.DofOn = dof.active && dof.IsActive();
            r.DofGaussianStart = dof.gaussianStart.value; r.DofGaussianEnd = dof.gaussianEnd.value; r.DofGaussianMaxRadius = dof.gaussianMaxRadius.value;
            r.DofHighQuality = dof.highQualitySampling.value;
            r.DofFocusDistance = dof.focusDistance.value; r.DofAperture = dof.aperture.value; r.DofFocalLength = dof.focalLength.value;
            r.Serial++;
        }
    }
}

namespace Kettle.Compat
{
    /// <summary>The contract's name for <see cref="VolumeStackEvaluator"/>. It shares its simple name with
    /// UnityEngine.Rendering.VolumeStack, so call it fully qualified (Kettle.Compat.VolumeStack.Evaluate) where both
    /// namespaces are imported.</summary>
    public static class VolumeStack
    {
        public static UnityEngine.Rendering.VolumeStack Evaluate(UnityEngine.Camera camera) => VolumeStackEvaluator.Evaluate(camera);
        /// <summary>Blend at a world position for a layer mask, flattened into <paramref name="result"/>. No allocation once warm.</summary>
        public static void Evaluate(UnityEngine.Vector3 position, int layerMask, ref PostResult result) => VolumeStackEvaluator.Evaluate(position, layerMask, ref result);
        public static void Evaluate(UnityEngine.Camera camera, ref PostResult result) => VolumeStackEvaluator.Evaluate(camera, ref result);
    }
}
