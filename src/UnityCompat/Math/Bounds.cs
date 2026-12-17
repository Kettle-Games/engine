using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    [Serializable]
    public struct Ray : IFormattable
    {
        Vector3 m_Origin;
        Vector3 m_Direction;

        public Ray(Vector3 origin, Vector3 direction) { m_Origin = origin; m_Direction = direction.normalized; }

        public Vector3 origin { get => m_Origin; set => m_Origin = value; }
        public Vector3 direction { get => m_Direction; set => m_Direction = value.normalized; }
        public Vector3 GetPoint(float distance) => m_Origin + m_Direction * distance;

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F1";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "Origin: {0}, Dir: {1}", m_Origin.ToString(format, formatProvider), m_Direction.ToString(format, formatProvider));
        }
    }

    [Serializable]
    public struct Ray2D : IFormattable
    {
        Vector2 m_Origin;
        Vector2 m_Direction;

        public Ray2D(Vector2 origin, Vector2 direction) { m_Origin = origin; m_Direction = direction.normalized; }

        public Vector2 origin { get => m_Origin; set => m_Origin = value; }
        public Vector2 direction { get => m_Direction; set => m_Direction = value.normalized; }
        public Vector2 GetPoint(float distance) => m_Origin + m_Direction * distance;

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F1";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "Origin: {0}, Dir: {1}", m_Origin.ToString(format, formatProvider), m_Direction.ToString(format, formatProvider));
        }
    }

    [Serializable]
    public struct Plane : IFormattable
    {
        Vector3 m_Normal;
        float m_Distance;

        public Plane(Vector3 inNormal, Vector3 inPoint) { m_Normal = inNormal.normalized; m_Distance = -Vector3.Dot(m_Normal, inPoint); }
        public Plane(Vector3 inNormal, float d) { m_Normal = inNormal.normalized; m_Distance = d; }
        public Plane(Vector3 a, Vector3 b, Vector3 c)
        {
            m_Normal = Vector3.Cross(b - a, c - a).normalized;
            m_Distance = -Vector3.Dot(m_Normal, a);
        }

        public Vector3 normal { get => m_Normal; set => m_Normal = value; }
        public float distance { get => m_Distance; set => m_Distance = value; }

        public void SetNormalAndPosition(Vector3 inNormal, Vector3 inPoint) { m_Normal = inNormal.normalized; m_Distance = -Vector3.Dot(m_Normal, inPoint); }
        public void Set3Points(Vector3 a, Vector3 b, Vector3 c)
        {
            m_Normal = Vector3.Cross(b - a, c - a).normalized;
            m_Distance = -Vector3.Dot(m_Normal, a);
        }
        public void Flip() { m_Normal = -m_Normal; m_Distance = -m_Distance; }
        public Plane flipped { get => new Plane(-m_Normal, -m_Distance); }
        public void Translate(Vector3 translation) { m_Distance += Vector3.Dot(m_Normal, translation); }
        public static Plane Translate(Plane plane, Vector3 translation) => new Plane(plane.m_Normal, plane.m_Distance += Vector3.Dot(plane.m_Normal, translation));

        public Vector3 ClosestPointOnPlane(Vector3 point)
        {
            float d = Vector3.Dot(m_Normal, point) + m_Distance;
            return point - m_Normal * d;
        }
        public float GetDistanceToPoint(Vector3 point) => Vector3.Dot(m_Normal, point) + m_Distance;
        public bool GetSide(Vector3 point) => Vector3.Dot(m_Normal, point) + m_Distance > 0.0F;
        public bool SameSide(Vector3 inPt0, Vector3 inPt1)
        {
            float d0 = GetDistanceToPoint(inPt0);
            float d1 = GetDistanceToPoint(inPt1);
            return (d0 > 0.0f && d1 > 0.0f) || (d0 <= 0.0f && d1 <= 0.0f);
        }
        public bool Raycast(Ray ray, out float enter)
        {
            float vdot = Vector3.Dot(ray.direction, m_Normal);
            float ndot = -Vector3.Dot(ray.origin, m_Normal) - m_Distance;
            if (Mathf.Approximately(vdot, 0.0f)) { enter = 0.0F; return false; }
            enter = ndot / vdot;
            return enter > 0.0F;
        }

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F1";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "(normal:{0}, distance:{1})", m_Normal.ToString(format, formatProvider), m_Distance.ToString(format, formatProvider));
        }
    }

    [Serializable]
    public struct Bounds : IEquatable<Bounds>, IFormattable
    {
        Vector3 m_Center;
        Vector3 m_Extents;

        public Bounds(Vector3 center, Vector3 size) { m_Center = center; m_Extents = size * 0.5F; }

        public override int GetHashCode() => center.GetHashCode() ^ (extents.GetHashCode() << 2);
        public override bool Equals(object other) => other is Bounds b && Equals(b);
        public bool Equals(Bounds other) => center.Equals(other.center) && extents.Equals(other.extents);

        public Vector3 center { get => m_Center; set => m_Center = value; }
        public Vector3 size { get => m_Extents * 2F; set => m_Extents = value * 0.5F; }
        public Vector3 extents { get => m_Extents; set => m_Extents = value; }
        public Vector3 min { get => center - extents; set => SetMinMax(value, max); }
        public Vector3 max { get => center + extents; set => SetMinMax(min, value); }

        public void SetMinMax(Vector3 min, Vector3 max)
        {
            extents = (max - min) * 0.5F;
            center = min + extents;
        }

        public void Encapsulate(Vector3 point) => SetMinMax(Vector3.Min(min, point), Vector3.Max(max, point));
        public void Encapsulate(Bounds bounds)
        {
            Encapsulate(bounds.center - bounds.extents);
            Encapsulate(bounds.center + bounds.extents);
        }
        public void Expand(float amount) { amount *= .5f; extents += new Vector3(amount, amount, amount); }
        public void Expand(Vector3 amount) { extents += amount * .5f; }

        public bool Intersects(Bounds bounds)
            => min.x <= bounds.max.x && max.x >= bounds.min.x
            && min.y <= bounds.max.y && max.y >= bounds.min.y
            && min.z <= bounds.max.z && max.z >= bounds.min.z;

        public bool Contains(Vector3 point)
        {
            Vector3 mn = min, mx = max;
            return point.x >= mn.x && point.x <= mx.x && point.y >= mn.y && point.y <= mx.y && point.z >= mn.z && point.z <= mx.z;
        }

        public float SqrDistance(Vector3 point)
        {
            Vector3 mn = min, mx = max;
            float sq = 0f;
            for (int i = 0; i < 3; i++)
            {
                float p = point[i];
                if (p < mn[i]) { float d = mn[i] - p; sq += d * d; }
                else if (p > mx[i]) { float d = p - mx[i]; sq += d * d; }
            }
            return sq;
        }

        public Vector3 ClosestPoint(Vector3 point)
        {
            Vector3 mn = min, mx = max;
            return new Vector3(Mathf.Clamp(point.x, mn.x, mx.x), Mathf.Clamp(point.y, mn.y, mx.y), Mathf.Clamp(point.z, mn.z, mx.z));
        }

        public bool IntersectRay(Ray ray) => IntersectRay(ray, out _);
        public bool IntersectRay(Ray ray, out float distance)
        {
            Vector3 mn = min, mx = max;
            Vector3 o = ray.origin, d = ray.direction;
            float tmin = 0f, tmax = float.PositiveInfinity;
            for (int i = 0; i < 3; i++)
            {
                float oi = o[i], di = d[i];
                if (MathF.Abs(di) < 1e-20f)
                {
                    if (oi < mn[i] || oi > mx[i]) { distance = 0f; return false; }
                }
                else
                {
                    float inv = 1f / di;
                    float t1 = (mn[i] - oi) * inv, t2 = (mx[i] - oi) * inv;
                    if (t1 > t2) { float t = t1; t1 = t2; t2 = t; }
                    if (t1 > tmin) tmin = t1;
                    if (t2 < tmax) tmax = t2;
                    if (tmin > tmax) { distance = 0f; return false; }
                }
            }
            distance = tmin;
            return true;
        }

        public static bool operator ==(Bounds lhs, Bounds rhs) => lhs.center == rhs.center && lhs.extents == rhs.extents;
        public static bool operator !=(Bounds lhs, Bounds rhs) => !(lhs == rhs);

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (string.IsNullOrEmpty(format)) format = "F1";
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "Center: {0}, Extents: {1}", m_Center.ToString(format, formatProvider), m_Extents.ToString(format, formatProvider));
        }
    }

    [Serializable]
    public struct BoundsInt : IEquatable<BoundsInt>, IFormattable
    {
        Vector3Int m_Position;
        Vector3Int m_Size;

        public BoundsInt(int xMin, int yMin, int zMin, int sizeX, int sizeY, int sizeZ) { m_Position = new Vector3Int(xMin, yMin, zMin); m_Size = new Vector3Int(sizeX, sizeY, sizeZ); }
        public BoundsInt(Vector3Int position, Vector3Int size) { m_Position = position; m_Size = size; }

        public int x { get => m_Position.x; set => m_Position.x = value; }
        public int y { get => m_Position.y; set => m_Position.y = value; }
        public int z { get => m_Position.z; set => m_Position.z = value; }
        public Vector3 center { get => new Vector3(x + m_Size.x / 2f, y + m_Size.y / 2f, z + m_Size.z / 2f); }
        public Vector3Int min
        {
            get => new Vector3Int(xMin, yMin, zMin);
            set { xMin = value.x; yMin = value.y; zMin = value.z; }
        }
        public Vector3Int max
        {
            get => new Vector3Int(xMax, yMax, zMax);
            set { xMax = value.x; yMax = value.y; zMax = value.z; }
        }
        public int xMin { get => Math.Min(m_Position.x, m_Position.x + m_Size.x); set { int oldmax = xMax; m_Position.x = value; m_Size.x = oldmax - m_Position.x; } }
        public int yMin { get => Math.Min(m_Position.y, m_Position.y + m_Size.y); set { int oldmax = yMax; m_Position.y = value; m_Size.y = oldmax - m_Position.y; } }
        public int zMin { get => Math.Min(m_Position.z, m_Position.z + m_Size.z); set { int oldmax = zMax; m_Position.z = value; m_Size.z = oldmax - m_Position.z; } }
        public int xMax { get => Math.Max(m_Position.x, m_Position.x + m_Size.x); set => m_Size.x = value - m_Position.x; }
        public int yMax { get => Math.Max(m_Position.y, m_Position.y + m_Size.y); set => m_Size.y = value - m_Position.y; }
        public int zMax { get => Math.Max(m_Position.z, m_Position.z + m_Size.z); set => m_Size.z = value - m_Position.z; }
        public Vector3Int position { get => m_Position; set => m_Position = value; }
        public Vector3Int size { get => m_Size; set => m_Size = value; }

        public void SetMinMax(Vector3Int minPosition, Vector3Int maxPosition) { min = minPosition; max = maxPosition; }

        public void ClampToBounds(BoundsInt bounds)
        {
            position = new Vector3Int(Math.Max(Math.Min(bounds.xMax, position.x), bounds.xMin), Math.Max(Math.Min(bounds.yMax, position.y), bounds.yMin), Math.Max(Math.Min(bounds.zMax, position.z), bounds.zMin));
            size = new Vector3Int(Math.Min(bounds.xMax - position.x, size.x), Math.Min(bounds.yMax - position.y, size.y), Math.Min(bounds.zMax - position.z, size.z));
        }

        public bool Contains(Vector3Int position)
            => position.x >= xMin && position.y >= yMin && position.z >= zMin && position.x < xMax && position.y < yMax && position.z < zMax;

        public static bool operator ==(BoundsInt lhs, BoundsInt rhs) => lhs.m_Position == rhs.m_Position && lhs.m_Size == rhs.m_Size;
        public static bool operator !=(BoundsInt lhs, BoundsInt rhs) => !(lhs == rhs);
        public bool Equals(BoundsInt other) => this == other;
        public override bool Equals(object other) => other is BoundsInt b && this == b;
        public override int GetHashCode() => m_Position.GetHashCode() ^ (m_Size.GetHashCode() << 2);

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);
        public string ToString(string format, IFormatProvider formatProvider)
        {
            if (formatProvider == null) formatProvider = CultureInfo.InvariantCulture;
            return string.Format(formatProvider, "Position: {0}, Size: {1}", m_Position.ToString(format, formatProvider), m_Size.ToString(format, formatProvider));
        }
    }
}
