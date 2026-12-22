using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>What changed, in pictures (goal 9): History's "since the last checkpoint" row, and the window its Pictures
/// button (or Ctrl K, Show changes) opens over the middle: each changed scene's BEFORE and AFTER side by side, since
/// the last checkpoint, incoming (fetched when asked) or the conflicts. Git's state comes from the changes panel.</summary>
public sealed partial class StudioShell
{
    /// <summary>The changes window, open over the game.</summary>
    public bool ChangesOpen;

    static readonly string[] ChangeKinds = { "since", "incoming", "conflicts" };
    static readonly string[] ChangeKindNames = { "Since the last checkpoint", "Incoming", "Conflicts" };
    static readonly string[] ChangeKindIds = { "changes since", "changes incoming", "changes conflicts" };
    string checkpointLine;
    int checkpointLineCount = -1, checkpointLineConflicts = -1;

    /// <summary>History's line: "3 changes since the last checkpoint" (and the conflicts), or null without git.</summary>
    string CheckpointLine()
    {
        changesPanel.Poll();
        if (!changesPanel.HasGit) return null;
        int n = changesPanel.ChangeCount, conflicts = changesPanel.ConflictCount;
        if (n != checkpointLineCount || conflicts != checkpointLineConflicts)
        {
            checkpointLineCount = n; checkpointLineConflicts = conflicts;
            checkpointLine = conflicts > 0 ? $"{conflicts} conflict{(conflicts == 1 ? "" : "s")} to settle"
                : n == 0 ? "Nothing changed since the last checkpoint"
                : $"{n} change{(n == 1 ? "" : "s")} since the last checkpoint";
        }
        return checkpointLine;
    }

    /// <summary>Opens the changes window: the conflicts when there are some, else what changed since the last checkpoint.</summary>
    public void OpenChanges(string kind = null)
    {
        changesPanel.Poll();
        Showing = Menu.None;
        ToggleConsole(false);
        ChangesOpen = true;
        changesPanel.ShowPictures(kind ?? (changesPanel.ConflictCount > 0 ? "conflicts" : "since"));
    }

    public void CloseChanges() { ChangesOpen = false; changesPanel.ClosePictures(); }

    /// <summary>The changes window over the middle, the game dimmed behind it (the console's frame).</summary>
    void ChangesWindow(in ShellInput input)
    {
        var c = ui.Canvas;
        // under the run pill (its Editor | Game row stays clear), as tall as the pictures, above the tool pill
        const float pad = 14, headH = 34, top = 12 + 83 + 12;
        float w = MathF.Min(MathF.Round(screenW * 0.675f), 2 * 512 + 3 * Theme.Gap + 2 * pad + 12);
        float want = 12 + headH + 14 + MathF.Max(changesPanel.PicturesHeight(w - 2 * pad - 12), 40) + 14;
        float h = MathF.Min(want, screenH - top - 72);
        var r = new Rect(MathF.Round((screenW - w) / 2), top, w, MathF.Round(h));
        c.Fill(new Rect(0, 0, screenW, screenH), new Color(0, 0, 0, 0.18f));
        ui.Panel(r, 22);
        ui.Place("changes", r);
        ui.Over(r);
        var was = c.ClipWithin(r);
        var head = new Rect(r.X + pad, r.Y + 12, r.W - 2 * pad, headH);
        Icons.Draw(c, Icon.History, new Vector2(head.X + 12, head.Center.Y), 16, Theme.Text);
        c.Text(head.X + 26, ui.TextY(head, TextSize.LargeBold), "Changes", Theme.Text, TextSize.LargeBold);
        var close = new Rect(head.Right - 64, head.Y + 3, 64, headH - 6);
        ui.Place("changes close", close);
        if (close.Contains(input.Pointer)) c.RoundFill(close, 9, FocusChrome.HoverFill);
        Icons.Draw(c, Icon.Close, new Vector2(close.X + 14, close.Center.Y), 14, Theme.Text);
        FocusChrome.KeyChip(c, close.X + 28, close.Center.Y, "Esc", Theme.Text, new Color(1, 1, 1, 0.14f));
        bool closed = ui.Clicked(close);
        // which changes: since the last checkpoint, incoming (fetches), the conflicts
        float x = head.X + 118;
        for (int i = 0; i < ChangeKinds.Length; i++)
        {
            float bw = MathF.Ceiling(c.Measure(ChangeKindNames[i], TextSize.Small)) + 24;
            if (ToastButton(new Rect(x, head.Y + 4, bw, 26), ChangeKindNames[i], ChangeKindIds[i], changesPanel.PicturesKind == ChangeKinds[i], input))
                changesPanel.ShowPictures(ChangeKinds[i]);
            x += bw + 6;
        }
        var body = new Rect(r.X + pad + 6, head.Bottom + 14, r.W - 2 * pad - 12, r.Bottom - 14 - (head.Bottom + 14));
        changesPanel.DrawPictures(ui, body, closeButton: false, heading: false);
        c.Clip(was);
        if (closed) CloseChanges();
    }
}
