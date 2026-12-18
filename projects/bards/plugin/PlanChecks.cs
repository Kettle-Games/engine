using System;
using System.Collections.Generic;
using ImGuiNET;
using Kettle;
using Kettle.Compat.Editing;
using Kettle.Editor;
using UnityEngine;
using NV2 = System.Numerics.Vector2;

namespace Bards.Host
{
    /// <summary>
    /// docs/TerrainEditor.md "Views": what Bards' WorldPreview tool reports, live in the editor after each regeneration.
    /// The generator's own warnings, roads steeper than their maxGrade, roads that stand on an embankment, ruins with water
    /// or a road under them or ground that rises across them, and rivers that run close beside a road. Each can be jumped to.
    /// Roads can be drawn coloured by grade (green → amber → red past their maxGrade). Reimplemented from what the tool
    /// prints, over the regenerated WorldResult.
    /// </summary>
    static partial class PlanEditor
    {
        sealed class Check
        {
            public string Text; public Vector3 At; public bool HasAt;
            string shown;
            /// <summary>For ImGui: '%' escaped (it's a format string) and dashes the editor font has.</summary>
            public string Shown => shown ??= Text.Replace("%", "%%").Replace('\u2013', '-').Replace('\u2014', '-');
        }

        static readonly List<Check> checks = new List<Check>();
        static bool showGrades, checksReady, openChecks;
        static WorldResult lastWorld;
        static readonly NV2[] gradeLine = new NV2[2];

        static void InstallChecks() => WorldRegen.AfterSwap += (r, s) => RunChecks(r);

        static void RunChecks(WorldResult r)
        {
            lastWorld = r;
            checks.Clear();
            checksReady = true;
            void Add(string text, float x, float z) => checks.Add(new Check { Text = text, At = new Vector3(x, r.HeightAt(x, z), z), HasAt = !float.IsNaN(x) });
            foreach (var w in r.warnings) checks.Add(new Check { Text = "Bards: " + w });
            var ops = r.ops;
            bool Wet(float x, float z) => !float.IsNaN(r.WaterLevelAt(x, z)) || !float.IsNaN(r.RiverLevelAt(x, z));
            bool NearBridge(float x, float z) => ops.landmarks.Exists(l => l.type == "bridge" && l.V("to") is float[] e && SegmentDistance(x, z, l.at[0], l.at[1], e[0], e[1]) < 30f);

            // roads: grade over their limit, embankments
            foreach (var road in ops.roads)
            {
                var p = road.profile;
                if (p == null || p.Count < 3) continue;
                float worstGrade = 0, steepRun = 0, ridge = 0; float[] worstAt = null, ridgeAt = null;
                int back = 0;
                for (int k = 1; k < p.Count; k++)
                {
                    // the grade over the last ~8 m (point to point it's noise where the profile bunches up)
                    float dx = p[k][0] - p[k - 1][0], dz = p[k][1] - p[k - 1][1], run = MathF.Sqrt(dx * dx + dz * dz);
                    while (back < k - 1 && Dist2(p[back], p[k]) > 64f) back++;
                    float span = MathF.Sqrt(Dist2(p[Math.Max(0, back - 1)], p[k]));
                    float g = span > 4f ? MathF.Abs(p[k][2] - p[Math.Max(0, back - 1)][2]) / span : 0f;
                    if (g > road.maxGrade * 1.05f && !NearBridge(p[k][0], p[k][1])) steepRun += run;
                    if (g > worstGrade && !NearBridge(p[k][0], p[k][1])) { worstGrade = g; worstAt = p[k]; }
                    if (k + 1 >= p.Count || road.ground == null || k >= road.ground.Length) continue;
                    float tx = p[k + 1][0] - p[k - 1][0], tz = p[k + 1][1] - p[k - 1][1], tl = MathF.Sqrt(tx * tx + tz * tz);
                    if (tl < 1e-3f) continue;
                    float nx = tz / tl, nz = -tx / tl, off = 25f, x = p[k][0], z = p[k][1];
                    if (Wet(x + nx * off, z + nz * off) || Wet(x - nx * off, z - nz * off) || NearBridge(x, z)) continue;   // crossings are bridges' business
                    float h = r.HeightAt(x, z), a = r.HeightAt(x + nx * off, z + nz * off), b = r.HeightAt(x - nx * off, z - nz * off);
                    float up = Math.Min(h - Math.Max(a, b), p[k][2] - road.ground[k]);
                    if (up > ridge) { ridge = up; ridgeAt = p[k]; }
                }
                if (steepRun > 6f && worstAt != null)
                    Add($"Road {road.name}: {steepRun:0} m steeper than its {road.maxGrade * 100:0}% (up to {worstGrade * 100:0}%)", worstAt[0], worstAt[1]);
                if (ridge > 1.5f && ridgeAt != null)
                    Add($"Road {road.name}: stands {ridge:0.0} m above the ground both sides (an embankment)", ridgeAt[0], ridgeAt[1]);
            }

            // ruins: no pad, so they must sit on dry, unpaved, fairly even ground
            foreach (var l in ops.landmarks)
            {
                if (l.at == null || !((l.type.StartsWith("ruin", StringComparison.Ordinal) && l.type != "ruin") || l.type == "rubble")) continue;
                float reach = Math.Max(2f, l.clear - l.F("clearMargin", 4f));
                float lo = float.MaxValue, hi = float.MinValue, road = float.MaxValue; bool wet = false;
                for (int ring = 0; ring <= 3; ring++)
                    for (int k = 0; k < (ring == 0 ? 1 : 16); k++)
                    {
                        float a = k * MathF.PI / 8f, x = l.at[0] + MathF.Cos(a) * reach * ring / 3f, z = l.at[1] + MathF.Sin(a) * reach * ring / 3f;
                        float h = r.HeightAt(x, z);
                        lo = Math.Min(lo, h); hi = Math.Max(hi, h);
                        road = Math.Min(road, r.RoadEdgeAt(x, z));
                        wet |= Wet(x, z);
                    }
                if (wet) Add($"Ruin {l.name}: water under it", l.at[0], l.at[1]);
                if (road < 0.5f) Add($"Ruin {l.name}: a road runs through it", l.at[0], l.at[1]);
                if (hi - lo > 6f) Add($"Ruin {l.name}: the ground rises {hi - lo:0.0} m across it", l.at[0], l.at[1]);
            }

            // rivers beside roads (not across them): the banks and the road shoulder fight
            foreach (var rv in ops.rivers)
                foreach (var road in ops.roads)
                {
                    var p = road.profile;
                    if (p == null) continue;
                    float closest = float.MaxValue; float[] at = null;
                    for (int k = 0; k < rv.points.Count; k += 3)
                    {
                        var q = rv.points[k];
                        float limit = road.width * 0.5f + (k < rv.width.Count ? rv.width[k] * 0.5f : 3f) + 4f;
                        for (int j = 0; j < p.Count; j += 2)
                        {
                            float dx = p[j][0] - q[0], dz = p[j][1] - q[1], d = MathF.Sqrt(dx * dx + dz * dz);
                            if (d < limit && d < closest && !NearBridge(q[0], q[1])) { closest = d; at = q; }
                        }
                    }
                    // a short touch is a crossing; only report a stretch alongside
                    if (at != null && closest > 0.5f && RunAlongside(rv, road) > 30f)
                        Add($"River {rv.name}: runs within {closest:0} m of road {road.name}", at[0], at[1]);
                }
            Log.Info($"world checks: {checks.Count} (of which {r.warnings.Count} from Bards' generator)");
            foreach (var c in checks) Log.Info("world check: " + c.Text);
        }

        static float Dist2(float[] a, float[] b) => (a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]);

        static float RunAlongside(RiverSpec rv, RoadSpec road)
        {
            float run = 0;
            for (int k = 1; k < rv.points.Count; k++)
            {
                var q = rv.points[k];
                float limit = road.width * 0.5f + (k < rv.width.Count ? rv.width[k] * 0.5f : 3f) + 4f;
                bool near = false;
                foreach (var p in road.profile) { float dx = p[0] - q[0], dz = p[1] - q[1]; if (dx * dx + dz * dz < limit * limit) { near = true; break; } }
                if (near) run += Vector2.Distance(new Vector2(q[0], q[1]), new Vector2(rv.points[k - 1][0], rv.points[k - 1][1]));
            }
            return run;
        }

        static float SegmentDistance(float x, float z, float ax, float az, float bx, float bz)
        {
            float dx = bx - ax, dz = bz - az, l2 = dx * dx + dz * dz;
            float t = l2 > 0 ? Math.Clamp(((x - ax) * dx + (z - az) * dz) / l2, 0, 1) : 0;
            float px = ax + dx * t - x, pz = az + dz * t - z;
            return MathF.Sqrt(px * px + pz * pz);
        }

        static void ChecksSection()
        {
            ImGui.Separator();
            string head = checksReady ? $"Checks ({checks.Count})###checks" : "Checks###checks";
            if (openChecks) { ImGui.SetNextItemOpen(true); openChecks = false; }
            if (!ImGui.CollapsingHeader(head)) return;
            ImGui.Checkbox("Road grades in the scene", ref showGrades);
            if (!checksReady) { ImGui.TextDisabled("Regenerate to check the world"); return; }
            if (checks.Count == 0) { ImGui.TextDisabled("Nothing to report"); return; }
            if (ImGui.BeginChild("##checks", new NV2(0, Math.Min(220, 24 * checks.Count + 8) * EditorApp.Scale)))
            {
                for (int i = 0; i < checks.Count; i++)
                {
                    var c = checks[i];
                    ImGui.PushID(i);
                    if (c.HasAt) { if (ImGui.SmallButton("Show")) EditorApp.LookAt(c.At, 60f); ImGui.SameLine(); }
                    ImGui.TextWrapped(c.Shown);
                    ImGui.PopID();
                }
            }
            ImGui.EndChild();
        }

        /// <summary>Each road's surface coloured by its grade against its limit (green → amber → red).</summary>
        static void DrawGrades(ImDrawListPtr dl)
        {
            if (!showGrades || lastWorld == null) return;
            var cam = Camera.main ? Camera.main.transform.position : Vector3.zero;
            float s = EditorApp.Scale;
            foreach (var road in lastWorld.ops.roads)
            {
                var p = road.profile;
                if (p == null) continue;
                for (int k = 4; k < p.Count; k += 2)
                {
                    float dx = p[k][0] - p[k - 4][0], dz = p[k][1] - p[k - 4][1], run = MathF.Sqrt(dx * dx + dz * dz);
                    if (run < 2f) continue;
                    float cx = p[k][0] - cam.x, cz = p[k][1] - cam.z;
                    if (cx * cx + cz * cz > 900f * 900f) continue;
                    float g = MathF.Abs(p[k][2] - p[k - 4][2]) / run / Math.Max(0.01f, road.maxGrade);
                    uint col = g > 1.05f ? 0xFF3030FFu : g > 0.75f ? 0xFF20B0FFu : 0xFF50D050u;
                    if (!EditorApp.WorldToScreen(new Vector3(p[k - 2][0], p[k - 2][2] + 0.3f, p[k - 2][1]), out gradeLine[0])) continue;
                    if (!EditorApp.WorldToScreen(new Vector3(p[k][0], p[k][2] + 0.3f, p[k][1]), out gradeLine[1])) continue;
                    dl.AddLine(gradeLine[0], gradeLine[1], col, (g > 1.05f ? 4f : 2.5f) * s);
                }
            }
        }
    }
}
