using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Render
{
    /// <summary>
    /// Heightfield → chunked GPU meshes with distance LODs and skirts. Heights are floats in metres (no per-tile cap),
    /// row = z, column = x. Edits mark a region dirty and only the chunks it touches are rebuilt (sculpting, M10).
    /// Object space matches Unity's Terrain: x/z from 0 to size, y = height; uv = 0..1 across the terrain.
    /// </summary>
    public sealed class TerrainMesher : IDisposable
    {
        public const int ChunkQuads = 64;
        public const int LodCount = 4;
        public static float[] LodDistances = { 120, 300, 700, float.MaxValue };
        public int MaxBuildsPerFrame = 24;
        static readonly bool debug = Environment.GetEnvironmentVariable("KETTLE_TERRAIN_DEBUG") == "1";

        public readonly GpuDevice Dev;
        public int Resolution;            // samples per side (2^n + 1)
        public Vector3 Size;              // world size (x, maxHeight, z)
        public float[] Heights;           // metres, Resolution² (row = z)
        public byte[] Holes;              // (Resolution-1)², 0 = hole; null = none
        public int Version;               // bumped by the owner when data changes wholesale

        sealed class Chunk
        {
            public int Cx, Cz;
            public GpuMesh[] Lods = new GpuMesh[LodCount];
            public float MinY, MaxY;
            public bool Empty;
        }
        Chunk[] chunks;
        int chunksX, chunksZ, builtVersion = int.MinValue;
        MeshVertex[] vertScratch = Array.Empty<MeshVertex>();
        int[] indexScratch = Array.Empty<int>();

        public TerrainMesher(GpuDevice dev) { Dev = dev; }

        float Cell => Size.X / (Resolution - 1);
        float CellZ => Size.Z / (Resolution - 1);

        void EnsureChunks()
        {
            if (builtVersion == Version && chunks != null) return;
            DisposeChunks();
            int quads = Resolution - 1;
            chunksX = chunksZ = (quads + ChunkQuads - 1) / ChunkQuads;
            chunks = new Chunk[chunksX * chunksZ];
            for (int z = 0; z < chunksZ; z++)
                for (int x = 0; x < chunksX; x++)
                {
                    var c = new Chunk { Cx = x, Cz = z };
                    ComputeBounds(c);
                    chunks[z * chunksX + x] = c;
                }
            builtVersion = Version;
        }

        void ComputeBounds(Chunk c)
        {
            int x0 = c.Cx * ChunkQuads, z0 = c.Cz * ChunkQuads;
            int x1 = Math.Min(Resolution - 1, x0 + ChunkQuads), z1 = Math.Min(Resolution - 1, z0 + ChunkQuads);
            float mn = float.MaxValue, mx = float.MinValue;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++) { float h = Heights[z * Resolution + x]; if (h < mn) mn = h; if (h > mx) mx = h; }
            c.MinY = mn; c.MaxY = mx;
            if (Holes != null)
            {
                bool any = false;
                int q = Resolution - 1;
                for (int z = z0; z < z1 && !any; z++)
                    for (int x = x0; x < x1; x++) if (Holes[z * q + x] != 0) { any = true; break; }
                c.Empty = !any;
            }
        }

        /// <summary>Heights changed inside [x0..x1]×[z0..z1] (sample indices, inclusive): rebuild the touched chunks.</summary>
        public void MarkDirty(int x0, int z0, int x1, int z1)
        {
            if (chunks == null) return;
            // normals read one sample beyond, so widen by one
            int cx0 = Math.Max(0, (x0 - 1) / ChunkQuads), cz0 = Math.Max(0, (z0 - 1) / ChunkQuads);
            int cx1 = Math.Min(chunksX - 1, (x1 + 1) / ChunkQuads), cz1 = Math.Min(chunksZ - 1, (z1 + 1) / ChunkQuads);
            for (int z = cz0; z <= cz1; z++)
                for (int x = cx0; x <= cx1; x++)
                {
                    var c = chunks[z * chunksX + x];
                    for (int l = 0; l < LodCount; l++) { c.Lods[l]?.Dispose(); c.Lods[l] = null; }
                    ComputeBounds(c);
                }
        }

        public float SampleHeight(float lx, float lz)
        {
            float fx = Math.Clamp(lx / Cell, 0, Resolution - 1), fz = Math.Clamp(lz / CellZ, 0, Resolution - 1);
            int x = Math.Min((int)fx, Resolution - 2), z = Math.Min((int)fz, Resolution - 2);
            float tx = fx - x, tz = fz - z;
            float h00 = Heights[z * Resolution + x], h10 = Heights[z * Resolution + x + 1];
            float h01 = Heights[(z + 1) * Resolution + x], h11 = Heights[(z + 1) * Resolution + x + 1];
            return (h00 * (1 - tx) + h10 * tx) * (1 - tz) + (h01 * (1 - tx) + h11 * tx) * tz;
        }

        /// <summary>Adds one draw per chunk (the renderer culls per pass, so off-screen hills still cast shadows) (at the LOD its distance asks for) to <paramref name="draws"/>.</summary>
        public void AddDraws(List<DrawItem> draws, in DrawItem template, Matrix4x4 world, Vector3 cameraPos)
        {
            if (Heights == null || Resolution < 2) return;
            EnsureChunks();
            Matrix4x4.Invert(world, out var inv);
            var origin = world.Translation;
            int builds = 0;
            float cw = Cell * ChunkQuads, cd = CellZ * ChunkQuads;
            foreach (var c in chunks)
            {
                if (c.Empty) continue;
                var mn = origin + new Vector3(c.Cx * cw, c.MinY - 2, c.Cz * cd);
                var mx = origin + new Vector3(Math.Min(Size.X, (c.Cx + 1) * cw), c.MaxY, Math.Min(Size.Z, (c.Cz + 1) * cd));
                var d = Vector3.Distance(new Vector3(Math.Clamp(cameraPos.X, mn.X, mx.X), Math.Clamp(cameraPos.Y, mn.Y, mx.Y), Math.Clamp(cameraPos.Z, mn.Z, mx.Z)), cameraPos);
                int lod = 0;
                while (lod < LodCount - 1 && d > LodDistances[lod]) lod++;
                var mesh = c.Lods[lod];
                if (mesh == null)
                {
                    // budget: fall back to any built coarser/finer LOD while waiting
                    if (builds < MaxBuildsPerFrame || !HasAny(c)) { mesh = c.Lods[lod] = Build(c, lod); builds++; }
                    else mesh = AnyLod(c);
                }
                if (debug && d < 150) Log.Info($"terrain chunk {c.Cx},{c.Cz} lod {lod} d {d:0} y {c.MinY:0}..{c.MaxY:0} mesh {(mesh == null ? "none" : mesh.SubMeshes[0].IndexCount.ToString())}");
                if (mesh == null) continue;
                var item = template;
                item.Mesh = mesh; item.SubMesh = 0; item.World = world; item.WorldInverse = inv;
                item.BoundsMin = mn; item.BoundsMax = mx;
                draws.Add(item);
            }
        }

        static bool HasAny(Chunk c) { foreach (var m in c.Lods) if (m != null) return true; return false; }
        static GpuMesh AnyLod(Chunk c) { for (int i = LodCount - 1; i >= 0; i--) if (c.Lods[i] != null) return c.Lods[i]; return null; }

        Vector3 Normal(int x, int z)
        {
            int r = Resolution;
            int xl = Math.Max(0, x - 1), xr = Math.Min(r - 1, x + 1), zd = Math.Max(0, z - 1), zu = Math.Min(r - 1, z + 1);
            float dx = (Heights[z * r + xr] - Heights[z * r + xl]) / ((xr - xl) * Cell);
            float dz = (Heights[zu * r + x] - Heights[zd * r + x]) / ((zu - zd) * CellZ);
            return Vector3.Normalize(new Vector3(-dx, 1, -dz));
        }

        GpuMesh Build(Chunk c, int lod)
        {
            int step = 1 << lod;
            int x0 = c.Cx * ChunkQuads, z0 = c.Cz * ChunkQuads;
            int x1 = Math.Min(Resolution - 1, x0 + ChunkQuads), z1 = Math.Min(Resolution - 1, z0 + ChunkQuads);
            int nx = (x1 - x0) / step + 1, nz = (z1 - z0) / step + 1;
            int gridVerts = nx * nz, skirtVerts = 2 * (nx + nz) * 2;
            int maxIdx = (nx - 1) * (nz - 1) * 6 + 2 * ((nx - 1) + (nz - 1)) * 6 * 2;
            if (vertScratch.Length < gridVerts + skirtVerts) vertScratch = new MeshVertex[gridVerts + skirtVerts];
            if (indexScratch.Length < maxIdx) indexScratch = new int[maxIdx];
            var V = vertScratch; var I = indexScratch;
            float inv = 1f / (Resolution - 1);
            int vi = 0;
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    int x = Math.Min(x1, x0 + i * step), z = Math.Min(z1, z0 + j * step);
                    V[vi++] = Vertex(x, z, 0, inv);
                }
            int ii = 0;
            int q = Resolution - 1;
            for (int j = 0; j < nz - 1; j++)
                for (int i = 0; i < nx - 1; i++)
                {
                    if (Holes != null)
                    {
                        int hx = Math.Min(q - 1, x0 + i * step), hz = Math.Min(q - 1, z0 + j * step);
                        if (Holes[hz * q + hx] == 0) continue;
                    }
                    int a = j * nx + i, b = a + 1, cc = a + nx, dd = cc + 1;
                    // clockwise seen from above (+y) in Unity's left-handed space: a(0,0) → c(0,1) → d(1,1)
                    I[ii++] = a; I[ii++] = cc; I[ii++] = dd;
                    I[ii++] = a; I[ii++] = dd; I[ii++] = b;
                }
            // skirts: hang each border edge down so LOD seams don't open cracks
            float skirt = 2f + step * Cell;
            void Edge(int count, Func<int, int> gridIndex, bool flip)
            {
                int baseV = vi;
                for (int k = 0; k < count; k++)
                {
                    var top = V[gridIndex(k)];
                    var bot = top; bot.Py -= skirt;
                    V[vi++] = bot;
                }
                for (int k = 0; k < count - 1; k++)
                {
                    int t0 = gridIndex(k), t1 = gridIndex(k + 1), b0 = baseV + k, b1 = baseV + k + 1;
                    if (!flip) { I[ii++] = t0; I[ii++] = t1; I[ii++] = b1; I[ii++] = t0; I[ii++] = b1; I[ii++] = b0; }
                    else { I[ii++] = t0; I[ii++] = b1; I[ii++] = t1; I[ii++] = t0; I[ii++] = b0; I[ii++] = b1; }
                }
            }
            Edge(nx, k => k, false);                       // south edge (z = z0), outward -z
            Edge(nx, k => (nz - 1) * nx + k, true);        // north edge
            Edge(nz, k => k * nx, true);                   // west edge (x = x0)
            Edge(nz, k => k * nx + nx - 1, false);         // east edge
            var mesh = new GpuMesh();
            mesh.Upload(Dev, new ReadOnlySpan<MeshVertex>(V, 0, vi), new ReadOnlySpan<int>(I, 0, ii));
            mesh.SubMeshes = new[] { new SubMeshRange { IndexCount = ii } };
            return mesh;
        }

        MeshVertex Vertex(int x, int z, float drop, float inv)
        {
            float h = Heights[z * Resolution + x] - drop;
            var n = Normal(x, z);
            return new MeshVertex
            {
                Px = x * Cell, Py = h, Pz = z * CellZ,
                Nx = n.X, Ny = n.Y, Nz = n.Z,
                Tx = 1, Ty = 0, Tz = 0, Tw = -1,
                R = 1, G = 1, B = 1, A = 1,
                U0 = x * inv, V0 = z * inv,
                U1 = x * inv, V1 = z * inv,
            };
        }

        void DisposeChunks()
        {
            if (chunks == null) return;
            foreach (var c in chunks) foreach (var m in c.Lods) m?.Dispose();
            chunks = null;
        }

        public void Dispose() => DisposeChunks();
    }
}
