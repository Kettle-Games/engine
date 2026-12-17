using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    [Serializable]
    public struct Vector3 : IEquatable<Vector3>, IFormattable
    {
        public const float kEpsilon = 0.00001F;
        public const float kEpsilonNormalSqrt = 1e-15F;

        public float x;
        public float y;
        public float z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public Vector3(float x, float y) { this.x = x; this.y = y; z = 0F; }

        public float this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get { switch (index) { case 0: return x; case 1: return y; case 2: return z; default: throw new IndexOutOfRangeException("Invalid Vector3 index!"); } }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set { switch (index) { case 0: x = value; break; case 1: y = value; break; case 2: z = value; break; default: throw new IndexOutOfRangeException("Invalid Vector3 index!"); } }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public void Set(float newX, float newY, float newZ) { x = newX; y = newY; z = newZ; }

        public static Vector3 Slerp(Vector3 a, Vector3 b, float t) => SlerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Vector3 SlerpUnclamped(Vector3 a, Vector3 b, float t)
        {
            float la = a.magnitude, lb = b.magnitude;
            if (la < kEpsilon || lb < kEpsilon) return LerpUnclamped(a, b, t);
            Vector3 na = a / la, nb = b / lb;
            float dot = Mathf.Clamp(Dot(na, nb), -1f, 1f);
            float mag = la + (lb - la) * t;
            if (dot > 0.99999f) return LerpUnclamped(na, nb, t).normalized * mag;
            Vector3 dir;
            if (dot < -0.99999f)
            {
                Vector3 axis = OrthoAxis(na);
                float ang = MathF.PI * t;
                dir = na * MathF.Cos(ang) + Cross(axis, na) * MathF.Sin(ang);
            }
            else
            {
                float theta = MathF.Acos(dot);
                float s = MathF.Sin(theta);
                dir = na * (MathF.Sin((1f - t) * theta) / s) + nb * (MathF.Sin(t * theta) / s);
            }
            return dir * mag;
        }
        static Vector3 OrthoAxis(Vector3 n)
        {
            Vector3 helper = MathF.Abs(n.x) < 0.9f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0);
            return Cross(n, helper).normalized;
        }
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        }
        public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t)
            => new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);

        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
        {
            float tx = target.x - current.x, ty = target.y - current.y, tz = target.z - current.z;
            float sqdist = tx * tx + ty * ty + tz * tz;
            if (sqdist == 0 || (maxDistanceDelta >= 0 && sqdist <= maxDistanceDelta * maxDistanceDelta)) return target;
            float dist = MathF.Sqrt(sqdist);
            return new Vector3(current.x + tx / dist * maxDistanceDelta, current.y + ty / dist * maxDistanceDelta, current.z + tz / dist * maxDistanceDelta);
        }

        public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadiansDelta, float maxMagnitudeDelta)
        {
            float lc = current.magnitude, lt = target.magnitude;
            if (lc < kEpsilon || lt < kEpsilon) return MoveTowards(current, target, maxMagnitudeDelta);
            float newMag = Mathf.MoveTowards(lc, lt, maxMagnitudeDelta);
            Vector3 nc = current / lc, nt = target / lt;
            float dot = Mathf.Clamp(Dot(nc, nt), -1f, 1f);
            float angle = MathF.Acos(dot);
            if (angle < 1e-6f) return nt * newMag;
            if (maxRadiansDelta >= angle) return nt * newMag;
            Vector3 axis;
            if (dot < -0.99999f) axis = OrthoAxis(nc);
            else axis = Cross(nc, nt).normalized;
            float step = Mathf.Max(maxRadiansDelta, -angle);
            // Rodrigues rotation of nc about axis by step
            float c = MathF.Cos(step), s = MathF.Sin(step);
            Vector3 r = nc * c + Cross(axis, nc) * s + axis * (Dot(axis, nc) * (1f - c));
            return r.normalized * newMag;
        }

        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime)
            => SmoothDamp(current, target, ref currentVelocity, smoothTime, Mathf.Infinity, MathCompatHooks.DeltaTime());
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed)
            => SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, MathCompatHooks.DeltaTime());
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            smoothTime = Mathf.Max(0.0001F, smoothTime);
            float omega = 2F / smoothTime;
            float x = omega * deltaTime;
            float exp = 1F / (1F + x + 0.48F * x * x + 0.235F * x * x * x);
            float cx = current.x - target.x, cy = current.y - target.y, cz = current.z - target.z;
            Vector3 originalTo = target;
            float maxChange = maxSpeed * smoothTime;
            float sq = cx * cx + cy * cy + cz * cz;
            if (sq > maxChange * maxChange)
            {
                float mag = MathF.Sqrt(sq);
                cx = cx / mag * maxChange; cy = cy / mag * maxChange; cz = cz / mag * maxChange;
            }
            target.x = current.x - cx; target.y = current.y - cy; target.z = current.z - cz;
            float tx = (currentVelocity.x + omega * cx) * deltaTime;
            float ty = (currentVelocity.y + omega * cy) * deltaTime;
            float tz = (currentVelocity.z + omega * cz) * deltaTime;
            currentVelocity.x = (currentVelocity.x - omega * tx) * exp;
            currentVelocity.y = (currentVelocity.y - omega * ty) * exp;
            currentVelocity.z = (currentVelocity.z - omega * tz) * exp;
            float ox = target.x + (cx + tx) * exp;
            float oy = target.y + (cy + ty) * exp;
            float oz = target.z + (cz + tz) * exp;
            float a = originalTo.x - current.x, b = originalTo.y - current.y, c = originalTo.z - current.z;
            float d = ox - originalTo.x, e = oy - originalTo.y, f = oz - originalTo.z;
            if (a * d + b * e + c * f > 0)
            {
                ox = originalTo.x; oy = originalTo.y; oz = originalTo.z;
                currentVelocity.x = (ox - originalTo.x) / deltaTime;
                currentVelocity.y = (oy - originalTo.y) / deltaTime;
                currentVelocity.z = (oz - originalTo.z) / deltaTime;
            }
            return new Vector3(ox, oy, oz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Scale(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);
        public void Scale(Vector3 scale) { x *= scale.x; y *= scale.y; z *= scale.z; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Cross(Vector3 lhs, Vector3 rhs)
            => new Vector3(lhs.y * rhs.z - lhs.z * rhs.y, lhs.z * rhs.x - lhs.x * rhs.z, lhs.x * rhs.y - lhs.y * rhs.x);

        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2);
        public override bool Equals(object other) => other is Vector3 v && Equals(v);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(Vector3 other) => x == other.x && y == other.y && z == other.z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Reflect(Vector3 inDirection, Vector3 inNormal)
        {
            float factor = -2F * Dot(inNormal, inDirection);
            return new Vector3(factor * inNormal.x + inDirection.x, factor * inNormal.y + inDirection.y, factor * inNormal.z + inDirection.z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Normalize(Vector3 value)
        {
            float mag = Magnitude(value);
            if (mag > kEpsilon) return value / mag;
            return zero;
        }
        public void Normalize()
        {
            float mag = Magnitude(this);
            if (mag > kEpsilon) this = this / mag; else this = zero;
        }
        public Vector3 normalized { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => Normalize(this); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Dot(Vector3 lhs, Vector3 rhs) => lhs.x * rhs.x + lhs.y * rhs.y + lhs.z * rhs.z;

        public static Vector3 Project(Vector3 vector, Vector3 onNormal)
        {
            float sqrMag = Dot(onNormal, onNormal);
            if (sqrMag < Mathf.Epsilon) return zero;
            float dot = Dot(vector, onNormal);
            return new Vector3(onNormal.x * dot / sqrMag, onNormal.y * dot / sqrMag, onNormal.z * dot / sqrMag);
        }
        public static Vector3 ProjectOnPlane(Vector3 vector, Vector3 planeNormal)
        {
            float sqrMag = Dot(planeNormal, planeNormal);
            if (sqrMag < Mathf.Epsilon) return vector;
            float dot = Dot(vector, planeNormal);
            return new Vector3(vector.x - planeNormal.x * dot / sqrMag, vector.y - planeNormal.y * dot / sqrMag, vector.z - planeNormal.z * dot / sqrMag);
        }
        public static float Angle(Vector3 from, Vector3 to)
        {
            float denominator = MathF.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            if (denominator < kEpsilonNormalSqrt) return 0F;
            float dot = Mathf.Clamp(Dot(from, to) / denominator, -1F, 1F);
            return MathF.Acos(dot) * Mathf.Rad2Deg;
        }
        public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
        {
            float unsignedAngle = Angle(from, to);
            float cx = from.y * to.z - from.z * to.y;
            float cy = from.z * to.x - from.x * to.z;
            float cz = from.x * to.y - from.y * to.x;
            float sign = Mathf.Sign(axis.x * cx + axis.y * cy + axis.z * cz);
            return unsignedAngle * sign;
        }
        public static float Distance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        public static Vector3 ClampMagnitude(Vector3 vector, float maxLength)
        {
            float sqrmag = vector.sqrMagnitude;
            if (sqrmag > maxLength * maxLength)
            {
                float mag = MathF.Sqrt(sqrmag);
                return new Vector3(vector.x / mag * maxLength, vector.y / mag * maxLength, vector.z / mag * maxLength);
            }
            return vector;
        }
        public static float Magnitude(Vector3 vector) => MathF.Sqrt(vector.x * vector.x + vector.y * vector.y + vector.z * vector.z);
        public float magnitude { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => MathF.Sqrt(x * x + y * y + z * z); }
        public static float SqrMagnitude(Vector3 vector) => vector.x * vector.x + vector.y * vector.y + vector.z * vector.z;
        public float sqrMagnitude { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => x * x + y * y + z * z; }
        public static Vector3 Min(Vector3 lhs, Vector3 rhs) => new Vector3(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y), Mathf.Min(lhs.z, rhs.z));
        public static Vector3 Max(Vector3 lhs, Vector3 rhs) => new Vector3(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y), Mathf.Max(lhs.z, rhs.z));

        public static void OrthoNormalize(ref Vector3 normal, ref Vector3 tangent)
        {
            normal = normal.normalized;
            tangent = ProjectOnPlane(tangent, normal).normalized;
        }
        public static void OrthoNormalize(ref Vector3 normal, ref Vector3 tangent, ref Vector3 binormal)
        {
            normal = normal.normalized;
            tangent = ProjectOnPlane(tangent, normal).normalized;
            binormal = ProjectOnPlane(ProjectOnPlane(binormal, normal), tangent).normalized;
        }

        public static Vector3 zero { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(0F, 0F, 0F); }
        public static Vector3 one { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(1F, 1F, 1F); }
        public static Vector3 forward { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(0F, 0F, 1F); }
        public static Vector3 back { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(0F, 0F, -1F); }
        public static Vector3 up { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(0F, 1F, 0F); }
        public static Vector3 down { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(0F, -1F, 0F); }
        public static Vector3 left { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(-1F, 0F, 0F); }
        public static Vector3 right { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector3(1F, 0F, 0F); }
        public static Vector3 positiveInfinity { get => new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity); }
        public static Vector3 negativeInfinity { get => new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator *(float d, Vector3 a) => new Vector3(a.x * d, a.y * d, a.z * d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator /(Vector3 a, float d) => new Vector3(a.x / d, a.y / d, a.z / d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(Vector3 lhs, Vector3 rhs)
        {
            float dx = lhs.x - rhs.x, dy = lhs.y - rhs.y, dz = lhs.z - rhs.z;
            return dx * dx + dy * dy + dz * dz < 9.99999944E-11f;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static bool operator !=(Vector3 lhs, Vector3 rhs) => !(lhs == rhs);

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F2";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "({0}, {1}, {2})", x.ToString(format, formatProvider), y.ToString(format, formatProvider), z.ToString(format, formatProvider));
        }
    }
}
