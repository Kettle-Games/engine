using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// A set of placed props (trees, rocks, grass clumps…) that the terrain tools can work on: the scatter brush adds and
    /// hides instances, and sculpting moves the ones on the ground with it. Instances are addressed by index; hiding
    /// sets the scale to 0, so indices stay valid while a stroke replays. Positions are world space.
    /// A project supplies its sets through <see cref="ScatterSets.Providers"/> (a plugin, or the engine's own kinds).
    /// </summary>
    public interface IScatterSet
    {
        /// <summary>False once the object behind the set is gone.</summary>
        bool Alive { get; }
        /// <summary>The names of what the set can place, by kind index.</summary>
        IReadOnlyList<string> Kinds { get; }
        int Count { get; }
        int KindOf(int index);
        Vector3 PositionOf(int index);
        void SetPosition(int index, Vector3 world);
        float ScaleOf(int index);
        void SetScale(int index, float scale);
        void Add(int kind, Vector3 world, Quaternion rotation, float scale);
        /// <summary>Removes the instances from <paramref name="count"/> on.</summary>
        void Truncate(int count);
        /// <summary>Called at most once a frame after changes, to redraw (rebuild batches, colliders...).</summary>
        void Apply();
    }

    public static class ScatterSets
    {
        /// <summary>Each returns the scatter sets in the loaded scenes. Asked when the terrain tools start and when a
        /// world is regenerated.</summary>
        public static readonly List<Func<IEnumerable<IScatterSet>>> Providers = new List<Func<IEnumerable<IScatterSet>>>();

        public static List<IScatterSet> Find()
        {
            var list = new List<IScatterSet>();
            foreach (var p in Providers)
            {
                try { foreach (var s in p()) if (s != null && s.Alive) list.Add(s); }
                catch (Exception e) { Log.Exception(e, "scatter sets"); }
            }
            return list;
        }
    }
}
