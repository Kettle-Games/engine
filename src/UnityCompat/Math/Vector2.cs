using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    [Serializable]
    public struct Vector2 : IEquatable<Vector2>, IFormattable
    {
        public float x;
        public float y;

        public const float kEpsilon = 0.00001F;
        public const float kEpsilonNormalSqrt = 1e-15F;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2(float x, float y) { this.x = x; this.y = y; }

        public float this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                switch (index) { case 0: return x; case 1: return y; default: throw new IndexOutOfRangeException("Invalid Vector2 index!"); }
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                switch (index) { case 0: x = value; break; case 1: y = value; break; default: throw new IndexOutOfRangeException("Invalid Vector2 index!"); }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public void Set(float newX, float newY) { x = newX; y = newY; }

        public static Vector2 Lerp(Vector2 a, Vector2 b, float t) { t = Mathf.Clamp01(t); return new Vector2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t); }
        public static Vector2 LerpUnclamped(Vector2 a, Vector2 b, float t) => new Vector2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
        public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDistanceDelta)
        {
            float tx = target.x - current.x, ty = target.y - current.y;
            float sqDist = tx * tx + ty * ty;
            if (sqDist == 0f || (maxDistanceDelta >= 0f && sqDist <= maxDistanceDelta * maxDistanceDelta)) return target;
            float dist = MathF.Sqrt(sqDist);
            return new Vector2(current.x + tx / dist * maxDistanceDelta, current.y + ty / dist * maxDistanceDelta);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2 Scale(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        public void Scale(Vector2 scale) { x *= scale.x; y *= scale.y; }

        public void Normalize()
        {
            float mag = magnitude;
            if (mag > kEpsilon) this /= mag; else this = zero;
        }

        public Vector2 normalized
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get { Vector2 v = new Vector2(x, y); v.Normalize(); return v; }
        }

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F2";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "({0}, {1})", x.ToString(format, formatProvider), y.ToString(format, formatProvider));
        }

        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2);
        public override bool Equals(object other) => other is Vector2 v && Equals(v);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(Vector2 other) => x == other.x && y == other.y;

        public static Vector2 Reflect(Vector2 inDirection, Vector2 inNormal)
        {
            float factor = -2F * Dot(inNormal, inDirection);
            return new Vector2(factor * inNormal.x + inDirection.x, factor * inNormal.y + inDirection.y);
        }
        public static Vector2 Perpendicular(Vector2 inDirection) => new Vector2(-inDirection.y, inDirection.x);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Dot(Vector2 lhs, Vector2 rhs) => lhs.x * rhs.x + lhs.y * rhs.y;

        public float magnitude { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => MathF.Sqrt(x * x + y * y); }
        public float sqrMagnitude { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => x * x + y * y; }

        public static float Angle(Vector2 from, Vector2 to)
        {
            float denominator = MathF.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            if (denominator < kEpsilonNormalSqrt) return 0F;
            float dot = Mathf.Clamp(Dot(from, to) / denominator, -1F, 1F);
            return MathF.Acos(dot) * Mathf.Rad2Deg;
        }
        public static float SignedAngle(Vector2 from, Vector2 to)
        {
            float unsignedAngle = Angle(from, to);
            float sign = Mathf.Sign(from.x * to.y - from.y * to.x);
            return unsignedAngle * sign;
        }
        public static float Distance(Vector2 a, Vector2 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y;
            return MathF.Sqrt(dx * dx + dy * dy);
        }
        public static Vector2 ClampMagnitude(Vector2 vector, float maxLength)
        {
            float sqrMag = vector.sqrMagnitude;
            if (sqrMag > maxLength * maxLength)
            {
                float mag = MathF.Sqrt(sqrMag);
                float nx = vector.x / mag, ny = vector.y / mag;
                return new Vector2(nx * maxLength, ny * maxLength);
            }
            return vector;
        }
        public static float SqrMagnitude(Vector2 a) => a.x * a.x + a.y * a.y;
        public float SqrMagnitude() => x * x + y * y;
        public static Vector2 Min(Vector2 lhs, Vector2 rhs) => new Vector2(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y));
        public static Vector2 Max(Vector2 lhs, Vector2 rhs) => new Vector2(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y));

        public static Vector2 SmoothDamp(Vector2 current, Vector2 target, ref Vector2 currentVelocity, float smoothTime)
            => SmoothDamp(current, target, ref currentVelocity, smoothTime, Mathf.Infinity, MathCompatHooks.DeltaTime());
        public static Vector2 SmoothDamp(Vector2 current, Vector2 target, ref Vector2 currentVelocity, float smoothTime, float maxSpeed)
            => SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, MathCompatHooks.DeltaTime());
        public static Vector2 SmoothDamp(Vector2 current, Vector2 target, ref Vector2 currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            smoothTime = Mathf.Max(0.0001F, smoothTime);
            float omega = 2F / smoothTime;
            float x = omega * deltaTime;
            float exp = 1F / (1F + x + 0.48F * x * x + 0.235F * x * x * x);
            float changeX = current.x - target.x, changeY = current.y - target.y;
            Vector2 originalTo = target;
            float maxChange = maxSpeed * smoothTime;
            float maxChangeSq = maxChange * maxChange;
            float sqDist = changeX * changeX + changeY * changeY;
            if (sqDist > maxChangeSq)
            {
                float mag = MathF.Sqrt(sqDist);
                changeX = changeX / mag * maxChange;
                changeY = changeY / mag * maxChange;
            }
            target.x = current.x - changeX; target.y = current.y - changeY;
            float tempX = (currentVelocity.x + omega * changeX) * deltaTime;
            float tempY = (currentVelocity.y + omega * changeY) * deltaTime;
            currentVelocity.x = (currentVelocity.x - omega * tempX) * exp;
            currentVelocity.y = (currentVelocity.y - omega * tempY) * exp;
            float outX = target.x + (changeX + tempX) * exp;
            float outY = target.y + (changeY + tempY) * exp;
            float origMinusCurrentX = originalTo.x - current.x, origMinusCurrentY = originalTo.y - current.y;
            float outMinusOrigX = outX - originalTo.x, outMinusOrigY = outY - originalTo.y;
            if (origMinusCurrentX * outMinusOrigX + origMinusCurrentY * outMinusOrigY > 0)
            {
                outX = originalTo.x; outY = originalTo.y;
                currentVelocity.x = (outX - originalTo.x) / deltaTime;
                currentVelocity.y = (outY - originalTo.y) / deltaTime;
            }
            return new Vector2(outX, outY);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator *(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator /(Vector2 a, Vector2 b) => new Vector2(a.x / b.x, a.y / b.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator -(Vector2 a) => new Vector2(-a.x, -a.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator *(Vector2 a, float d) => new Vector2(a.x * d, a.y * d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator *(float d, Vector2 a) => new Vector2(a.x * d, a.y * d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector2 operator /(Vector2 a, float d) => new Vector2(a.x / d, a.y / d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator ==(Vector2 lhs, Vector2 rhs)
        {
            float dx = lhs.x - rhs.x, dy = lhs.y - rhs.y;
            return dx * dx + dy * dy < 9.99999944E-11f;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static bool operator !=(Vector2 lhs, Vector2 rhs) => !(lhs == rhs);

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0);
        /// <summary>Kettle: to and from System.Numerics, which Kettle's own modules (UI, rendering) use.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static implicit operator System.Numerics.Vector2(Vector2 v) => new System.Numerics.Vector2(v.x, v.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static implicit operator Vector2(System.Numerics.Vector2 v) => new Vector2(v.X, v.Y);

        public static Vector2 zero { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector2(0F, 0F); }
        public static Vector2 one { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector2(1F, 1F); }
        public static Vector2 up { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector2(0F, 1F); }
        public static Vector2 down { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector2(0F, -1F); }
        public static Vector2 left { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector2(-1F, 0F); }
        public static Vector2 right { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Vector2(1F, 0F); }
        public static Vector2 positiveInfinity { get => new Vector2(float.PositiveInfinity, float.PositiveInfinity); }
        public static Vector2 negativeInfinity { get => new Vector2(float.NegativeInfinity, float.NegativeInfinity); }
    }
}
