using System.Numerics;

namespace Kettle;

/// <summary>
/// Unity's static helpers on vectors and quaternions, added to System.Numerics' types as C# 14 extension members, so
/// <c>Quaternion.Euler</c>, <c>Quaternion.LookRotation</c>, <c>Vector3.Angle</c> and <c>rotation * vector</c> read
/// as they do in Unity. Only PascalCase names: lowercase ones (<c>Vector3.up</c>, <c>.magnitude</c>) map to .NET's
/// own (<c>Vector3.UnitY</c>, <c>Length()</c>) through the Unity converter. Angles in degrees, as in Unity.
/// </summary>
public static class VectorMath
{
    extension(Quaternion)
    {
        /// <summary>Rotates <paramref name="v"/> by <paramref name="q"/> (Unity's <c>q * v</c>).</summary>
        public static Vector3 operator *(Quaternion q, Vector3 v) => Vector3.Transform(v, q);

        /// <summary>Degrees about Z, then X, then Y (Unity's order).</summary>
        public static Quaternion Euler(float x, float y, float z) => Kettle.Euler.ToQuaternion(new Vector3(x, y, z));
        public static Quaternion Euler(Vector3 degrees) => Kettle.Euler.ToQuaternion(degrees);
        public static Quaternion AngleAxis(float degrees, Vector3 axis) =>
            Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * Mathf.Deg2Rad);

        /// <summary>The rotation that turns +Z to <paramref name="forward"/>, with +Y as near <paramref name="up"/> as it can be.</summary>
        public static Quaternion LookRotation(Vector3 forward, Vector3 up)
        {
            if (forward.LengthSquared() < 1e-12f) return Quaternion.Identity;
            var f = Vector3.Normalize(forward);
            var r = Vector3.Cross(up, f);
            if (r.LengthSquared() < 1e-12f) r = Vector3.Cross(MathF.Abs(f.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX, f);
            r = Vector3.Normalize(r);
            var u = Vector3.Cross(f, r);
            var m = new Matrix4x4(r.X, r.Y, r.Z, 0, u.X, u.Y, u.Z, 0, f.X, f.Y, f.Z, 0, 0, 0, 0, 1);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        }
        public static Quaternion LookRotation(Vector3 forward) => LookRotation(forward, Vector3.UnitY);

        /// <summary>The shortest rotation from one direction to another.</summary>
        public static Quaternion FromToRotation(Vector3 from, Vector3 to)
        {
            var a = Vector3.Normalize(from);
            var b = Vector3.Normalize(to);
            float d = Vector3.Dot(a, b);
            if (d > 0.999999f) return Quaternion.Identity;
            if (d < -0.999999f)
            {
                var axis = Vector3.Cross(Vector3.UnitX, a);
                if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, a);
                return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
            }
            var c = Vector3.Cross(a, b);
            return Quaternion.Normalize(new Quaternion(c.X, c.Y, c.Z, 1 + d));
        }

        /// <summary>The angle between two rotations, in degrees.</summary>
        public static float Angle(Quaternion a, Quaternion b)
        {
            float d = MathF.Min(MathF.Abs(Quaternion.Dot(a, b)), 1f);
            return d > 1f - 1e-6f ? 0f : MathF.Acos(d) * 2f * Mathf.Rad2Deg;
        }

        public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegreesDelta)
        {
            float angle = Angle(from, to);
            return angle == 0f ? to : Quaternion.Slerp(from, to, MathF.Min(1f, maxDegreesDelta / angle));
        }
    }

    extension(Vector3)
    {
        /// <summary>The unsigned angle between two directions, in degrees.</summary>
        public static float Angle(Vector3 from, Vector3 to)
        {
            float denom = MathF.Sqrt(from.LengthSquared() * to.LengthSquared());
            return denom < 1e-15f ? 0f : MathF.Acos(Math.Clamp(Vector3.Dot(from, to) / denom, -1f, 1f)) * Mathf.Rad2Deg;
        }
        /// <summary>The angle in degrees, negative when the turn from <paramref name="from"/> to <paramref name="to"/>
        /// goes clockwise about <paramref name="axis"/>.</summary>
        public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis) =>
            Angle(from, to) * (Vector3.Dot(axis, Vector3.Cross(from, to)) < 0 ? -1f : 1f);
        public static Vector3 Project(Vector3 vector, Vector3 onNormal)
        {
            float sq = onNormal.LengthSquared();
            return sq < 1e-15f ? Vector3.Zero : onNormal * (Vector3.Dot(vector, onNormal) / sq);
        }
        public static Vector3 ProjectOnPlane(Vector3 vector, Vector3 planeNormal) => vector - Project(vector, planeNormal);
        public static Vector3 Scale(Vector3 a, Vector3 b) => a * b;
        /// <summary>Unity's normalize: zero for a vector too short to have a direction (System.Numerics' Normalize
        /// gives NaN there).</summary>
        public static Vector3 NormalizeSafe(Vector3 v) { float l = v.Length(); return l > 1e-5f ? v / l : Vector3.Zero; }
        public static Vector3 ClampMagnitude(Vector3 vector, float maxLength)
        {
            float sq = vector.LengthSquared();
            return sq > maxLength * maxLength ? vector * (maxLength / MathF.Sqrt(sq)) : vector;
        }
        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
        {
            var d = target - current;
            float sq = d.LengthSquared();
            if (sq == 0 || maxDistanceDelta >= 0 && sq <= maxDistanceDelta * maxDistanceDelta) return target;
            return current + d / MathF.Sqrt(sq) * maxDistanceDelta;
        }
        /// <summary>Unity's Lerp clamps t (System.Numerics' Lerp doesn't; the converter adds the clamp).</summary>
        public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) => a + (b - a) * t;
        /// <summary>Turns <paramref name="current"/> toward <paramref name="target"/> by at most
        /// <paramref name="maxRadiansDelta"/> (radians, as Unity's), and moves its length toward the target's by at most
        /// <paramref name="maxMagnitudeDelta"/>.</summary>
        public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadiansDelta, float maxMagnitudeDelta)
        {
            float a = current.Length(), b = target.Length();
            float length = a + Math.Clamp(b - a, -maxMagnitudeDelta, maxMagnitudeDelta);
            if (a < 1e-6f || b < 1e-6f) return MoveTowards(current, target, maxMagnitudeDelta);
            var from = current / a;
            var to = target / b;
            float angle = MathF.Acos(Math.Clamp(Vector3.Dot(from, to), -1f, 1f));
            if (angle <= maxRadiansDelta || angle < 1e-6f) return to * length;
            var axis = Vector3.Cross(from, to);
            if (axis.LengthSquared() < 1e-12f)   // opposite: any axis across
                axis = Vector3.Cross(MathF.Abs(from.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX, from);
            var turned = Vector3.Transform(from, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), maxRadiansDelta));
            return turned * length;
        }
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            float x = Mathf.SmoothDamp(current.X, target.X, ref currentVelocity.X, smoothTime, maxSpeed, deltaTime);
            float y = Mathf.SmoothDamp(current.Y, target.Y, ref currentVelocity.Y, smoothTime, maxSpeed, deltaTime);
            float z = Mathf.SmoothDamp(current.Z, target.Z, ref currentVelocity.Z, smoothTime, maxSpeed, deltaTime);
            return new Vector3(x, y, z);
        }
        /// <summary>Turns <paramref name="a"/> towards <paramref name="b"/> as directions (the angle and the length
        /// move separately), t clamped to 0..1.</summary>
        public static Vector3 Slerp(Vector3 a, Vector3 b, float t) => SlerpUnclamped(a, b, Math.Clamp(t, 0f, 1f));
        public static Vector3 SlerpUnclamped(Vector3 a, Vector3 b, float t)
        {
            float la = a.Length(), lb = b.Length();
            if (la < 1e-6f || lb < 1e-6f) return a + (b - a) * t;
            var na = a / la;
            var nb = b / lb;
            float d = Math.Clamp(Vector3.Dot(na, nb), -1f, 1f);
            float angle = MathF.Acos(d);
            float length = la + (lb - la) * t;
            if (angle < 1e-4f) return Vector3.Normalize(na + (nb - na) * t) * length;
            Vector3 axis;
            if (d < -0.9999f)
            {
                axis = Vector3.Cross(na, MathF.Abs(na.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
                axis = Vector3.Normalize(axis);
            }
            else axis = Vector3.Normalize(Vector3.Cross(na, nb));
            return Vector3.Transform(na, Quaternion.CreateFromAxisAngle(axis, angle * t)) * length;
        }
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed = Mathf.Infinity) =>
            SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, Time.deltaTime);
    }

    // Unity's matrices act on column vectors and System.Numerics' on row vectors: the same transform is stored
    // transposed, and Unity's a * b (b first) is System.Numerics' b * a. The converter swaps the operands of a
    // matrix product, so these keep System.Numerics' layout: TRS is scale, then rotation, then translation.
    extension(Matrix4x4)
    {
        /// <summary>Scale, then rotation, then translation (Unity's Matrix4x4.TRS).</summary>
        public static Matrix4x4 TRS(Vector3 position, Quaternion rotation, Vector3 scale) =>
            Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
        public static Matrix4x4 Translate(Vector3 vector) => Matrix4x4.CreateTranslation(vector);
        public static Matrix4x4 Scale(Vector3 vector) => Matrix4x4.CreateScale(vector);
        public static Matrix4x4 Rotate(Quaternion rotation) => Matrix4x4.CreateFromQuaternion(rotation);
        /// <summary>The inverse, or all zeros if there's none (Unity's <c>m.inverse</c>).</summary>
        public static Matrix4x4 Inverse(Matrix4x4 m) => Matrix4x4.Invert(m, out var inv) ? inv : default;
        /// <summary>Unity's (OpenGL-style) projection: the camera looks down -Z, depth to -1..1; fov in degrees.</summary>
        public static Matrix4x4 Perspective(float fov, float aspect, float zNear, float zFar)
        {
            float f = 1f / MathF.Tan(fov * Mathf.Deg2Rad * 0.5f);
            return new Matrix4x4(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, (zFar + zNear) / (zNear - zFar), -1, 0, 0, 2 * zFar * zNear / (zNear - zFar), 0);
        }
    }

    extension(Matrix4x4 m)
    {
        /// <summary>A point through an affine matrix (no projection).</summary>
        public Vector3 MultiplyPoint3x4(Vector3 point) => Vector3.Transform(point, m);
        /// <summary>A point through any matrix, projection included (divided by w).</summary>
        public Vector3 MultiplyPoint(Vector3 point)
        {
            var v = Vector4.Transform(new Vector4(point, 1), m);
            return MathF.Abs(v.W) > 1e-12f ? new Vector3(v.X, v.Y, v.Z) / v.W : new Vector3(v.X, v.Y, v.Z);
        }
        /// <summary>A direction: rotation and scale, no translation.</summary>
        public Vector3 MultiplyVector(Vector3 vector) => Vector3.TransformNormal(vector, m);
        public Vector3 GetPosition() => m.Translation;
        /// <summary>Unity's column <paramref name="index"/> (0 to 2: the axes, 3: the position), which is
        /// System.Numerics' row of that index.</summary>
        public Vector4 GetColumn(int index) => index switch
        {
            0 => new(m.M11, m.M12, m.M13, m.M14),
            1 => new(m.M21, m.M22, m.M23, m.M24),
            2 => new(m.M31, m.M32, m.M33, m.M34),
            3 => new(m.M41, m.M42, m.M43, m.M44),
            _ => throw new IndexOutOfRangeException("Matrix4x4 column " + index),
        };
        /// <summary>Unity's <c>m[index]</c>: its elements column by column, which is System.Numerics' row by row.</summary>
        public float Element(int index) => (uint)index < 16 ? m[index >> 2, index & 3] : throw new IndexOutOfRangeException("Matrix4x4 element " + index);
    }

    extension(ref Matrix4x4 m)
    {
        /// <summary>Sets Unity's column <paramref name="index"/> (System.Numerics' row).</summary>
        public void SetColumn(int index, Vector4 column)
        {
            switch (index)
            {
                case 0: m.M11 = column.X; m.M12 = column.Y; m.M13 = column.Z; m.M14 = column.W; break;
                case 1: m.M21 = column.X; m.M22 = column.Y; m.M23 = column.Z; m.M24 = column.W; break;
                case 2: m.M31 = column.X; m.M32 = column.Y; m.M33 = column.Z; m.M34 = column.W; break;
                case 3: m.M41 = column.X; m.M42 = column.Y; m.M43 = column.Z; m.M44 = column.W; break;
                default: throw new IndexOutOfRangeException("Matrix4x4 column " + index);
            }
        }
        /// <summary>A Vector3 column gets w = 0, as Unity's conversion gives.</summary>
        public void SetColumn(int index, Vector3 column) => m.SetColumn(index, new Vector4(column, 0));
    }

    extension(Vector2)
    {
        public static float Angle(Vector2 from, Vector2 to)
        {
            float denom = MathF.Sqrt(from.LengthSquared() * to.LengthSquared());
            return denom < 1e-15f ? 0f : MathF.Acos(Math.Clamp(Vector2.Dot(from, to) / denom, -1f, 1f)) * Mathf.Rad2Deg;
        }
        /// <summary>Positive when the turn is counter-clockwise.</summary>
        public static float SignedAngle(Vector2 from, Vector2 to) => Angle(from, to) * (from.X * to.Y - from.Y * to.X < 0 ? -1f : 1f);
        public static Vector2 Scale(Vector2 a, Vector2 b) => a * b;
        public static Vector2 NormalizeSafe(Vector2 v) { float l = v.Length(); return l > 1e-5f ? v / l : Vector2.Zero; }
        public static Vector2 ClampMagnitude(Vector2 vector, float maxLength)
        {
            float sq = vector.LengthSquared();
            return sq > maxLength * maxLength ? vector * (maxLength / MathF.Sqrt(sq)) : vector;
        }
        public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDistanceDelta)
        {
            var d = target - current;
            float sq = d.LengthSquared();
            if (sq == 0 || maxDistanceDelta >= 0 && sq <= maxDistanceDelta * maxDistanceDelta) return target;
            return current + d / MathF.Sqrt(sq) * maxDistanceDelta;
        }
        public static Vector2 LerpUnclamped(Vector2 a, Vector2 b, float t) => a + (b - a) * t;
        public static Vector2 Perpendicular(Vector2 direction) => new(-direction.Y, direction.X);
    }
}
