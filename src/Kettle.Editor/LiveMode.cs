using System;
using System.Numerics;
using ImGuiNET;
using Kettle.Compat.Editing;
using UnityEngine;
using Vector2 = System.Numerics.Vector2;
using Vector3 = UnityEngine.Vector3;

namespace Kettle.Editor
{
    // E8, live mode's overlays (docs/EditorLook.md "Live mode"): while you talk (push-to-talk held, or always listening)
    // your words appear as you say them above the tools, then what was understood and what happened; what you're
    // pointing at is outlined in live green with a ring where the pointer meets it, and its name beside it, so "this"
    // and "here" are never a guess; a job starting brings the Jobs panel up. "No, back" undoes (Intents).
    public static partial class EditorApp
    {
        static GameObject livePointed;
        static Vector3 livePoint;
        static bool liveHasPoint, liveInstalled;
        static int livePointFrame, liveActiveJobs;
        static float liveUntil, liveAnswerAt;
        static string liveHeard, liveAnswer;
        static bool liveOk;

        /// <summary>Talking now, or just finished (the caption lingers a few seconds after an answer).</summary>
        static bool LiveOn => Voice.Provider != null && (Voice.Listening || Voice.Mode == VoiceMode.AlwaysListening) || Time.realtimeSinceStartup < liveUntil;

        static void InstallLive()
        {
            if (liveInstalled) return;
            liveInstalled = true;
            Voice.Answered += (who, sentence, cmd, answer) =>
            {
                if (who == "typed") return;   // the command bar answers typed lines itself
                liveHeard = "“" + sentence + "”";
                liveOk = !answer.StartsWith(Commands.No);
                liveAnswer = liveOk ? answer : answer.Substring(Commands.No.Length);
                if (liveAnswer.Length > 72) liveAnswer = liveAnswer.Substring(0, 70) + "…";
                liveAnswerAt = Time.realtimeSinceStartup;
                liveUntil = liveAnswerAt + 5f;
            };
        }

        /// <summary>Each Edit frame: what's pointed at (every few frames: one ray), and jobs that start.</summary>
        static void UpdateLive()
        {
            if (LiveOn && EditContext.HasPointer)
            {
                if (Time.frameCount - livePointFrame >= 4)
                {
                    livePointFrame = Time.frameCount;
                    // the ring where the pointer meets the world; the outline on what "that one" would mean (the same pick)
                    liveHasPoint = EditContext.PointedAt(out livePoint, out _);
                    livePointed = EditContext.Hovered;
                    if (livePointed && IsBackdrop(livePointed)) livePointed = null;
                }
            }
            else { livePointed = null; liveHasPoint = false; }

            // a job starting brings its panel up (once; closing it keeps it closed until the next one)
            int active = 0;
            var jobs = Jobs.List;
            for (int i = 0; i < jobs.Count; i++) if (jobs[i].Active) active++;
            if (active > liveActiveJobs && !showJobs && Offers("Jobs")) { showJobs = true; Log.Info("editor: a job started, showing Jobs"); }
            liveActiveJobs = active;
        }

        /// <summary>The ground and the sky aren't "that": pointing at them gives a place, not an object.</summary>
        static bool IsBackdrop(GameObject go) => go.GetComponent<Terrain>() != null || go.GetComponent<Renderer>() is Renderer r && PickBounds(r).extents.sqrMagnitude > 250000f;

        /// <summary>The ring where the pointer meets the world, and the name of what's under it (behind the panels).</summary>
        static void LivePointer()
        {
            if (!liveHasPoint) return;
            var t = Theme.Current;
            var dl = ImGui.GetBackgroundDrawList();
            float s = Scale;
            // a 0.6 m ring lying on the ground, drawn in perspective
            Span<Vector2> ring = stackalloc Vector2[32];
            int n = 0;
            for (int i = 0; i < ring.Length; i++)
            {
                float a = i * Mathf.PI * 2 / ring.Length;
                if (!Project(livePoint + new Vector3(Mathf.Cos(a) * 0.6f, 0.03f, Mathf.Sin(a) * 0.6f), out var p)) { n = 0; break; }
                ring[n++] = p;
            }
            uint live = Theme.U32(t.Live), shade = Theme.U32(Theme.WithAlpha(t.Shadow, 0.5f));
            for (int i = 0; i < n; i++)
            {
                var a = ring[i]; var b = ring[(i + 1) % n];
                dl.AddLine(a + new Vector2(0, 1.5f * s), b + new Vector2(0, 1.5f * s), shade, 3f * s);
                dl.AddLine(a, b, live, 2f * s);
            }
            if (!Project(livePoint, out var c)) return;
            dl.AddCircleFilled(c, 3f * s, live);
            if (!livePointed) return;
            // the name, as you'd say it
            string name = livePointed.name;
            var size = ImGui.CalcTextSize(name);
            var at = c + new Vector2(14 * s, -size.Y - 12 * s);
            dl.AddRectFilled(at - new Vector2(8, 4) * s, at + size + new Vector2(8, 4) * s, Theme.U32(Theme.WithAlpha(t.PanelSolid, 0.85f)), (size.Y + 8 * s) * 0.5f);
            dl.AddText(at, Theme.U32(t.Text), name);
        }

        /// <summary>The words as you say them, then what was understood and what happened: above the tools.</summary>
        static bool LiveCaption()
        {
            if (!LiveOn) return false;
            var io = ImGui.GetIO();
            var t = Theme.Current;
            float s = Scale, now = Time.realtimeSinceStartup;
            bool hearing = Voice.Listening && !string.IsNullOrEmpty(Voice.Partial);
            bool answered = liveAnswer != null && now - liveAnswerAt < 5f;
            string said = hearing ? Voice.Partial : answered ? liveHeard : Voice.Listening ? "Listening…" : Voice.Mode == VoiceMode.AlwaysListening ? "Listening — say what you'd like" : null;
            if (said == null) return false;
            string reply = !hearing && answered ? liveAnswer : null;
            float a = answered && !hearing && !Voice.Listening ? Mathf.Clamp01((liveAnswerAt + 5f - now) / 0.6f) : 1f;
            var dl = ImGui.GetForegroundDrawList();
            var ss = ImGui.CalcTextSize(said);
            var rs = reply != null ? ImGui.CalcTextSize(reply) : Vector2.Zero;
            float w = Math.Max(ss.X, rs.X) + 26 * s, lh = ImGui.GetTextLineHeightWithSpacing();
            float h = (reply != null ? lh * 2 : lh) + 14 * s;
            var max = new Vector2((io.DisplaySize.X + w) * 0.5f + 9 * s, io.DisplaySize.Y - (20 + 54 + 14) * s);
            var min = new Vector2(max.X - w - 18 * s, max.Y - h);
            dl.AddRectFilled(min, max, Theme.U32(Theme.WithAlpha(t.PanelSolid, 0.88f * a)), 14 * s);
            // the dot breathes while listening
            float pulse = Voice.Listening ? 0.6f + 0.4f * MathF.Sin(now * 6f) : 1f;
            var dot = new Vector2(min.X + 16 * s, min.Y + 7 * s + lh * 0.5f);
            dl.AddCircleFilled(dot, 4.5f * s, Theme.U32(Theme.WithAlpha(t.Live, pulse * a)));
            var tp = new Vector2(min.X + 28 * s, min.Y + 7 * s + (lh - ss.Y) * 0.5f);
            dl.AddText(tp, Theme.U32(Theme.WithAlpha(hearing ? t.Text : t.TextDim, a)), said);
            if (reply != null)
                dl.AddText(tp + new Vector2(0, lh), Theme.U32(Theme.WithAlpha(liveOk ? t.Text : t.Waiting, a)), reply);
            return true;
        }
    }
}
