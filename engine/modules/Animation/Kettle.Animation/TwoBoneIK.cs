using System;
using System.Numerics;

namespace Kettle.Animation
{
    /// <summary>
    /// Analytic two-bone IK (arm or leg): turns the upper and middle bones so the end bone reaches a target,
    /// bending the middle joint toward a pole point.
    /// </summary>
    public static class TwoBoneIK
    {
        /// <summary>
        /// Solves one limb in place. <paramref name="model"/> must hold the model matrices of <paramref name="pose"/>
        /// (from <see cref="Pose.ToModel"/>); <paramref name="target"/> and <paramref name="pole"/> are in that same
        /// model space. Only the local rotations of <paramref name="upper"/> and <paramref name="mid"/> change; a
        /// target out of reach leaves the limb straight, pointing at it. <paramref name="weight"/> blends from the
        /// incoming pose (0) to the solved one (1). Afterwards <paramref name="model"/> is recomputed for
        /// <paramref name="upper"/> and every bone after it.
        /// </summary>
        public static void Solve(Skeleton s, Pose pose, Matrix4x4[] model, int upper, int mid, int end, Vector3 target, Vector3 pole, float weight)
        {
            if (weight <= 0f) return;
            if (weight > 1f) weight = 1f;
            Vector3 a = model[upper].Translation, b = model[mid].Translation, c = model[end].Translation;
            float l1 = Vector3.Distance(a, b), l2 = Vector3.Distance(b, c);
            Vector3 toTarget = target - a;
            float dist = toTarget.Length();
            if (l1 < 1e-6f || l2 < 1e-6f || dist < 1e-6f) return;
            Vector3 dir = toTarget / dist;

            // Where the joints should go: end on the line to the target (clamped to reach), middle bent toward the pole.
            float d = MathF.Min(dist, l1 + l2);
            float cosA = Math.Clamp((l1 * l1 + d * d - l2 * l2) / (2f * l1 * d), -1f, 1f);
            float sinA = MathF.Sqrt(MathF.Max(0f, 1f - cosA * cosA));
            Vector3 bend = Perpendicular(pole - a, dir);
            if (bend.LengthSquared() < 1e-12f) bend = Perpendicular(b - a, dir);
            if (bend.LengthSquared() < 1e-12f) bend = Perpendicular(MathF.Abs(dir.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ, dir);
            bend = Vector3.Normalize(bend);
            Vector3 newB = a + l1 * (dir * cosA + bend * sinA);
            Vector3 newC = a + dir * d;

            // World-space turns: q1 swings the upper bone, q2 then swings the lower one.
            Quaternion q1 = FromTo(b - a, newB - a);
            Vector3 c1 = a + Vector3.Transform(c - a, q1);
            Quaternion q2 = FromTo(c1 - newB, newC - newB);

            int pu = s.Parents[upper], pm = s.Parents[mid];
            Quaternion upperParent = pu >= 0 ? WorldRotation(s, pose, pu) : Quaternion.Identity;
            Quaternion upperWorld = upperParent * pose.Local[upper].R;
            Quaternion midParent = WorldRotation(s, pose, pm);
            Quaternion midWorld = midParent * pose.Local[mid].R;

            // world = parentWorld * local, so local = inverse(parentWorld) * world. Mid's parent turns with q1.
            Quaternion upperLocal = Quaternion.Normalize(Quaternion.Conjugate(upperParent) * (q1 * upperWorld));
            Quaternion midLocal = Quaternion.Normalize(Quaternion.Conjugate(q1 * midParent) * (q2 * q1 * midWorld));

            ref BoneTransform bu = ref pose.Local[upper];
            ref BoneTransform bm = ref pose.Local[mid];
            bu.R = weight >= 1f ? upperLocal : Quaternion.Normalize(Quaternion.Slerp(bu.R, upperLocal, weight));
            bm.R = weight >= 1f ? midLocal : Quaternion.Normalize(Quaternion.Slerp(bm.R, midLocal, weight));

            // Parents come before children, so everything below `upper` has a larger index.
            var parents = s.Parents;
            for (int i = upper; i < s.Count; i++)
            {
                Matrix4x4 local = pose.Local[i].ToMatrix();
                int p = parents[i];
                model[i] = p < 0 ? local : local * model[p];
            }
        }

        static Vector3 Perpendicular(Vector3 v, Vector3 unitDir) => v - unitDir * Vector3.Dot(v, unitDir);

        /// <summary>A bone's model-space rotation, chained from the pose's local rotations.</summary>
        static Quaternion WorldRotation(Skeleton s, Pose pose, int bone)
        {
            Quaternion q = Quaternion.Identity;
            for (int j = bone; j >= 0; j = s.Parents[j]) q = pose.Local[j].R * q;
            return q;
        }

        /// <summary>The smallest rotation turning direction <paramref name="from"/> onto <paramref name="to"/>.</summary>
        static Quaternion FromTo(Vector3 from, Vector3 to)
        {
            float lf = from.Length(), lt = to.Length();
            if (lf < 1e-9f || lt < 1e-9f) return Quaternion.Identity;
            from /= lf; to /= lt;
            float dot = Vector3.Dot(from, to);
            if (dot >= 1f - 1e-7f) return Quaternion.Identity;
            if (dot <= -1f + 1e-7f)
            {
                Vector3 axis = Vector3.Cross(Vector3.UnitX, from);
                if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, from);
                return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
            }
            Vector3 c = Vector3.Cross(from, to);
            return Quaternion.Normalize(new Quaternion(c.X, c.Y, c.Z, 1f + dot));
        }
    }
}
