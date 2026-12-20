using Kettle.Kernel;

namespace Kettle.Shells.Studio;

/// <summary>Ctrl Z undoes your own changes only, newest first (docs/EditorLook.md, "Undo when editing together"):
/// an agent's or a script's changes made since stay. When one of them had changed the same thing, yours is put back
/// all the same and a toast says who had; Ctrl Shift Z puts theirs back.</summary>
public sealed partial class StudioShell
{
    const string SinceMark = " had changed it since";

    /// <summary>Someone restarted the shared session's world (the editor itself has no Restart: Stop, then Play).</summary>
    void SayRestarted(string by) =>
        Toasts.Say($"{(by == null ? "Restarted" : by + " restarted")} {FocusChrome.SceneTitle(k.ActiveScene)}");

    // ---- a shared session's restart: everyone's world follows ----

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
        if (k.Live == null) return;
        string who = by == playSession?.Name ? null : by;
        switch (action)
        {
            case "restart":
                if (k.RunHere("restart scene", Who.Peer).Ok) SayRestarted(who);
                break;
        }
    }

    /// <summary>Undo (or redo) your newest change; says so when someone had changed the same thing since.</summary>
    public void UndoMine(bool redo)
    {
        if (!Commands.Send(redo ? "redo mine" : "undo mine")) return;
        SayChangedSince(Commands.LastAnswer);
    }

    /// <summary>A message from the shared session (the host passes each on): the server's note after your
    /// <c>undo mine</c> over someone's later change ("label · bo had changed it since") is said as the local one is.</summary>
    public void Heard(string message) => SayChangedSince(message);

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
