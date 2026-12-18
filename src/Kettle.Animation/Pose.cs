using System;
using System.Numerics;

namespace Kettle.Animation
{
    /// <summary>
    /// A set of local bone transforms for one skeleton, plus helpers to blend poses and turn them into model and
    /// skinning matrices. Matrices follow System.Numerics row-vector order: model = local * parentModel.
    /// </summary>
    public sealed class Pose
    {
        /// <summary>Local transform per bone.</summary>
        public BoneTransform[] Local;

        public Pose(int count)
        {
            Local = new BoneTransform[count];
            for (int i = 0; i < count; i++) Local[i] = BoneTransform.Identity;
        }

        /// <summary>Resets every bone to the skeleton's rest pose.</summary>
        public void SetBind(Skeleton s) => Array.Copy(s.Bind, Local, Math.Min(s.Count, Local.Length));

        /// <summary>Copies another pose's bones into this one.</summary>
        public void CopyFrom(Pose o) => Array.Copy(o.Local, Local, Math.Min(o.Local.Length, Local.Length));

        /// <summary>
        /// Blends <paramref name="a"/> towards <paramref name="b"/> by <paramref name="w"/> (0 = a, 1 = b) into
        /// <paramref name="into"/>, which may be a or b.
        /// </summary>
        public static void Blend(Pose a, Pose b, float w, Pose into)
        {
            var la = a.Local; var lb = b.Local; var lo = into.Local;
            int n = Math.Min(Math.Min(la.Length, lb.Length), lo.Length);
            if (w <= 0f) { if (into != a) Array.Copy(la, lo, n); return; }
            if (w >= 1f) { if (into != b) Array.Copy(lb, lo, n); return; }
            for (int i = 0; i < n; i++) lo[i] = BoneTransform.Lerp(la[i], lb[i], w);
        }

        /// <summary>Fills <paramref name="model"/> with each bone's model-space matrix (local * parent model).</summary>
        public void ToModel(Skeleton s, Matrix4x4[] model)
        {
            var parents = s.Parents;
            for (int i = 0; i < s.Count; i++)
            {
                Matrix4x4 local = Local[i].ToMatrix();
                int p = parents[i];
                model[i] = p < 0 ? local : local * model[p];
            }
        }

        /// <summary>
        /// Fills <paramref name="model"/> (as <see cref="ToModel"/>) and then <paramref name="skin"/> with the
        /// skinning matrices, <c>skin[i] = InverseBind[i] * model[i]</c>. The bind pose gives identity matrices.
        /// </summary>
        public void ToSkin(Skeleton s, Matrix4x4[] model, Matrix4x4[] skin)
        {
            ToModel(s, model);
            SkinFromModel(s, model, skin);
        }

        /// <summary>Skinning matrices from model matrices you already have (for example after IK).</summary>
        public static void SkinFromModel(Skeleton s, Matrix4x4[] model, Matrix4x4[] skin)
        {
            var inv = s.InverseBind;
            for (int i = 0; i < s.Count; i++) skin[i] = inv[i] * model[i];
        }
    }
}
