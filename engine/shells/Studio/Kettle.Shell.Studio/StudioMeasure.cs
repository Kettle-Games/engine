using System.Diagnostics;
using System.Globalization;
using Kettle.UI;

namespace Kettle.Shells.Studio;

/// <summary>Measure without the editor (docs/EditorLook.md, "Glass you can always read"): the editor hides itself
/// for a moment, the game's own frame time is measured, and a toast compares it with the frames just before,
/// editor and all. Frame times are the wall-clock gaps between frames (render and present included).</summary>
public sealed partial class StudioShell
{
    const int MeasureFrames = 60, MeasureSettle = 6;
    readonly float[] withEditor = new float[MeasureFrames];
    int withCount, withNext;
    long lastFrameTick;
    float lastFrameMs;
    int measureLeft = -1;
    double aloneSum; int aloneCount;

    /// <summary>Hiding the editor to measure the game alone.</summary>
    public bool Measuring => measureLeft >= 0;
    /// <summary>The last result: the game alone and with the editor, ms a frame (0: not measured yet).</summary>
    public float GameAloneMs { get; private set; }
    public float WithEditorMs { get; private set; }

    /// <summary>Times this frame against the last (call once a frame, first).</summary>
    void TimeFrame()
    {
        long now = Stopwatch.GetTimestamp();
        lastFrameMs = lastFrameTick == 0 ? 0 : (float)((now - lastFrameTick) * 1000.0 / Stopwatch.Frequency);
        lastFrameTick = now;
        if (lastFrameMs <= 0) return;
        if (Measuring)
        {
            if (measureLeft < MeasureFrames) { aloneSum += lastFrameMs; aloneCount++; }
            return;
        }
        withEditor[withNext] = lastFrameMs;
        withNext = (withNext + 1) % MeasureFrames;
        withCount = Math.Min(withCount + 1, MeasureFrames);
    }

    /// <summary>Starts a measurement: the editor hides for about a second.</summary>
    public void MeasureWithoutEditor()
    {
        if (Measuring) return;
        measureLeft = MeasureFrames + MeasureSettle;
        aloneSum = 0; aloneCount = 0;
        Showing = Menu.None;
    }

    /// <summary>While measuring: nothing of the editor is drawn; Esc stops early. Returns true while it runs.</summary>
    bool MeasureFrame(in ShellInput input)
    {
        if (!Measuring) return false;
        if (input.Key(ShellKeys.Escape)) { measureLeft = -1; Toasts.Say("Measuring stopped"); return false; }
        if (--measureLeft >= 0) return true;
        float with = 0;
        for (int i = 0; i < withCount; i++) with += withEditor[i];
        with = withCount > 0 ? with / withCount : 0;
        float alone = aloneCount > 0 ? (float)(aloneSum / aloneCount) : 0;
        GameAloneMs = alone; WithEditorMs = with;
        string Ms(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        Toasts.Say(with > 0
            ? $"The game alone: {Ms(alone)} ms a frame · with the editor {Ms(with)} ms (the editor {Ms(MathF.Max(0, with - alone))} ms)"
            : $"The game alone: {Ms(alone)} ms a frame");
        return false;
    }
}
