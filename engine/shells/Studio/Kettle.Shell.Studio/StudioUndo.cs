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
    /// Ctrl Z until you change something. In a shared session the restart is the session's (everyone's world
    /// restarts, and the toast comes when the session says so).</summary>
    public void Restart()
    {
        if (!Running) return;   // Stop and Play in one: only while running
        mineAtRestart = k.NewestMine()?.Seq ?? 0;
        if (k.Session is { Connected: true } session) { session.Restart(); return; }
        if (!Commands.Send("restart scene")) return;
        OfferBack(null);
    }

    Action backToBefore;
    void OfferBack(string by)
    {
        if (k.Live?.CanGoBack != true) return;
        backToBefore ??= BackToBefore;
        string who = by == null ? "Restarted" : by + " restarted";
        Toasts.Offer($"{who} {FocusChrome.SceneTitle(k.ActiveScene)} (it was at frame {k.Live.BeforeFrame})", "Back to before", backToBefore,
            by == null ? Who.Mouse : Who.Peer);
    }

    /// <summary>Back to the world from before the last restart: everyone's, through the session, when shared.</summary>
    public void BackToBefore()
    {
        mineAtRestart = -1;
        if (k.Session is { Connected: true } session) { session.BackToBeforeRestart(); return; }
        if (Commands.Send("back to before")) Toasts.Say(char.ToUpperInvariant(Commands.LastAnswer[0]) + Commands.LastAnswer[1..]);
    }

    // ---- a shared session's Restart and Back to before: everyone's world follows ----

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
                if (k.RunHere("restart scene", Who.Peer).Ok) OfferBack(who);
                break;
            case "back":
                var a = k.RunHere("back to before", Who.Peer);
                if (a.Ok) Toasts.Say((who == null ? "Back" : who + ": back") + " to before the restart");
                break;
        }
    }

    /// <summary>Undo (or redo) your newest change; says so when someone had changed the same thing since. Right after
    /// a restart (nothing of yours changed since), undo is Back to before.</summary>
    public void UndoMine(bool redo)
    {
        if (!redo && mineAtRestart >= 0 && k.Live?.CanGoBack == true && (k.NewestMine()?.Seq ?? 0) == mineAtRestart)
        {
            BackToBefore();
            return;
        }
        mineAtRestart = -1;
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
