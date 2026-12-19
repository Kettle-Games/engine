using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>One editable value of an engine component: its name in Unity's YAML, a label, and how to read and write it.</summary>
    public sealed class EngineProp
    {
        public string Path, Label, Header;
        public Type Type;
        public Func<Component, object> Get;
        public Action<Component, object> Set;
        public float Min = float.NaN, Max = float.NaN;
    }

    /// <summary>
    /// The engine's own components (Light, Camera, renderers, colliders, Rigidbody, AudioSource) as editable values, under
    /// the names Unity writes in scenes and prefabs, so the inspector edits them and Save writes them like any field.
    /// Only the values that matter to Bards' scenes; the rest stays as authored.
    /// </summary>
    public static class EngineProps
    {
        static readonly Dictionary<Type, List<EngineProp>> own = new Dictionary<Type, List<EngineProp>>();
        static readonly Dictionary<Type, List<EngineProp>> all = new Dictionary<Type, List<EngineProp>>();

        static void Add<T, V>(string path, string label, Func<T, V> get, Action<T, V> set, float min = float.NaN, float max = float.NaN, string header = null) where T : Component
        {
            if (!own.TryGetValue(typeof(T), out var l)) own[typeof(T)] = l = new List<EngineProp>();
            l.Add(new EngineProp
            {
                Path = path, Label = label, Header = header, Type = typeof(V), Min = min, Max = max,
                Get = c => get((T)c), Set = (c, v) => set((T)c, (V)v),
            });
        }

        static EngineProps()
        {
            Add<Light, LightType>("m_Type", "Type", l => l.type, (l, v) => l.type = v);
            Add<Light, Color>("m_Color", "Colour", l => l.color, (l, v) => l.color = v);
            Add<Light, float>("m_Intensity", "Intensity", l => l.intensity, (l, v) => l.intensity = v, 0);
            Add<Light, float>("m_Range", "Range", l => l.range, (l, v) => l.range = v, 0);
            Add<Light, float>("m_SpotAngle", "Spot angle", l => l.spotAngle, (l, v) => l.spotAngle = v, 1, 179);
            Add<Light, float>("m_BounceIntensity", "Indirect multiplier", l => l.bounceIntensity, (l, v) => l.bounceIntensity = v, 0);
            Add<Light, LightShadows>("m_Shadows.m_Type", "Shadows", l => l.shadows, (l, v) => l.shadows = v, header: "Shadows");
            Add<Light, float>("m_Shadows.m_Strength", "Strength", l => l.shadowStrength, (l, v) => l.shadowStrength = v, 0, 1);
            Add<Light, float>("m_Shadows.m_Bias", "Bias", l => l.shadowBias, (l, v) => l.shadowBias = v, 0, 2);
            Add<Light, float>("m_Shadows.m_NormalBias", "Normal bias", l => l.shadowNormalBias, (l, v) => l.shadowNormalBias = v, 0, 3);

            Add<Camera, CameraClearFlags>("m_ClearFlags", "Clear", c => c.clearFlags, (c, v) => c.clearFlags = v);
            Add<Camera, Color>("m_BackGroundColor", "Background", c => c.backgroundColor, (c, v) => c.backgroundColor = v);
            Add<Camera, float>("field of view", "Field of view", c => c.fieldOfView, (c, v) => c.fieldOfView = v, 1, 179);
            Add<Camera, float>("near clip plane", "Near clip", c => c.nearClipPlane, (c, v) => c.nearClipPlane = v, 0.001f);
            Add<Camera, float>("far clip plane", "Far clip", c => c.farClipPlane, (c, v) => c.farClipPlane = v, 0.01f);
            Add<Camera, bool>("orthographic", "Orthographic", c => c.orthographic, (c, v) => c.orthographic = v);
            Add<Camera, float>("orthographic size", "Size", c => c.orthographicSize, (c, v) => c.orthographicSize = v, 0.001f);
            Add<Camera, float>("m_Depth", "Depth", c => c.depth, (c, v) => c.depth = v);
            Add<Camera, float>("m_NormalizedViewPortRect.x", "Viewport x", c => c.rect.x, (c, v) => { var r = c.rect; r.x = v; c.rect = r; }, 0, 1, "Viewport");
            Add<Camera, float>("m_NormalizedViewPortRect.y", "Viewport y", c => c.rect.y, (c, v) => { var r = c.rect; r.y = v; c.rect = r; }, 0, 1);
            Add<Camera, float>("m_NormalizedViewPortRect.width", "Viewport width", c => c.rect.width, (c, v) => { var r = c.rect; r.width = v; c.rect = r; }, 0, 1);
            Add<Camera, float>("m_NormalizedViewPortRect.height", "Viewport height", c => c.rect.height, (c, v) => { var r = c.rect; r.height = v; c.rect = r; }, 0, 1);

            Add<Renderer, bool>("m_Enabled", "Drawn", r => r.enabled, (r, v) => r.enabled = v);
            Add<Renderer, ShadowCastingMode>("m_CastShadows", "Cast shadows", r => r.shadowCastingMode, (r, v) => r.shadowCastingMode = v);
            Add<Renderer, bool>("m_ReceiveShadows", "Receive shadows", r => r.receiveShadows, (r, v) => r.receiveShadows = v);
            Add<Renderer, Material[]>("m_Materials", "Materials", r => r.sharedMaterials, (r, v) => r.sharedMaterials = v);
            Add<MeshFilter, Mesh>("m_Mesh", "Mesh", f => f.sharedMesh, (f, v) => f.sharedMesh = v);

            Add<Collider, bool>("m_Enabled", "Enabled", c => c.enabled, (c, v) => c.enabled = v);
            Add<Collider, bool>("m_IsTrigger", "Is trigger", c => c.isTrigger, (c, v) => c.isTrigger = v);
            Add<BoxCollider, Vector3>("m_Center", "Centre", c => c.center, (c, v) => c.center = v);
            Add<BoxCollider, Vector3>("m_Size", "Size", c => c.size, (c, v) => c.size = v);
            Add<SphereCollider, Vector3>("m_Center", "Centre", c => c.center, (c, v) => c.center = v);
            Add<SphereCollider, float>("m_Radius", "Radius", c => c.radius, (c, v) => c.radius = v, 0);
            Add<CapsuleCollider, Vector3>("m_Center", "Centre", c => c.center, (c, v) => c.center = v);
            Add<CapsuleCollider, float>("m_Radius", "Radius", c => c.radius, (c, v) => c.radius = v, 0);
            Add<CapsuleCollider, float>("m_Height", "Height", c => c.height, (c, v) => c.height = v, 0);
            Add<CapsuleCollider, int>("m_Direction", "Direction (0 x, 1 y, 2 z)", c => c.direction, (c, v) => c.direction = v, 0, 2);
            Add<MeshCollider, bool>("m_Convex", "Convex", c => c.convex, (c, v) => c.convex = v);
            Add<TerrainCollider, TerrainData>("m_TerrainData", "Terrain data", c => c.terrainData, (c, v) => c.terrainData = v);

            Add<Terrain, bool>("m_Enabled", "Drawn", t => t.enabled, (t, v) => t.enabled = v);
            Add<Terrain, TerrainData>("m_TerrainData", "Terrain data", t => t.terrainData, (t, v) => t.terrainData = v);
            Add<Terrain, Material>("m_MaterialTemplate", "Material", t => t.materialTemplate, (t, v) => t.materialTemplate = v);
            Add<Terrain, ShadowCastingMode>("m_ShadowCastingMode", "Cast shadows", t => t.shadowCastingMode, (t, v) => t.shadowCastingMode = v);

            Add<Rigidbody, float>("m_Mass", "Mass", r => r.mass, (r, v) => r.mass = v, 0.0001f);
            Add<Rigidbody, float>("m_LinearDamping", "Linear damping", r => r.linearDamping, (r, v) => r.linearDamping = v, 0);
            Add<Rigidbody, float>("m_AngularDamping", "Angular damping", r => r.angularDamping, (r, v) => r.angularDamping = v, 0);
            Add<Rigidbody, bool>("m_UseGravity", "Use gravity", r => r.useGravity, (r, v) => r.useGravity = v);
            Add<Rigidbody, bool>("m_IsKinematic", "Is kinematic", r => r.isKinematic, (r, v) => r.isKinematic = v);

            Add<AudioSource, AudioClip>("m_audioClip", "Clip", a => a.clip, (a, v) => a.clip = v);
            Add<AudioSource, float>("m_Volume", "Volume", a => a.volume, (a, v) => a.volume = v, 0, 1);
            Add<AudioSource, float>("m_Pitch", "Pitch", a => a.pitch, (a, v) => a.pitch = v, -3, 3);
            Add<AudioSource, bool>("Loop", "Loop", a => a.loop, (a, v) => a.loop = v);
            Add<AudioSource, bool>("Mute", "Mute", a => a.mute, (a, v) => a.mute = v);
            Add<AudioSource, bool>("m_PlayOnAwake", "Play on awake", a => a.playOnAwake, (a, v) => a.playOnAwake = v);
            Add<AudioSource, float>("MinDistance", "Min distance", a => a.minDistance, (a, v) => a.minDistance = v, 0);
            Add<AudioSource, float>("MaxDistance", "Max distance", a => a.maxDistance, (a, v) => a.maxDistance = v, 0);
        }

        /// <summary>The editable values of a component type (base types' first: Collider's, then BoxCollider's).</summary>
        public static List<EngineProp> For(Type t)
        {
            if (all.TryGetValue(t, out var r)) return r;
            r = new List<EngineProp>();
            var chain = new List<Type>();
            for (var x = t; x != null && x != typeof(Component); x = x.BaseType) chain.Add(x);
            for (int i = chain.Count - 1; i >= 0; i--) if (own.TryGetValue(chain[i], out var l)) r.AddRange(l);
            return all[t] = r;
        }

        public static EngineProp Find(Type t, string path)
        {
            foreach (var p in For(t)) if (p.Path == path) return p;
            return null;
        }
    }
}
