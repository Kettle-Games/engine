using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>Forward+ point and spot lights: the view is cut into a grid of screen tiles × depth slices (exponential, so near
/// slices are thin), each light is listed in the clusters its bounding sphere touches, and the surface shader loops over its
/// own cluster's list only. Assignment runs on the CPU each frame into arrays made once.</summary>
public sealed partial class SceneRenderer
{
    public const int ClusterTilesX = 16, ClusterTilesY = 9, ClusterSlices = 24;
    const int ClusterCount = ClusterTilesX * ClusterTilesY * ClusterSlices;
    /// <summary>Light references the clusters can hold in all (a light's later clusters are dropped past it).</summary>
    public const int MaxClusterEntries = 64 * 1024;

    /// <summary>Lights shaded through clusters (false: every light at every pixel, for comparing).</summary>
    public bool ClusteredLights = true;
    /// <summary>Clusters stop at this distance (or the far plane, if nearer); lights beyond share the last slice.</summary>
    public float ClusterFar = 300;

    GpuBuffer clusterBuffer, clusterIndexBuffer;
    readonly uint[] clusterRanges = new uint[ClusterCount * 2];   // offset, count
    readonly uint[] clusterIndices = new uint[MaxClusterEntries];
    readonly int[] lightTile = new int[MaxPointLights * 6];      // per light: x0, x1, y0, y1, z0, z1 (-1: culled)
    int clusterEntries;

    /// <summary>Light references written into clusters last frame (how busy the lists are).</summary>
    public int ClusterEntries => clusterEntries;
    /// <summary>The fullest cluster's light count last frame.</summary>
    public int ClusterMaxLights { get; private set; }

    void CreateClusters()
    {
        clusterBuffer = Device.CreateBuffer(BufferUsage.Storage, ClusterCount * 8, "clusters");
        clusterIndexBuffer = Device.CreateBuffer(BufferUsage.Storage, MaxClusterEntries * 4, "cluster-lights");
    }

    void UploadLights(GpuFrame frame)
    {
        frame.Upload<PointLightData>(lightBuffer, pointLights.AsSpan(0, Math.Max(1, pointCount)));
        frame.Upload<uint>(clusterBuffer, clusterRanges);
        frame.Upload<uint>(clusterIndexBuffer, clusterIndices.AsSpan(0, Math.Max(1, clusterEntries)));
    }

    void AssignClusters(Vector3 eye, Vector3 forward)
    {
        float near = viewNear, far = MathF.Min(viewFar, ClusterFar);
        float scale = ClusterSlices / MathF.Log(far / near);
        frameData.ClusterGrid = new Vector4(ClusterTilesX, ClusterTilesY, ClusterSlices, 0);
        frameData.ClusterDepth = new Vector4(near, scale, far, 0);
        frameData.Screen = new Vector4(RenderWidth, RenderHeight, 1f / RenderWidth, 1f / RenderHeight);
        frameData.AllLights = ClusteredLights ? 0u : 1u;
        Array.Clear(clusterRanges);
        clusterEntries = 0; ClusterMaxLights = 0;
        if (pointCount == 0) return;

        // which tiles and slices each light's sphere can touch
        for (int li = 0; li < pointCount; li++)
        {
            var pr = lightBounds[li];
            var c = new Vector3(pr.X, pr.Y, pr.Z);
            float r = pr.W;
            int at = li * 6;
            lightTile[at] = -1;
            float d = Vector3.Dot(c - eye, forward);
            if (d + r < near) continue;                       // behind the eye
            int z0 = Slice(d - r, near, scale), z1 = Slice(d + r, near, scale);
            // the screen rectangle of the sphere's box; any corner behind the eye: the whole screen
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            bool whole = false;
            for (int k = 0; k < 8 && !whole; k++)
            {
                var p = c + new Vector3((k & 1) == 0 ? -r : r, (k & 2) == 0 ? -r : r, (k & 4) == 0 ? -r : r);
                var clip = Vector4.Transform(new Vector4(p, 1), viewProjection);
                if (clip.W <= near * 0.5f) { whole = true; break; }
                float nx = clip.X / clip.W, ny = clip.Y / clip.W;
                x0 = MathF.Min(x0, nx); x1 = MathF.Max(x1, nx); y0 = MathF.Min(y0, ny); y1 = MathF.Max(y1, ny);
            }
            int tx0, tx1, ty0, ty1;
            if (whole) { tx0 = 0; tx1 = ClusterTilesX - 1; ty0 = 0; ty1 = ClusterTilesY - 1; }
            else
            {
                if (x1 < -1 || x0 > 1 || y1 < -1 || y0 > 1) continue;   // off screen
                // NDC to tiles: x right, y down (tile row 0 at the top of the picture)
                tx0 = Math.Clamp((int)MathF.Floor((x0 * 0.5f + 0.5f) * ClusterTilesX), 0, ClusterTilesX - 1);
                tx1 = Math.Clamp((int)MathF.Floor((x1 * 0.5f + 0.5f) * ClusterTilesX), 0, ClusterTilesX - 1);
                ty0 = Math.Clamp((int)MathF.Floor((0.5f - y1 * 0.5f) * ClusterTilesY), 0, ClusterTilesY - 1);
                ty1 = Math.Clamp((int)MathF.Floor((0.5f - y0 * 0.5f) * ClusterTilesY), 0, ClusterTilesY - 1);
            }
            lightTile[at] = tx0; lightTile[at + 1] = tx1; lightTile[at + 2] = ty0; lightTile[at + 3] = ty1; lightTile[at + 4] = z0; lightTile[at + 5] = z1;
            for (int z = z0; z <= z1; z++)
                for (int y = ty0; y <= ty1; y++)
                    for (int x = tx0; x <= tx1; x++)
                        clusterRanges[Cluster(x, y, z) * 2 + 1]++;
        }
        // offsets from the counts, then fill (counts rebuilt as we go)
        uint offset = 0;
        for (int i = 0; i < ClusterCount; i++)
        {
            uint n = clusterRanges[i * 2 + 1];
            if (n > ClusterMaxLights) ClusterMaxLights = (int)n;
            if (offset + n > MaxClusterEntries) n = (uint)Math.Max(0, MaxClusterEntries - (int)offset);
            clusterRanges[i * 2] = offset;
            clusterRanges[i * 2 + 1] = 0;
            offset += n;
        }
        clusterEntries = (int)offset;
        for (int li = 0; li < pointCount; li++)
        {
            int at = li * 6;
            if (lightTile[at] < 0) continue;
            for (int z = lightTile[at + 4]; z <= lightTile[at + 5]; z++)
                for (int y = lightTile[at + 2]; y <= lightTile[at + 3]; y++)
                    for (int x = lightTile[at]; x <= lightTile[at + 1]; x++)
                    {
                        int ci = Cluster(x, y, z) * 2;
                        uint slot = clusterRanges[ci] + clusterRanges[ci + 1];
                        uint end = ci + 2 < clusterRanges.Length ? clusterRanges[ci + 2] : (uint)clusterEntries;
                        if (slot >= end || slot >= MaxClusterEntries) continue;   // that cluster's list is full
                        clusterIndices[slot] = (uint)li;
                        clusterRanges[ci + 1]++;
                    }
        }
    }

    static int Slice(float depth, float near, float scale) =>
        Math.Clamp((int)MathF.Floor(MathF.Log(MathF.Max(depth, near) / near) * scale), 0, ClusterSlices - 1);

    static int Cluster(int x, int y, int z) => (z * ClusterTilesY + y) * ClusterTilesX + x;
}
