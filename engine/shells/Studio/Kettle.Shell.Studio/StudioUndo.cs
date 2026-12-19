using Kettle.Kernel;

namespace Kettle.Shells.Studio;

/// <summary>Ctrl Z undoes your own changes only, newest first (docs/EditorLook.md, "Undo when editing together"):
/// an agent's or a script's changes made since stay. When one of them had changed the same thing, yours is put back
/// all the same and a toast says who had; Ctrl Shift Z puts theirs back.</summary>
public sealed partial class StudioShell
{
    const string SinceMark = " had changed it since";

    /// <summary>Undo (or redo) your newest change; says so when someone had changed the same thing since.</summary>
    public void UndoMine(bool redo)
    {
        if (!Commands.Send(redo ? "redo mine" : "undo mine")) return;
        string a = Commands.LastAnswer;
        int at = a.IndexOf(SinceMark, StringComparison.Ordinal);
        if (at < 0) return;
        int from = a.LastIndexOf(" · ", at, StringComparison.Ordinal);
        string who = from < 0 ? "Someone" : a[(from + 3)..at];
        Toasts.Say($"{char.ToUpperInvariant(who[0])}{who[1..]}{SinceMark} · Ctrl Shift Z puts theirs back");
    }
}
