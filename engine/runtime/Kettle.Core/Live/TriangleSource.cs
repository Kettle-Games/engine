using System.Numerics;

namespace Kettle;

/// <summary>Triangles one module hands another without depending on it: a mesh made in code (Render's Mesh) read by
/// a physics mesh collider. Triangles wind as Kettle's meshes do (cross(b - a, c - a) points out).</summary>
public interface ITriangleSource
{
    /// <summary>Changes whenever the triangles may have.</summary>
    int TriangleVersion { get; }
    /// <summary>Adds the vertex positions and the triangles' indices (three per triangle) to the lists.</summary>
    void GetTriangles(List<Vector3> positions, List<int> indices);
}
