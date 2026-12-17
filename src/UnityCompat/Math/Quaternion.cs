using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    [Serializable]
    public struct Quaternion : IEquatable<Quaternion>, IFormattable
    {
        public const float kEpsilon = 0.000001F;

        public float x, y, z, w;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }

        public float this[int index]
        {
            get { switch (index) { case 0: return x; case 1: return y; case 2: return z; case 3: return w; default: throw new IndexOutOfRangeException("Invalid Quaternion index!"); } }
            set { switch (index) { case 0: x = value; break; case 1: y = value; break; case 2: z = value; break; case 3: w = value; break; default: throw new IndexOutOfRangeException("Invalid Quaternion index!"); } }
        }

        public void Set(float newX, float newY, float newZ, float newW) { x = newX; y = newY; z = newZ; w = newW; }

        public static Quaternion identity { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new Quaternion(0F, 0F, 0F, 1F); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion operator *(Quaternion lhs, Quaternion rhs)
            => new Quaternion(
                lhs.w * rhs.x + lhs.x * rhs.w + lhs.y * rhs.z - lhs.z * rhs.y,
                lhs.w * rhs.y + lhs.y * rhs.w + lhs.z * rhs.x - lhs.x * rhs.z,
                lhs.w * rhs.z + lhs.z * rhs.w + lhs.x * rhs.y - lhs.y * rhs.x,
                lhs.w * rhs.w - lhs.x * rhs.x - lhs.y * rhs.y - lhs.z * rhs.z);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 operator *(Quaternion rotation, Vector3 point)
        {
            float x2 = rotation.x * 2F, y2 = rotation.y * 2F, z2 = rotation.z * 2F;
            float xx = rotation.x * x2, yy = rotation.y * y2, zz = rotation.z * z2;
            float xy = rotation.x * y2, xz = rotation.x * z2, yz = rotation.y * z2;
            float wx = rotation.w * x2, wy = rotation.w * y2, wz = rotation.w * z2;
            Vector3 res;
            res.x = (1F - (yy + zz)) * point.x + (xy - wz) * point.y + (xz + wy) * point.z;
            res.y = (xy + wz) * point.x + (1F - (xx + zz)) * point.y + (yz - wx) * point.z;
            res.z = (xz - wy) * point.x + (yz + wx) * point.y + (1F - (xx + yy)) * point.z;
            return res;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool IsEqualUsingDot(float dot) => dot > 1.0f - kEpsilon;
        public static bool operator ==(Quaternion lhs, Quaternion rhs) => IsEqualUsingDot(Dot(lhs, rhs));
        public static bool operator !=(Quaternion lhs, Quaternion rhs) => !(lhs == rhs);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        public static Quaternion AngleAxis(float angle, Vector3 axis)
        {
            float mag = axis.magnitude;
            if (mag < 1e-12f) return identity;
            float half = angle * Mathf.Deg2Rad * 0.5f;
            float s = MathF.Sin(half) / mag;
            return new Quaternion(axis.x * s, axis.y * s, axis.z * s, MathF.Cos(half));
        }

        public void ToAngleAxis(out float angle, out Vector3 axis)
        {
            Quaternion q = Normalize(this);
            if (q.w < 0f) { q.x = -q.x; q.y = -q.y; q.z = -q.z; q.w = -q.w; }
            float w = Mathf.Clamp(q.w, -1f, 1f);
            angle = 2f * MathF.Acos(w) * Mathf.Rad2Deg;
            float s = MathF.Sqrt(1f - w * w);
            if (s < 1e-6f) axis = new Vector3(1f, 0f, 0f);
            else axis = new Vector3(q.x / s, q.y / s, q.z / s);
        }

        public static Quaternion FromToRotation(Vector3 fromDirection, Vector3 toDirection)
        {
            Vector3 a = fromDirection.normalized, b = toDirection.normalized;
            if (a == Vector3.zero || b == Vector3.zero) return identity;
            float d = Vector3.Dot(a, b);
            if (d > 0.999999f) return identity;
            if (d < -0.999999f)
            {
                Vector3 helper = MathF.Abs(a.x) < 0.9f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0);
                Vector3 axis = Vector3.Cross(a, helper).normalized;
                return new Quaternion(axis.x, axis.y, axis.z, 0f);
            }
            Vector3 c = Vector3.Cross(a, b);
            return Normalize(new Quaternion(c.x, c.y, c.z, 1f + d));
        }
        public void SetFromToRotation(Vector3 fromDirection, Vector3 toDirection) { this = FromToRotation(fromDirection, toDirection); }

        public static Quaternion LookRotation(Vector3 forward, Vector3 upwards)
        {
            float fm = forward.magnitude;
            if (fm < 1e-12f) return identity;
            Vector3 z = forward / fm;
            Vector3 x = Vector3.Cross(upwards, z);
            float xm = x.magnitude;
            if (xm < 1e-6f)
            {
                // up is parallel to forward: pick another reference axis
                Vector3 alt = MathF.Abs(z.y) < 0.99f ? new Vector3(0, 1, 0) : new Vector3(0, 0, 1);
                x = Vector3.Cross(alt, z);
                xm = x.magnitude;
            }
            x /= xm;
            Vector3 y = Vector3.Cross(z, x);
            return FromBasis(x, y, z);
        }
        public static Quaternion LookRotation(Vector3 forward) => LookRotation(forward, new Vector3(0, 1, 0));
        public void SetLookRotation(Vector3 view) { this = LookRotation(view); }
        public void SetLookRotation(Vector3 view, Vector3 up) { this = LookRotation(view, up); }

        // Builds a quaternion from an orthonormal basis (columns x, y, z of the rotation matrix).
        internal static Quaternion FromBasis(Vector3 cx, Vector3 cy, Vector3 cz)
        {
            float m00 = cx.x, m10 = cx.y, m20 = cx.z;
            float m01 = cy.x, m11 = cy.y, m21 = cy.z;
            float m02 = cz.x, m12 = cz.y, m22 = cz.z;
            return FromMatrix(m00, m01, m02, m10, m11, m12, m20, m21, m22);
        }
        internal static Quaternion FromMatrix(float m00, float m01, float m02, float m10, float m11, float m12, float m20, float m21, float m22)
        {
            Quaternion q;
            float trace = m00 + m11 + m22;
            if (trace > 0f)
            {
                float s = MathF.Sqrt(trace + 1f) * 2f;
                q.w = 0.25f * s;
                q.x = (m21 - m12) / s;
                q.y = (m02 - m20) / s;
                q.z = (m10 - m01) / s;
            }
            else if (m00 > m11 && m00 > m22)
            {
                float s = MathF.Sqrt(1f + m00 - m11 - m22) * 2f;
                q.w = (m21 - m12) / s;
                q.x = 0.25f * s;
                q.y = (m01 + m10) / s;
                q.z = (m02 + m20) / s;
            }
            else if (m11 > m22)
            {
                float s = MathF.Sqrt(1f + m11 - m00 - m22) * 2f;
                q.w = (m02 - m20) / s;
                q.x = (m01 + m10) / s;
                q.y = 0.25f * s;
                q.z = (m12 + m21) / s;
            }
            else
            {
                float s = MathF.Sqrt(1f + m22 - m00 - m11) * 2f;
                q.w = (m10 - m01) / s;
                q.x = (m02 + m20) / s;
                q.y = (m12 + m21) / s;
                q.z = 0.25f * s;
            }
            return Normalize(q);
        }

        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => SlerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Quaternion SlerpUnclamped(Quaternion a, Quaternion b, float t)
        {
            float dot = Dot(a, b);
            if (dot < 0f) { b = new Quaternion(-b.x, -b.y, -b.z, -b.w); dot = -dot; }
            float k0, k1;
            if (dot > 0.9995f)
            {
                k0 = 1f - t; k1 = t;
            }
            else
            {
                float theta = MathF.Acos(Mathf.Clamp(dot, -1f, 1f));
                float sinTheta = MathF.Sin(theta);
                k0 = MathF.Sin((1f - t) * theta) / sinTheta;
                k1 = MathF.Sin(t * theta) / sinTheta;
            }
            return Normalize(new Quaternion(a.x * k0 + b.x * k1, a.y * k0 + b.y * k1, a.z * k0 + b.z * k1, a.w * k0 + b.w * k1));
        }
        public static Quaternion Lerp(Quaternion a, Quaternion b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Quaternion LerpUnclamped(Quaternion a, Quaternion b, float t)
        {
            float s = Dot(a, b) < 0f ? -1f : 1f;
            return Normalize(new Quaternion(a.x + (b.x * s - a.x) * t, a.y + (b.y * s - a.y) * t, a.z + (b.z * s - a.z) * t, a.w + (b.w * s - a.w) * t));
        }

        public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegreesDelta)
        {
            float angle = Angle(from, to);
            if (angle == 0f) return to;
            return SlerpUnclamped(from, to, Mathf.Min(1f, maxDegreesDelta / angle));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion Inverse(Quaternion rotation) => new Quaternion(-rotation.x, -rotation.y, -rotation.z, rotation.w);

        public static float Angle(Quaternion a, Quaternion b)
        {
            float dot = Mathf.Min(MathF.Abs(Dot(a, b)), 1.0f);
            return IsEqualUsingDot(dot) ? 0.0f : MathF.Acos(dot) * 2.0f * Mathf.Rad2Deg;
        }

        public static Quaternion Euler(float x, float y, float z)
        {
            float hx = x * Mathf.Deg2Rad * 0.5f, hy = y * Mathf.Deg2Rad * 0.5f, hz = z * Mathf.Deg2Rad * 0.5f;
            float sx = MathF.Sin(hx), cx = MathF.Cos(hx);
            float sy = MathF.Sin(hy), cy = MathF.Cos(hy);
            float sz = MathF.Sin(hz), cz = MathF.Cos(hz);
            // q = qY * qX * qZ  (Z applied first, then X, then Y)
            return new Quaternion(
                cy * sx * cz + sy * cx * sz,
                sy * cx * cz - cy * sx * sz,
                cy * cx * sz - sy * sx * cz,
                cy * cx * cz + sy * sx * sz);
        }
        public static Quaternion Euler(Vector3 euler) => Euler(euler.x, euler.y, euler.z);

        public Vector3 eulerAngles
        {
            get
            {
                Quaternion q = Normalize(this);
                float r02 = 2f * (q.x * q.z + q.w * q.y);
                float r22 = 1f - 2f * (q.x * q.x + q.y * q.y);
                float r12 = 2f * (q.y * q.z - q.w * q.x);
                float r10 = 2f * (q.x * q.y + q.w * q.z);
                float r11 = 1f - 2f * (q.x * q.x + q.z * q.z);
                float ex, ey, ez;
                if (MathF.Abs(r12) < 0.999999f)
                {
                    ex = MathF.Asin(-r12);
                    ey = MathF.Atan2(r02, r22);
                    ez = MathF.Atan2(r10, r11);
                }
                else
                {
                    ex = r12 < 0f ? MathF.PI * 0.5f : -MathF.PI * 0.5f;
                    float r20 = 2f * (q.x * q.z - q.w * q.y);
                    float r00 = 1f - 2f * (q.y * q.y + q.z * q.z);
                    ey = MathF.Atan2(-r20, r00);
                    ez = 0f;
                }
                return new Vector3(MakePositive(ex * Mathf.Rad2Deg), MakePositive(ey * Mathf.Rad2Deg), MakePositive(ez * Mathf.Rad2Deg));
            }
            set { this = Euler(value); }
        }

        static float MakePositive(float deg)
        {
            const float negativeFlip = -0.0001f * Mathf.Rad2Deg;
            const float positiveFlip = 360f + negativeFlip;
            if (deg < negativeFlip) deg += 360f;
            else if (deg > positiveFlip) deg -= 360f;
            return deg;
        }

        public static Quaternion Normalize(Quaternion q)
        {
            float mag = MathF.Sqrt(Dot(q, q));
            if (mag < Mathf.Epsilon) return identity;
            return new Quaternion(q.x / mag, q.y / mag, q.z / mag, q.w / mag);
        }
        public void Normalize() { this = Normalize(this); }
        public Quaternion normalized { get => Normalize(this); }

        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2) ^ (w.GetHashCode() >> 1);
        public override bool Equals(object other) => other is Quaternion q && Equals(q);
        public bool Equals(Quaternion other) => x.Equals(other.x) && y.Equals(other.y) && z.Equals(other.z) && w.Equals(other.w);

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F5";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "({0}, {1}, {2}, {3})", x.ToString(format, formatProvider), y.ToString(format, formatProvider), z.ToString(format, formatProvider), w.ToString(format, formatProvider));
        }
    }
}
