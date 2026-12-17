using System;
using System.Collections.Generic;
using JoltPhysicsSharp;
using Kettle.Compat;
using Kettle.Physics;
using NVec3 = System.Numerics.Vector3;

namespace UnityEngine
{
    /// <summary>
    /// A terrain's height field, split into tiles of TileQuads² cells (one static Jolt body each) so a
    /// brush that edits a region rebuilds only the tiles it touched. Heights come from the
    /// PhysicsTerrainSource hook (the Graphics area owns TerrainData); the terrain's transform gives the
    /// origin (no rotation or scale, like Unity).
    /// </summary>
    public partial class TerrainCollider : Collider
    {
        [SerializeField] internal TerrainData m_TerrainData;
        [SerializeField] internal bool m_EnableTreeColliders = true;

        public const int TileQuads = 128;

        internal readonly List<PhysBody> tiles = new List<PhysBody>();
        internal int tilesPerSide, builtResolution = -1, builtVersion = int.MinValue;
        /// <summary>HeightsChanged was called since the last poll: version jumps are covered by the marked regions.</summary>
        internal bool regionsReported;
        internal Vector3 builtSize;
        internal bool[] dirtyTiles;
        float[] scratch;

        public TerrainData terrainData { get => m_TerrainData; set { m_TerrainData = value; Changed(); } }
        public bool enableTreeColliders { get => m_EnableTreeColliders; set => m_EnableTreeColliders = value; }

        internal override Shape BuildShape(Vector3 scale) => null;   // tiles are built by BuildTiles

        bool Read(out int res, out Vector3 size, out float[,] heights, out int version, out RectInt dirty)
        {
            res = 0; size = default; heights = null; version = 0; dirty = default;
            if ((object)m_TerrainData == null || m_TerrainData.destroyed) return false;
            if (PhysicsTerrainSource.Get == null) { Kettle.Log.NotYet("TerrainCollider (no PhysicsTerrainSource hook)"); return false; }
            (res, size, heights, version, dirty) = PhysicsTerrainSource.Get(m_TerrainData);
            return heights != null && res >= 2;
        }

        /// <summary>(Re)creates every tile body.</summary>
        internal void BuildTiles()
        {
            PhysicsSystems.DestroyTiles(this);
            if (!Read(out int res, out var size, out var heights, out int version, out _)) { builtResolution = -1; return; }
            builtResolution = res; builtSize = size; builtVersion = version;
            tilesPerSide = (res - 1 + TileQuads - 1) / TileQuads;
            dirtyTiles = new bool[tilesPerSide * tilesPerSide];
            localBoundsCenter = size * 0.5f;
            localBoundsExtents = size * 0.5f;
            for (int ty = 0; ty < tilesPerSide; ty++)
                for (int tx = 0; tx < tilesPerSide; tx++)
                    PhysicsSystems.CreateTile(this, ty * tilesPerSide + tx, BuildTile(tx, ty, res, size, heights));
        }

        Shape BuildTile(int tx, int ty, int res, Vector3 size, float[,] heights)
        {
            int x0 = tx * TileQuads, y0 = ty * TileQuads;
            int quadsX = Math.Min(TileQuads, res - 1 - x0), quadsY = Math.Min(TileQuads, res - 1 - y0);
            int quads = Math.Max(quadsX, quadsY);
            int count = quads + 1;
            if ((count & 1) != 0) count++;        // Jolt pads to its block size by repeating the edge: pad with holes instead
            int n = count * count;
            if (scratch == null || scratch.Length < n) scratch = new float[n];
            float hy = size.y;
            for (int y = 0; y < count; y++)
                for (int x = 0; x < count; x++)
                {
                    float v;
                    if (x > quadsX || y > quadsY) v = Shapes.NoCollision;
                    else v = heights[y0 + y, x0 + x] * hy;
                    scratch[y * count + x] = v;
                }
            var cell = new NVec3(size.x / (res - 1), 1f, size.z / (res - 1));
            var offset = new NVec3(x0 * cell.X, 0f, y0 * cell.Z);
            return Shapes.HeightField(scratch, count, offset, cell);
        }

        /// <summary>Marks the tiles covering a heightmap-sample rectangle for rebuilding.</summary>
        internal void MarkRegion(RectInt r)
        {
            if (dirtyTiles == null) return;
            int x0 = Math.Max(0, (r.xMin - 1) / TileQuads), y0 = Math.Max(0, (r.yMin - 1) / TileQuads);
            int x1 = Math.Min(tilesPerSide - 1, r.xMax / TileQuads), y1 = Math.Min(tilesPerSide - 1, r.yMax / TileQuads);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) dirtyTiles[y * tilesPerSide + x] = true;
        }

        /// <summary>Before each step: picks up height changes (whole rebuild if the size/resolution changed).</summary>
        internal void Poll()
        {
            if (!Read(out int res, out var size, out var heights, out int version, out var dirty)) return;
            if (res != builtResolution || !size.Equals(builtSize)) { BuildTiles(); return; }
            if (version != builtVersion)
            {
                if (version == builtVersion + 1 && dirty.width > 0 && dirty.height > 0) MarkRegion(dirty);
                else if (regionsReported) { }   // PhysicsTerrainSource.HeightsChanged already marked what changed
                else for (int i = 0; i < dirtyTiles.Length; i++) dirtyTiles[i] = true;
                builtVersion = version;
            }
            regionsReported = false;
            for (int i = 0; i < dirtyTiles.Length; i++)
            {
                if (!dirtyTiles[i]) continue;
                dirtyTiles[i] = false;
                PhysicsSystems.ReplaceTileShape(this, i, BuildTile(i % tilesPerSide, i / tilesPerSide, res, size, heights));
            }
        }

        internal override Vector3 ClosestPointAt(Vector3 position, Vector3 p, Quaternion r)
        {
            Kettle.Log.NotYet("TerrainCollider.ClosestPoint");
            return ClosestPointOnBounds(position);
        }
    }
}

namespace Kettle.Compat
{
    /// <summary>
    /// How MeshCollider reads a Mesh (the Graphics area owns Mesh). Set by the host after the merge:
    /// vertices in mesh space, triangle indices of all submeshes, and the mesh's version.
    /// </summary>
    public static class PhysicsMeshSource
    {
        public static Func<UnityEngine.Mesh, (UnityEngine.Vector3[] vertices, int[] triangles, int version)> Get;
    }

    /// <summary>
    /// How TerrainCollider reads a TerrainData. `heights` is the live [row (z), column (x)] array of 0..1 values
    /// (world height = h × size.y) — return it without copying, it is polled every physics step. `version`
    /// changes on every edit; `dirty` is the heightmap-sample rectangle that the latest version changed (an
    /// empty rect, or a version that jumped by more than one, rebuilds everything). Editors can also push a
    /// region straight away with HeightsChanged.
    /// </summary>
    public static class PhysicsTerrainSource
    {
        public static Func<UnityEngine.TerrainData, (int resolution, UnityEngine.Vector3 size, float[,] heights, int version, UnityEngine.RectInt dirty)> Get;

        /// <summary>Rebuilds the collision of the tiles covering `region` (heightmap samples) before the next step/query.</summary>
        public static void HeightsChanged(UnityEngine.TerrainData data, UnityEngine.RectInt region) => PhysicsSystems.TerrainHeightsChanged(data, region);
    }
}
