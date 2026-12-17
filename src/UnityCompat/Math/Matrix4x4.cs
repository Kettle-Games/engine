using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    /// <summary>Column-major 4x4 matrix; field m{row}{col}. Index [i] = row + col * 4.</summary>
    [Serializable]
    public struct Matrix4x4 : IEquatable<Matrix4x4>, IFormattable
    {
        public float m00, m10, m20, m30;
        public float m01, m11, m21, m31;
        public float m02, m12, m22, m32;
        public float m03, m13, m23, m33;

        public Matrix4x4(Vector4 column0, Vector4 column1, Vector4 column2, Vector4 column3)
        {
            m00 = column0.x; m01 = column1.x; m02 = column2.x; m03 = column3.x;
            m10 = column0.y; m11 = column1.y; m12 = column2.y; m13 = column3.y;
            m20 = column0.z; m21 = column1.z; m22 = column2.z; m23 = column3.z;
            m30 = column0.w; m31 = column1.w; m32 = column2.w; m33 = column3.w;
        }

        public float this[int row, int column]
        {
            get { return this[row + column * 4]; }
            set { this[row + column * 4] = value; }
        }

        public float this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return m00; case 1: return m10; case 2: return m20; case 3: return m30;
                    case 4: return m01; case 5: return m11; case 6: return m21; case 7: return m31;
                    case 8: return m02; case 9: return m12; case 10: return m22; case 11: return m32;
                    case 12: return m03; case 13: return m13; case 14: return m23; case 15: return m33;
                    default: throw new IndexOutOfRangeException("Invalid matrix index!");
                }
            }
            set
            {
                switch (index)
                {
                    case 0: m00 = value; break; case 1: m10 = value; break; case 2: m20 = value; break; case 3: m30 = value; break;
                    case 4: m01 = value; break; case 5: m11 = value; break; case 6: m21 = value; break; case 7: m31 = value; break;
                    case 8: m02 = value; break; case 9: m12 = value; break; case 10: m22 = value; break; case 11: m32 = value; break;
                    case 12: m03 = value; break; case 13: m13 = value; break; case 14: m23 = value; break; case 15: m33 = value; break;
                    default: throw new IndexOutOfRangeException("Invalid matrix index!");
                }
            }
        }

        public override int GetHashCode()
            => GetColumn(0).GetHashCode() ^ (GetColumn(1).GetHashCode() << 2) ^ (GetColumn(2).GetHashCode() >> 2) ^ (GetColumn(3).GetHashCode() >> 1);
        public override bool Equals(object other) => other is Matrix4x4 m && Equals(m);
        public bool Equals(Matrix4x4 other)
            => GetColumn(0).Equals(other.GetColumn(0)) && GetColumn(1).Equals(other.GetColumn(1))
            && GetColumn(2).Equals(other.GetColumn(2)) && GetColumn(3).Equals(other.GetColumn(3));

        public static Matrix4x4 operator *(Matrix4x4 lhs, Matrix4x4 rhs)
        {
            Matrix4x4 r;
            r.m00 = lhs.m00 * rhs.m00 + lhs.m01 * rhs.m10 + lhs.m02 * rhs.m20 + lhs.m03 * rhs.m30;
            r.m01 = lhs.m00 * rhs.m01 + lhs.m01 * rhs.m11 + lhs.m02 * rhs.m21 + lhs.m03 * rhs.m31;
            r.m02 = lhs.m00 * rhs.m02 + lhs.m01 * rhs.m12 + lhs.m02 * rhs.m22 + lhs.m03 * rhs.m32;
            r.m03 = lhs.m00 * rhs.m03 + lhs.m01 * rhs.m13 + lhs.m02 * rhs.m23 + lhs.m03 * rhs.m33;

            r.m10 = lhs.m10 * rhs.m00 + lhs.m11 * rhs.m10 + lhs.m12 * rhs.m20 + lhs.m13 * rhs.m30;
            r.m11 = lhs.m10 * rhs.m01 + lhs.m11 * rhs.m11 + lhs.m12 * rhs.m21 + lhs.m13 * rhs.m31;
            r.m12 = lhs.m10 * rhs.m02 + lhs.m11 * rhs.m12 + lhs.m12 * rhs.m22 + lhs.m13 * rhs.m32;
            r.m13 = lhs.m10 * rhs.m03 + lhs.m11 * rhs.m13 + lhs.m12 * rhs.m23 + lhs.m13 * rhs.m33;

            r.m20 = lhs.m20 * rhs.m00 + lhs.m21 * rhs.m10 + lhs.m22 * rhs.m20 + lhs.m23 * rhs.m30;
            r.m21 = lhs.m20 * rhs.m01 + lhs.m21 * rhs.m11 + lhs.m22 * rhs.m21 + lhs.m23 * rhs.m31;
            r.m22 = lhs.m20 * rhs.m02 + lhs.m21 * rhs.m12 + lhs.m22 * rhs.m22 + lhs.m23 * rhs.m32;
            r.m23 = lhs.m20 * rhs.m03 + lhs.m21 * rhs.m13 + lhs.m22 * rhs.m23 + lhs.m23 * rhs.m33;

            r.m30 = lhs.m30 * rhs.m00 + lhs.m31 * rhs.m10 + lhs.m32 * rhs.m20 + lhs.m33 * rhs.m30;
            r.m31 = lhs.m30 * rhs.m01 + lhs.m31 * rhs.m11 + lhs.m32 * rhs.m21 + lhs.m33 * rhs.m31;
            r.m32 = lhs.m30 * rhs.m02 + lhs.m31 * rhs.m12 + lhs.m32 * rhs.m22 + lhs.m33 * rhs.m32;
            r.m33 = lhs.m30 * rhs.m03 + lhs.m31 * rhs.m13 + lhs.m32 * rhs.m23 + lhs.m33 * rhs.m33;
            return r;
        }

        public static Vector4 operator *(Matrix4x4 lhs, Vector4 vector)
            => new Vector4(
                lhs.m00 * vector.x + lhs.m01 * vector.y + lhs.m02 * vector.z + lhs.m03 * vector.w,
                lhs.m10 * vector.x + lhs.m11 * vector.y + lhs.m12 * vector.z + lhs.m13 * vector.w,
                lhs.m20 * vector.x + lhs.m21 * vector.y + lhs.m22 * vector.z + lhs.m23 * vector.w,
                lhs.m30 * vector.x + lhs.m31 * vector.y + lhs.m32 * vector.z + lhs.m33 * vector.w);

        public static bool operator ==(Matrix4x4 lhs, Matrix4x4 rhs)
            => lhs.GetColumn(0) == rhs.GetColumn(0) && lhs.GetColumn(1) == rhs.GetColumn(1)
            && lhs.GetColumn(2) == rhs.GetColumn(2) && lhs.GetColumn(3) == rhs.GetColumn(3);
        public static bool operator !=(Matrix4x4 lhs, Matrix4x4 rhs) => !(lhs == rhs);

        public Vector4 GetColumn(int index)
        {
            switch (index)
            {
                case 0: return new Vector4(m00, m10, m20, m30);
                case 1: return new Vector4(m01, m11, m21, m31);
                case 2: return new Vector4(m02, m12, m22, m32);
                case 3: return new Vector4(m03, m13, m23, m33);
                default: throw new IndexOutOfRangeException("Invalid column index!");
            }
        }
        public Vector4 GetRow(int index)
        {
            switch (index)
            {
                case 0: return new Vector4(m00, m01, m02, m03);
                case 1: return new Vector4(m10, m11, m12, m13);
                case 2: return new Vector4(m20, m21, m22, m23);
                case 3: return new Vector4(m30, m31, m32, m33);
                default: throw new IndexOutOfRangeException("Invalid row index!");
            }
        }
        public Vector3 GetPosition() => new Vector3(m03, m13, m23);
        public void SetColumn(int index, Vector4 column)
        {
            this[0, index] = column.x; this[1, index] = column.y; this[2, index] = column.z; this[3, index] = column.w;
        }
        public void SetRow(int index, Vector4 row)
        {
            this[index, 0] = row.x; this[index, 1] = row.y; this[index, 2] = row.z; this[index, 3] = row.w;
        }

        public Vector3 MultiplyPoint(Vector3 point)
        {
            Vector3 res;
            res.x = m00 * point.x + m01 * point.y + m02 * point.z + m03;
            res.y = m10 * point.x + m11 * point.y + m12 * point.z + m13;
            res.z = m20 * point.x + m21 * point.y + m22 * point.z + m23;
            float w = m30 * point.x + m31 * point.y + m32 * point.z + m33;
            w = 1F / w;
            res.x *= w; res.y *= w; res.z *= w;
            return res;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 MultiplyPoint3x4(Vector3 point)
        {
            Vector3 res;
            res.x = m00 * point.x + m01 * point.y + m02 * point.z + m03;
            res.y = m10 * point.x + m11 * point.y + m12 * point.z + m13;
            res.z = m20 * point.x + m21 * point.y + m22 * point.z + m23;
            return res;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 MultiplyVector(Vector3 vector)
        {
            Vector3 res;
            res.x = m00 * vector.x + m01 * vector.y + m02 * vector.z;
            res.y = m10 * vector.x + m11 * vector.y + m12 * vector.z;
            res.z = m20 * vector.x + m21 * vector.y + m22 * vector.z;
            return res;
        }
        public Plane TransformPlane(Plane plane)
        {
            Matrix4x4 ittrans = inverse.transpose;
            Vector4 v = ittrans * new Vector4(plane.normal.x, plane.normal.y, plane.normal.z, plane.distance);
            Vector3 n = new Vector3(v.x, v.y, v.z);
            float len = n.magnitude;
            return new Plane(n / len, v.w / len);
        }

        public static Matrix4x4 Scale(Vector3 vector)
        {
            Matrix4x4 m = zero;
            m.m00 = vector.x; m.m11 = vector.y; m.m22 = vector.z; m.m33 = 1F;
            return m;
        }
        public static Matrix4x4 Translate(Vector3 vector)
        {
            Matrix4x4 m = identity;
            m.m03 = vector.x; m.m13 = vector.y; m.m23 = vector.z;
            return m;
        }
        public static Matrix4x4 Rotate(Quaternion q)
        {
            float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
            float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2;
            float xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
            float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
            Matrix4x4 m;
            m.m00 = 1f - (yy + zz); m.m01 = xy - wz; m.m02 = xz + wy; m.m03 = 0f;
            m.m10 = xy + wz; m.m11 = 1f - (xx + zz); m.m12 = yz - wx; m.m13 = 0f;
            m.m20 = xz - wy; m.m21 = yz + wx; m.m22 = 1f - (xx + yy); m.m23 = 0f;
            m.m30 = 0f; m.m31 = 0f; m.m32 = 0f; m.m33 = 1f;
            return m;
        }
        public static Matrix4x4 TRS(Vector3 pos, Quaternion q, Vector3 s)
        {
            Matrix4x4 m = Rotate(q);
            m.m00 *= s.x; m.m10 *= s.x; m.m20 *= s.x;
            m.m01 *= s.y; m.m11 *= s.y; m.m21 *= s.y;
            m.m02 *= s.z; m.m12 *= s.z; m.m22 *= s.z;
            m.m03 = pos.x; m.m13 = pos.y; m.m23 = pos.z;
            return m;
        }
        public void SetTRS(Vector3 pos, Quaternion q, Vector3 s) { this = TRS(pos, q, s); }

        public static Matrix4x4 Ortho(float left, float right, float bottom, float top, float zNear, float zFar)
        {
            Matrix4x4 m = zero;
            m.m00 = 2f / (right - left);
            m.m03 = -(right + left) / (right - left);
            m.m11 = 2f / (top - bottom);
            m.m13 = -(top + bottom) / (top - bottom);
            m.m22 = -2f / (zFar - zNear);
            m.m23 = -(zFar + zNear) / (zFar - zNear);
            m.m33 = 1f;
            return m;
        }
        public static Matrix4x4 Perspective(float fov, float aspect, float zNear, float zFar)
        {
            float cotan = 1f / MathF.Tan(fov * Mathf.Deg2Rad * 0.5f);
            Matrix4x4 m = zero;
            m.m00 = cotan / aspect;
            m.m11 = cotan;
            m.m22 = -(zFar + zNear) / (zFar - zNear);
            m.m23 = -(2f * zFar * zNear) / (zFar - zNear);
            m.m32 = -1f;
            return m;
        }
        public static Matrix4x4 Frustum(float left, float right, float bottom, float top, float zNear, float zFar)
        {
            Matrix4x4 m = zero;
            m.m00 = 2f * zNear / (right - left);
            m.m02 = (right + left) / (right - left);
            m.m11 = 2f * zNear / (top - bottom);
            m.m12 = (top + bottom) / (top - bottom);
            m.m22 = -(zFar + zNear) / (zFar - zNear);
            m.m23 = -(2f * zFar * zNear) / (zFar - zNear);
            m.m32 = -1f;
            return m;
        }
        /// <summary>View matrix looking from 'from' at 'to' (camera looks down -Z in view space).</summary>
        public static Matrix4x4 LookAt(Vector3 from, Vector3 to, Vector3 up)
        {
            Vector3 z = (from - to).normalized;
            Vector3 x = Vector3.Cross(up, z).normalized;
            Vector3 y = Vector3.Cross(z, x);
            Matrix4x4 m = identity;
            m.m00 = x.x; m.m01 = x.y; m.m02 = x.z; m.m03 = -Vector3.Dot(x, from);
            m.m10 = y.x; m.m11 = y.y; m.m12 = y.z; m.m13 = -Vector3.Dot(y, from);
            m.m20 = z.x; m.m21 = z.y; m.m22 = z.z; m.m23 = -Vector3.Dot(z, from);
            return m;
        }

        public float determinant
        {
            get
            {
                float s0 = m00 * m11 - m10 * m01, s1 = m00 * m12 - m10 * m02, s2 = m00 * m13 - m10 * m03;
                float s3 = m01 * m12 - m11 * m02, s4 = m01 * m13 - m11 * m03, s5 = m02 * m13 - m12 * m03;
                float c5 = m22 * m33 - m32 * m23, c4 = m21 * m33 - m31 * m23, c3 = m21 * m32 - m31 * m22;
                float c2 = m20 * m33 - m30 * m23, c1 = m20 * m32 - m30 * m22, c0 = m20 * m31 - m30 * m21;
                return s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
            }
        }
        public static float Determinant(Matrix4x4 m) => m.determinant;

        public Matrix4x4 inverse { get => Inverse(this); }
        public static Matrix4x4 Inverse(Matrix4x4 m)
        {
            float s0 = m.m00 * m.m11 - m.m10 * m.m01, s1 = m.m00 * m.m12 - m.m10 * m.m02, s2 = m.m00 * m.m13 - m.m10 * m.m03;
            float s3 = m.m01 * m.m12 - m.m11 * m.m02, s4 = m.m01 * m.m13 - m.m11 * m.m03, s5 = m.m02 * m.m13 - m.m12 * m.m03;
            float c5 = m.m22 * m.m33 - m.m32 * m.m23, c4 = m.m21 * m.m33 - m.m31 * m.m23, c3 = m.m21 * m.m32 - m.m31 * m.m22;
            float c2 = m.m20 * m.m33 - m.m30 * m.m23, c1 = m.m20 * m.m32 - m.m30 * m.m22, c0 = m.m20 * m.m31 - m.m30 * m.m21;
            float det = s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
            if (MathF.Abs(det) < 1e-30f) return zero;
            float id = 1f / det;
            Matrix4x4 r;
            r.m00 = (m.m11 * c5 - m.m12 * c4 + m.m13 * c3) * id;
            r.m01 = (-m.m01 * c5 + m.m02 * c4 - m.m03 * c3) * id;
            r.m02 = (m.m31 * s5 - m.m32 * s4 + m.m33 * s3) * id;
            r.m03 = (-m.m21 * s5 + m.m22 * s4 - m.m23 * s3) * id;
            r.m10 = (-m.m10 * c5 + m.m12 * c2 - m.m13 * c1) * id;
            r.m11 = (m.m00 * c5 - m.m02 * c2 + m.m03 * c1) * id;
            r.m12 = (-m.m30 * s5 + m.m32 * s2 - m.m33 * s1) * id;
            r.m13 = (m.m20 * s5 - m.m22 * s2 + m.m23 * s1) * id;
            r.m20 = (m.m10 * c4 - m.m11 * c2 + m.m13 * c0) * id;
            r.m21 = (-m.m00 * c4 + m.m01 * c2 - m.m03 * c0) * id;
            r.m22 = (m.m30 * s4 - m.m31 * s2 + m.m33 * s0) * id;
            r.m23 = (-m.m20 * s4 + m.m21 * s2 - m.m23 * s0) * id;
            r.m30 = (-m.m10 * c3 + m.m11 * c1 - m.m12 * c0) * id;
            r.m31 = (m.m00 * c3 - m.m01 * c1 + m.m02 * c0) * id;
            r.m32 = (-m.m30 * s3 + m.m31 * s1 - m.m32 * s0) * id;
            r.m33 = (m.m20 * s3 - m.m21 * s1 + m.m22 * s0) * id;
            return r;
        }

        public Matrix4x4 transpose { get => Transpose(this); }
        public static Matrix4x4 Transpose(Matrix4x4 m)
        {
            Matrix4x4 r;
            r.m00 = m.m00; r.m01 = m.m10; r.m02 = m.m20; r.m03 = m.m30;
            r.m10 = m.m01; r.m11 = m.m11; r.m12 = m.m21; r.m13 = m.m31;
            r.m20 = m.m02; r.m21 = m.m12; r.m22 = m.m22; r.m23 = m.m32;
            r.m30 = m.m03; r.m31 = m.m13; r.m32 = m.m23; r.m33 = m.m33;
            return r;
        }

        public bool isIdentity
        {
            get
            {
                const float e = 1e-5f;
                return MathF.Abs(m00 - 1f) < e && MathF.Abs(m11 - 1f) < e && MathF.Abs(m22 - 1f) < e && MathF.Abs(m33 - 1f) < e
                    && MathF.Abs(m01) < e && MathF.Abs(m02) < e && MathF.Abs(m03) < e
                    && MathF.Abs(m10) < e && MathF.Abs(m12) < e && MathF.Abs(m13) < e
                    && MathF.Abs(m20) < e && MathF.Abs(m21) < e && MathF.Abs(m23) < e
                    && MathF.Abs(m30) < e && MathF.Abs(m31) < e && MathF.Abs(m32) < e;
            }
        }

        public Vector3 lossyScale
        {
            get
            {
                Vector3 s = new Vector3(
                    MathF.Sqrt(m00 * m00 + m10 * m10 + m20 * m20),
                    MathF.Sqrt(m01 * m01 + m11 * m11 + m21 * m21),
                    MathF.Sqrt(m02 * m02 + m12 * m12 + m22 * m22));
                return s;
            }
        }

        public Quaternion rotation
        {
            get
            {
                Vector3 s = lossyScale;
                float ix = s.x > 1e-12f ? 1f / s.x : 0f, iy = s.y > 1e-12f ? 1f / s.y : 0f, iz = s.z > 1e-12f ? 1f / s.z : 0f;
                float r00 = m00 * ix, r10 = m10 * ix, r20 = m20 * ix;
                float r01 = m01 * iy, r11 = m11 * iy, r21 = m21 * iy;
                float r02 = m02 * iz, r12 = m12 * iz, r22 = m22 * iz;
                if (determinant < 0f) { r00 = -r00; r10 = -r10; r20 = -r20; } // fold negative scale into X
                return Quaternion.FromMatrix(r00, r01, r02, r10, r11, r12, r20, r21, r22);
            }
        }

        public bool ValidTRS()
        {
            if (MathF.Abs(m30) > 1e-5f || MathF.Abs(m31) > 1e-5f || MathF.Abs(m32) > 1e-5f || MathF.Abs(m33 - 1f) > 1e-5f) return false;
            float det = determinant;
            if (float.IsNaN(det) || float.IsInfinity(det) || MathF.Abs(det) < 1e-12f) return false;
            // columns must be orthogonal for a TRS to be representable
            Vector3 c0 = new Vector3(m00, m10, m20), c1 = new Vector3(m01, m11, m21), c2 = new Vector3(m02, m12, m22);
            float n0 = c0.magnitude, n1 = c1.magnitude, n2 = c2.magnitude;
            if (n0 < 1e-12f || n1 < 1e-12f || n2 < 1e-12f) return false;
            const float e = 1e-4f;
            return MathF.Abs(Vector3.Dot(c0, c1) / (n0 * n1)) < e && MathF.Abs(Vector3.Dot(c0, c2) / (n0 * n2)) < e && MathF.Abs(Vector3.Dot(c1, c2) / (n1 * n2)) < e;
        }

        public static Matrix4x4 zero { get => default(Matrix4x4); }
        public static Matrix4x4 identity
        {
            get
            {
                Matrix4x4 m = default(Matrix4x4);
                m.m00 = 1f; m.m11 = 1f; m.m22 = 1f; m.m33 = 1f;
                return m;
            }
        }

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F5";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "{0}\t{1}\t{2}\t{3}\n{4}\t{5}\t{6}\t{7}\n{8}\t{9}\t{10}\t{11}\n{12}\t{13}\t{14}\t{15}\n",
                m00.ToString(format, formatProvider), m01.ToString(format, formatProvider), m02.ToString(format, formatProvider), m03.ToString(format, formatProvider),
                m10.ToString(format, formatProvider), m11.ToString(format, formatProvider), m12.ToString(format, formatProvider), m13.ToString(format, formatProvider),
                m20.ToString(format, formatProvider), m21.ToString(format, formatProvider), m22.ToString(format, formatProvider), m23.ToString(format, formatProvider),
                m30.ToString(format, formatProvider), m31.ToString(format, formatProvider), m32.ToString(format, formatProvider), m33.ToString(format, formatProvider));
        }
    }
}
