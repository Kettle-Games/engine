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
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            float x = Mathf.SmoothDamp(current.X, target.X, ref currentVelocity.X, smoothTime, maxSpeed, deltaTime);
            float y = Mathf.SmoothDamp(current.Y, target.Y, ref currentVelocity.Y, smoothTime, maxSpeed, deltaTime);
            float z = Mathf.SmoothDamp(current.Z, target.Z, ref currentVelocity.Z, smoothTime, maxSpeed, deltaTime);
            return new Vector3(x, y, z);
        }
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed = Mathf.Infinity) =>
            SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, Time.deltaTime);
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
