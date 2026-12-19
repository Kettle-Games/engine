using System.Numerics;

namespace Kettle;

/// <summary>
/// Unity's editor-only drawing helpers, for <c>OnDrawGizmos</c>. Kettle's editor doesn't call OnDrawGizmos or draw
/// these yet, so they keep only their colour and matrix; calls cost nothing.
/// </summary>
public static class Gizmos
{
    public static Color color = Color.white;
    public static Matrix4x4 matrix = Matrix4x4.Identity;

    public static void DrawLine(Vector3 from, Vector3 to) { }
    public static void DrawRay(Vector3 from, Vector3 direction) { }
    public static void DrawWireSphere(Vector3 center, float radius) { }
    public static void DrawSphere(Vector3 center, float radius) { }
    public static void DrawWireCube(Vector3 center, Vector3 size) { }
    public static void DrawCube(Vector3 center, Vector3 size) { }
}
