using System.Numerics;

namespace Kettle.Animation
{
    /// <summary>
    /// One bone's local transform: translation, rotation and scale relative to its parent bone.
    /// </summary>
    public struct BoneTransform
    {
        public Vector3 T;
        public Quaternion R;
        public Vector3 S;

        /// <summary>No translation, no rotation, scale one.</summary>
        public static readonly BoneTransform Identity = new BoneTransform(Vector3.Zero, Quaternion.Identity, Vector3.One);

        public BoneTransform(Vector3 t, Quaternion r, Vector3 s) { T = t; R = r; S = s; }

        /// <summary>
        /// The transform as a matrix in System.Numerics row-vector order: scale, then rotate, then translate
        /// (<c>v * ToMatrix()</c>).
        /// </summary>
        public Matrix4x4 ToMatrix()
        {
            Matrix4x4 m = Matrix4x4.CreateFromQuaternion(R);
            m.M11 *= S.X; m.M12 *= S.X; m.M13 *= S.X;
            m.M21 *= S.Y; m.M22 *= S.Y; m.M23 *= S.Y;
            m.M31 *= S.Z; m.M32 *= S.Z; m.M33 *= S.Z;
            m.M41 = T.X; m.M42 = T.Y; m.M43 = T.Z;
            return m;
        }

        /// <summary>
        /// Blends two transforms: translation and scale linearly, rotation by slerp along the shortest path.
        /// <paramref name="w"/> 0 gives <paramref name="a"/>, 1 gives <paramref name="b"/>.
        /// </summary>
        public static BoneTransform Lerp(in BoneTransform a, in BoneTransform b, float w)
        {
            BoneTransform r;
            r.T = Vector3.Lerp(a.T, b.T, w);
            r.R = Quaternion.Slerp(a.R, b.R, w); // System.Numerics flips to the shortest arc
            r.S = Vector3.Lerp(a.S, b.S, w);
            return r;
        }

        public override string ToString() => $"T{T} R{R} S{S}";
    }
}
