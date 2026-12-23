using System;
using System.Numerics;
using System.Runtime.InteropServices;
using JoltPhysicsSharp;

namespace Kettle.Physics
{
    /// <summary>Decides, per raw hit, whether a query keeps it (layer mask, ignored colliders...). Called from inside the query.</summary>
    public interface IHitFilter
    {
        bool Accept(object owner, uint subShapeId);
    }

    /// <summary>One raw query hit, in world space.</summary>
    public struct Hit
    {
        public BodyID Body;
        public object Owner;
        public uint SubShape;
        public float Fraction;       // ray / cast: 0..1 along the displacement
        public Vector3 Point;        // ray: on the surface; cast/collide: contact point on the hit shape
        public Vector3 Normal;       // surface normal of the hit shape, pointing out of it
        public float Depth;          // collide: penetration depth (negative = separation)
        public Vector3 Axis;         // collide/cast: penetration axis (direction to move the hit shape out)
    }

    public enum Collect { All, Closest, Any }

    /// <summary>Allocation-free narrow-phase queries (unmanaged callbacks into a reusable buffer).</summary>
    public sealed unsafe partial class PhysicsWorld
    {
        sealed class QueryLayerFilter : ObjectLayerFilter
        {
            public bool HitTriggers, All;
            protected override bool ShouldCollide(ObjectLayer layer)
            {
                if (All) return true;
                uint l = layer.Value;
                if (Layers.IsNoCollide(l)) return false;
                return HitTriggers || !Layers.IsTrigger(l);
            }
        }

        readonly QueryLayerFilter layerFilter = new QueryLayerFilter();
        public Hit[] Hits = new Hit[64];
        public int HitCount;

        // current query state (queries are main-thread only, never nested)
        static PhysicsWorld cur;
        static IHitFilter curFilter;
        static Collect curMode;
        static float curBest;
        const float RayEarlyOutAll = 1.0f + 1e-6f;

        /// <summary>Casts: drop hits that start overlapping (the single-hit SphereCast/BoxCast/CapsuleCast).</summary>
        static bool curSkipInitial;

        /// <summary>Drops what the last query found: its bodies' objects may be of a scene, or of scripts, that are gone.</summary>
        internal void ForgetHits()
        {
            Array.Clear(Hits);
            HitCount = 0;
            if (cur == this) { cur = null; curFilter = null; }
        }

        void Begin(IHitFilter filter, Collect mode, bool hitTriggers, bool allLayers = false)
        {
            cur = this; curFilter = filter; curMode = mode; curBest = float.MaxValue;
            layerFilter.HitTriggers = hitTriggers;
            layerFilter.All = allLayers;
            curSkipInitial = false;
            HitCount = 0;
        }

        static bool Keep(BodyID body, uint sub, out object owner)
        {
            owner = cur.owners[body.Index];
            if (owner == null) return false;
            return curFilter == null || curFilter.Accept(owner, sub);
        }

        ref Hit Add()
        {
            if (HitCount == Hits.Length) Array.Resize(ref Hits, Hits.Length * 2);
            return ref Hits[HitCount++];
        }

        // ---- rays ----
        static readonly RayCastSettings raySettings = new RayCastSettings
        {
            BackFaceModeTriangles = BackFaceMode.IgnoreBackFaces,
            BackFaceModeConvex = BackFaceMode.IgnoreBackFaces,
            TreatConvexAsSolid = false,                            // a ray starting inside a collider doesn't hit it
        };

        /// <summary>Ray from origin along displacement (direction × length). Hits are in Hits[0..HitCount).</summary>
        public int CastRay(Vector3 origin, Vector3 displacement, Collect mode, bool hitTriggers, IHitFilter filter, bool backFaces = false, bool allLayers = false)
        {
            Begin(filter, mode, hitTriggers, allLayers);
            var ray = new JoltPhysicsSharp.Ray(in origin, in displacement);
            var settings = raySettings;
            if (backFaces) settings.BackFaceModeTriangles = BackFaceMode.CollideWithBackFaces;
            System.NarrowPhaseQueryNoLock.CastRay(in ray, settings, &OnRay, IntPtr.Zero, null, layerFilter, null, null);
            for (int i = 0; i < HitCount; i++)
            {
                ref var h = ref Hits[i];
                h.Point = origin + displacement * h.Fraction;
                h.Normal = SurfaceNormal(h.Body, h.SubShape, h.Point, -displacement);
            }
            return HitCount;
        }

        [UnmanagedCallersOnly]
        static float OnRay(IntPtr ud, RayCastResult* r)
        {
            try
            {
                float f = r->Fraction;
                if (f > 1f || !Keep(r->BodyID, r->subShapeID2, out var owner)) return curMode == Collect.Closest && curBest < float.MaxValue ? curBest : RayEarlyOutAll;
                if (curMode == Collect.Closest)
                {
                    if (f >= curBest) return curBest;
                    curBest = f;
                    cur.HitCount = 0;
                }
                ref var h = ref cur.Add();
                h = default;
                h.Body = r->BodyID; h.Owner = owner; h.SubShape = r->subShapeID2; h.Fraction = f;
                return curMode == Collect.All ? RayEarlyOutAll : curMode == Collect.Any ? -1f : f;
            }
            catch { return RayEarlyOutAll; }
        }

        /// <summary>World-space surface normal of a body's shape at a point (falls back to `fallback` normalized).</summary>
        public Vector3 SurfaceNormal(BodyID body, uint subShape, Vector3 point, Vector3 fallback)
        {
            var shape = shapes[body.Index];
            var bi = Bodies;
            if (shape == null) return Vector3.Normalize(fallback);
            var com = bi.GetCenterOfMassPosition(in body);
            var rot = bi.GetRotation(in body);
            var ts = new TransformedShape(in com, in rot, shape, in body);
            var sid = new SubShapeID(subShape);
            ts.GetWorldSpaceSurfaceNormal(in sid, in point, out var n);
            float len = n.Length();
            return len > 1e-6f ? n / len : Vector3.Normalize(fallback);
        }

        // ---- shape casts (sweeps) ----
        static readonly ShapeCastSettings castSettings = MakeCastSettings();
        static ShapeCastSettings MakeCastSettings()
        {
            var s = new ShapeCastSettings();
            s.BackFaceModeTriangles = BackFaceMode.IgnoreBackFaces;
            s.BackFaceModeConvex = BackFaceMode.IgnoreBackFaces;
            s.UseShrunkenShapeAndConvexRadius = false;
            s.ReturnDeepestPoint = false;
            return s;
        }

        /// <summary>Sweeps `shape` (centre of mass at `start`) along `displacement`. Hits with Fraction 0 started overlapping.</summary>
        public int CastShape(Shape shape, Matrix4x4 start, Vector3 displacement, Collect mode, bool hitTriggers, IHitFilter filter, bool skipInitialOverlaps = false)
        {
            Begin(filter, mode, hitTriggers);
            curSkipInitial = skipInitialOverlaps;
            var baseOffset = Vector3.Zero;
            System.NarrowPhaseQueryNoLock.CastShape(shape, in start, in displacement, castSettings, in baseOffset, &OnCast, IntPtr.Zero, null, layerFilter, null, null);
            for (int i = 0; i < HitCount; i++)
            {
                ref var h = ref Hits[i];
                float len = h.Axis.Length();
                h.Normal = len > 1e-9f ? -h.Axis / len : -Vector3.Normalize(displacement);
            }
            return HitCount;
        }

        [UnmanagedCallersOnly]
        static float OnCast(IntPtr ud, ShapeCastResult* r)
        {
            try
            {
                float f = r->Fraction;
                if (f > 1f || (curSkipInitial && f <= 0f) || !Keep(r->BodyID2, r->SubShapeID2.Value, out var owner)) return curMode == Collect.Closest && curBest < float.MaxValue ? curBest : RayEarlyOutAll;
                if (curMode == Collect.Closest)
                {
                    if (f >= curBest) return curBest;
                    curBest = f;
                    cur.HitCount = 0;
                }
                ref var h = ref cur.Add();
                h = default;
                h.Body = r->BodyID2; h.Owner = owner; h.SubShape = r->SubShapeID2.Value; h.Fraction = f;
                h.Point = r->ContactPointOn2; h.Axis = r->PenetrationAxis; h.Depth = r->PenetrationDepth;
                return curMode == Collect.All ? RayEarlyOutAll : curMode == Collect.Any ? -1f : f;
            }
            catch { return RayEarlyOutAll; }
        }

        // ---- collide (overlap / penetration / closest point) ----
        /// <summary>
        /// Collides `shape` (scaled by `scale`, centre of mass at `transform`) with the world. Every contact is
        /// kept (Closest keeps the deepest). maxSeparation &gt; 0 also reports shapes within that distance
        /// (Depth negative), which gives closest points.
        /// </summary>
        public int CollideShape(Shape shape, Vector3 scale, Matrix4x4 transform, Collect mode, bool hitTriggers, IHitFilter filter, float maxSeparation = 0f, bool allLayers = false)
        {
            Begin(filter, mode, hitTriggers, allLayers);
            var settings = new CollideShapeSettings();
            settings.BackFaceMode = BackFaceMode.IgnoreBackFaces;
            settings.ActiveEdgeMode = ActiveEdgeMode.CollideWithAll;
            settings.MaxSeparationDistance = maxSeparation;
            var baseOffset = Vector3.Zero;
            System.NarrowPhaseQueryNoLock.CollideShape(shape, in scale, in transform, in settings, in baseOffset, &OnCollide, IntPtr.Zero, null, layerFilter, null, null);
            for (int i = 0; i < HitCount; i++)
            {
                ref var h = ref Hits[i];
                float len = h.Axis.Length();
                h.Normal = len > 1e-9f ? -h.Axis / len : Vector3.UnitY;
            }
            return HitCount;
        }

        [UnmanagedCallersOnly]
        static float OnCollide(IntPtr ud, CollideShapeResult* r)
        {
            try
            {
                if (!Keep(r->BodyID2, r->SubShapeID2.Value, out var owner)) return float.MaxValue;
                float key = -r->PenetrationDepth;   // collide collectors early-out on -depth
                if (curMode == Collect.Closest)
                {
                    if (key >= curBest) return float.MaxValue;
                    curBest = key;
                    cur.HitCount = 0;
                }
                ref var h = ref cur.Add();
                h = default;
                h.Body = r->BodyID2; h.Owner = owner; h.SubShape = r->SubShapeID2.Value;
                h.Point = r->ContactPointOn2; h.Axis = r->PenetrationAxis; h.Depth = r->PenetrationDepth;
                return curMode == Collect.Any ? -float.MaxValue : float.MaxValue;
            }
            catch { return float.MaxValue; }
        }
    }
}
