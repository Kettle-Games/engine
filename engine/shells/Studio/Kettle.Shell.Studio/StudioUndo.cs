using Kettle.Kernel;

namespace Kettle.Shells.Studio;

/// <summary>Ctrl Z undoes your own changes only, newest first (docs/EditorLook.md, "Undo when editing together"):
/// an agent's or a script's changes made since stay. When one of them had changed the same thing, yours is put back
/// all the same and a toast says who had; Ctrl Shift Z puts theirs back.</summary>
public sealed partial class StudioShell
{
    const string SinceMark = " had changed it since";

    /// <summary>Your newest change when you last restarted (-1: no restart to go back from).</summary>
    long mineAtRestart = -1;

    /// <summary>Restarts the scene, remembering the world just before: the toast offers Back to before, and so does
    /// Ctrl Z until you change something.</summary>
    public void Restart()
    {
        if (!Commands.Send("restart scene")) return;
        mineAtRestart = k.NewestMine()?.Seq ?? 0;
        if (k.Live?.CanGoBack == true)
            Toasts.Offer($"Restarted {FocusChrome.SceneTitle(k.ActiveScene)} (it was at frame {k.Live.BeforeFrame})", "Back to before", "back to before");
    }

    /// <summary>Undo (or redo) your newest change; says so when someone had changed the same thing since. Right after
    /// a restart (nothing of yours changed since), undo is Back to before.</summary>
    public void UndoMine(bool redo)
    {
        if (!redo && mineAtRestart >= 0 && k.Live?.CanGoBack == true && (k.NewestMine()?.Seq ?? 0) == mineAtRestart)
        {
            mineAtRestart = -1;
            if (Commands.Send("back to before")) Toasts.Say(char.ToUpperInvariant(Commands.LastAnswer[0]) + Commands.LastAnswer[1..]);
            return;
        }
        mineAtRestart = -1;
        if (!Commands.Send(redo ? "redo mine" : "undo mine")) return;
        string a = Commands.LastAnswer;
        int at = a.IndexOf(SinceMark, StringComparison.Ordinal);
        if (at < 0) return;
        int from = a.LastIndexOf(" · ", at, StringComparison.Ordinal);
        string who = from < 0 ? "Someone" : a[(from + 3)..at];
        Toasts.Say($"{char.ToUpperInvariant(who[0])}{who[1..]}{SinceMark} · Ctrl Shift Z puts theirs back");
    }
}
