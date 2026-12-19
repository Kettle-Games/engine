using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Animation
{
    /// <summary>
    /// A bone hierarchy: names, parent indices, the rest (bind) pose and the inverse bind matrices that take a
    /// mesh vertex from model space into each bone's space.
    /// </summary>
    public sealed class Skeleton
    {
        /// <summary>Bone names, one per bone.</summary>
        public string[] Names;
        /// <summary>Parent bone index per bone; -1 for a root. A parent always comes before its children.</summary>
        public int[] Parents;
        /// <summary>The rest pose as local transforms.</summary>
        public BoneTransform[] Bind;
        /// <summary>Per bone, the inverse of its model matrix in the bind pose (what glTF calls inverseBindMatrices).</summary>
        public Matrix4x4[] InverseBind;
        /// <summary>Number of bones.</summary>
        public int Count;

        readonly Dictionary<string, int> _byName;

        /// <summary>
        /// Builds a skeleton. Bones are kept in the given order; it throws if any parent index does not come before
        /// its child. Pass <paramref name="inverseBind"/> null to compute it from <paramref name="bind"/>.
        /// </summary>
        public Skeleton(string[] names, int[] parents, BoneTransform[] bind, Matrix4x4[] inverseBind)
        {
            if (names == null || parents == null || bind == null) throw new ArgumentNullException(names == null ? nameof(names) : parents == null ? nameof(parents) : nameof(bind));
            int n = names.Length;
            if (parents.Length != n || bind.Length != n || (inverseBind != null && inverseBind.Length != n))
                throw new ArgumentException("Skeleton arrays must all have one entry per bone.");
            for (int i = 0; i < n; i++)
                if (parents[i] < -1 || parents[i] >= i)
                    throw new ArgumentException($"Bone {i} ('{names[i]}') has parent {parents[i]}; parents must come before their children.");

            Names = names; Parents = parents; Bind = bind; Count = n;
            _byName = new Dictionary<string, int>(n, StringComparer.Ordinal);
            for (int i = 0; i < n; i++) if (names[i] != null) _byName.TryAdd(names[i], i);

            if (inverseBind == null)
            {
                inverseBind = new Matrix4x4[n];
                var model = new Matrix4x4[n];
                for (int i = 0; i < n; i++)
                {
                    Matrix4x4 local = bind[i].ToMatrix();
                    model[i] = parents[i] < 0 ? local : local * model[parents[i]];
                    Matrix4x4.Invert(model[i], out inverseBind[i]);
                }
            }
            InverseBind = inverseBind;
        }

        /// <summary>The index of the bone with this exact name, or -1.</summary>
        public int Find(string name) => name != null && _byName.TryGetValue(name, out int i) ? i : -1;
    }
}
