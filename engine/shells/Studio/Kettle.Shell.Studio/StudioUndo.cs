using Kettle.Kernel;

namespace Kettle.Shells.Studio;

/// <summary>Ctrl Z undoes your own changes only, newest first (docs/EditorLook.md, "Undo when editing together"):
/// an agent's or a script's changes made since stay. When one of them had changed the same thing, yours is put back
/// all the same and a toast says who had; Ctrl Shift Z puts theirs back.</summary>
public sealed partial class StudioShell
{
    const string SinceMark = " had changed it since";

    // ---- a shared session's Play and Stop: the session client runs them on every member's kernel; the editor says who ----

    SessionClient playSession;
    Action<string, string, string> onPlay;

    /// <summary>Follows the session this kernel is in (call each frame; cheap when nothing changed).</summary>
    void FollowSessionPlay()
    {
        if (ReferenceEquals(k.Session, playSession)) return;
        if (playSession != null) playSession.PlayChanged -= onPlay;
        playSession = k.Session;
        onPlay ??= SessionPlay;
        if (playSession != null) playSession.PlayChanged += onPlay;
    }

    void SessionPlay(string action, string by, string previous)
    {
        if (by == null || by == playSession?.Name) return;   // yours: the run control shows it
        switch (action)
        {
            case "run": Toasts.Say(by + " played " + FocusChrome.SceneTitle(k.ActiveScene)); break;
            case "halt": Toasts.Say(by + " stopped " + FocusChrome.SceneTitle(k.ActiveScene)); break;
        }
    }

    /// <summary>Undo (or redo) your newest change; says so when someone had changed the same thing since.</summary>
    public void UndoMine(bool redo)
    {
        if (!Commands.Send(redo ? "redo mine" : "undo mine")) return;
        SayChangedSince(Commands.LastAnswer);
    }

    /// <summary>A message from the shared session (the host passes each on): the server's note after your
    /// <c>undo mine</c> over someone's later change ("label · bo had changed it since") is said as the local one is, and
    /// news of the link itself (lost, quiet, back, the host restarted) is said as it is.</summary>
    public void Heard(string message)
    {
        if (SessionClient.AboutTheLink(message)) { Toasts.Say(message); return; }
        SayChangedSince(message);
    }

    void SayChangedSince(string a)
    {
        int at = a?.IndexOf(SinceMark, StringComparison.Ordinal) ?? -1;
        if (at <= 0) return;
        int from = a.LastIndexOf(" · ", at, StringComparison.Ordinal);
        string who = from < 0 ? "Someone" : a[(from + 3)..at];
        string text = $"{char.ToUpperInvariant(who[0])}{who[1..]}{SinceMark} · Ctrl Shift Z puts theirs back";
        if (Toasts.Latest != text) Toasts.Say(text);
    }
}
