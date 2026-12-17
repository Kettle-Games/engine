using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;

namespace UnityEngine
{
    [Serializable]
    public struct LOD
    {
        public float screenRelativeTransitionHeight;
        public float fadeTransitionWidth;
        public Renderer[] renderers;
        public LOD(float screenRelativeTransitionHeight, Renderer[] renderers) { this.screenRelativeTransitionHeight = screenRelativeTransitionHeight; this.renderers = renderers; fadeTransitionWidth = 0f; }
    }

    /// <summary>Level-of-detail switching. Registers in RenderWorld.LODGroups; the renderer calls <see cref="SelectLOD"/> per camera
    /// and draws only the chosen level's renderers (renderers in other levels of the group are skipped).</summary>
    public class LODGroup : Component
    {
        LOD[] lods = new LOD[0];
        int forced = -1;
        public int version;
        public Vector3 localReferencePoint { get; set; }
        public float size { get; set; } = 1f;
        public int lodCount => lods.Length;
        public LODFadeMode fadeMode { get; set; }
        public bool animateCrossFading { get; set; }
        public bool enabled { get; set; } = true;
        public static float crossFadeAnimationDuration { get; set; } = 0.5f;
        /// <summary>The LOD each renderer belongs to (the renderer reads this to skip renderers of unselected levels).</summary>
        public readonly Dictionary<Renderer, int> RendererLevels = new Dictionary<Renderer, int>();
        public int ForcedLOD => forced;

        public LOD[] GetLODs() => (LOD[])lods.Clone();
        public void SetLODs(LOD[] value)
        {
            lods = value != null ? (LOD[])value.Clone() : new LOD[0];
            RendererLevels.Clear();
            for (int i = 0; i < lods.Length; i++)
                if (lods[i].renderers != null)
                    foreach (var r in lods[i].renderers) if (r != null && !RendererLevels.ContainsKey(r)) RendererLevels[r] = i;
            version++;
        }
        public void RecalculateBounds()
        {
            bool any = false; Bounds b = default;
            foreach (var l in lods) if (l.renderers != null) foreach (var r in l.renderers)
            {
                if (r == null) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            if (!any) return;
            localReferencePoint = transform.InverseTransformPoint(b.center);
            var s = transform.lossyScale; float sc = Math.Max(Math.Abs(s.x), Math.Max(Math.Abs(s.y), Math.Abs(s.z)));
            size = Math.Max(b.size.x, Math.Max(b.size.y, b.size.z)) / Math.Max(sc, 1e-6f);
            version++;
        }
        public void ForceLOD(int index) { forced = index; version++; }

        /// <summary>Picks the level for a perspective camera at `cameraPosition` with vertical FOV `fieldOfViewDeg` (or an
        /// orthographic one with `orthoSize` &gt; 0). Returns -1 when culled (smaller than the last level's threshold).</summary>
        public int SelectLOD(Vector3 cameraPosition, float fieldOfViewDeg, float orthoSize = 0f)
        {
            if (forced >= 0) return Math.Min(forced, lods.Length - 1);
            if (lods.Length == 0) return -1;
            var t = transform;
            var s = t.lossyScale;
            float worldSize = size * Math.Max(Math.Abs(s.x), Math.Max(Math.Abs(s.y), Math.Abs(s.z)));
            float rel;
            if (orthoSize > 0f) rel = worldSize / (2f * orthoSize);
            else
            {
                float dist = (t.TransformPoint(localReferencePoint) - cameraPosition).magnitude;
                float half = Mathf.Tan(0.5f * fieldOfViewDeg * Mathf.Deg2Rad);
                rel = worldSize / Math.Max(2f * dist * half, 1e-6f);
            }
            rel *= QualitySettings.lodBias;
            for (int i = 0; i < lods.Length; i++)
                if (rel >= lods[i].screenRelativeTransitionHeight) return Math.Max(i, Math.Min(QualitySettings.maximumLODLevel, lods.Length - 1));
            return -1;
        }

        internal override void OnEngineEnable() { if (!RenderWorld.LODGroups.Contains(this)) RenderWorld.LODGroups.Add(this); }
        internal override void OnEngineDisable() { RenderWorld.LODGroups.Remove(this); }
        internal override void CopyTo(Component target, Cloner.Map map)
        {
            var g = (LODGroup)target;
            g.size = size; g.localReferencePoint = localReferencePoint; g.fadeMode = fadeMode; g.animateCrossFading = animateCrossFading; g.enabled = enabled;
            var copy = new LOD[lods.Length];
            for (int i = 0; i < lods.Length; i++)
            {
                copy[i] = lods[i];
                if (lods[i].renderers == null) continue;
                var rs = new Renderer[lods[i].renderers.Length];
                for (int j = 0; j < rs.Length; j++)
                {
                    var r = lods[i].renderers[j];
                    rs[j] = r != null && map != null && map.TryGetValue(r, out var m) ? (Renderer)m : r;
                }
                copy[i].renderers = rs;
            }
            g.SetLODs(copy);
        }
    }
}

namespace Kettle.Compat
{
    using UnityEngine;

    /// <summary>Graphics subsystems that tick with the player loop (particles, trails, temporary pools). The lead calls
    /// <see cref="Init"/> once at startup.</summary>
    public static class GraphicsSystems
    {
        static bool initialized;
        internal static readonly List<TrailRenderer> Trails = new List<TrailRenderer>();

        public static void Init()
        {
            if (initialized) return;
            initialized = true;
            PlayerLoop.PreLateUpdate += Tick;
            PlayerLoop.EndOfFrame += EndOfFrame;
        }

        /// <summary>Steps every live particle system and records trails (Unity updates particles around LateUpdate).</summary>
        public static void Tick()
        {
            var list = RenderWorld.ParticleSystems;
            float dt = Time.deltaTime, udt = Time.unscaledDeltaTime;
            for (int i = 0; i < list.Count; i++)
            {
                var ps = list[i];
                if (ps == null) continue;
                try { ps.Step(ps.mainData.useUnscaledTime ? udt : dt); }
                catch (Exception e) { Log.Exception(e, "ParticleSystem.Step"); }
            }
            for (int i = 0; i < Trails.Count; i++)
            {
                try { Trails[i].Tick(); } catch (Exception e) { Log.Exception(e, "TrailRenderer"); }
            }
        }

        static void EndOfFrame()
        {
            Graphics.SnapshotPool.Recycle();
            RenderTexture.CollectTemporaries(15);
        }
    }
}
