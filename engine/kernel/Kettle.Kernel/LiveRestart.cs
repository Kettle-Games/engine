namespace Kettle.Kernel;

/// <summary>Restart can be undone (docs/EditorLook.md, "Pause and Restart belong to the world"): every restart first
/// remembers the running world as it was (as a bookmark does), and <c>back to before</c> returns to it, with the
/// saved edits made since applied on top, so someone restarting mid-playtest costs nobody their run. Only the latest
/// restart is kept; going back uses it up.</summary>
public sealed partial class LiveBridge
{
    Bookmark before;

    /// <summary>Whether there is a world from before the last restart to go back to.</summary>
    public bool CanGoBack => before != null;
    /// <summary>The frame the world was at before the last restart (0: none).</summary>
    public long BeforeFrame => before?.Frame ?? 0;

    /// <summary>Remembers the running world just before a restart (nothing when no scene is running).</summary>
    internal void KeepBefore(Who who)
    {
        if (!Runtime.Scenes.Any()) { before = null; return; }
        before = Remember();
    }

    /// <summary>Back to the world from before the last restart. Returns the saved edits applied on top.</summary>
    public int BackToBefore(Who who)
    {
        var b = before ?? throw new CommandError("nothing to go back to: no restart since the game started (or already back)");
        before = null;
        int edits = JumpTo(b);
        Kernel.Playback(who, $"back to before the restart (frame {b.Frame})");
        return edits;
    }
}

public sealed partial class CommandText
{
    /// <summary><c>back to before</c>: undoes the last restart.</summary>
    Answer BackToBefore(Scanner s, Who who)
    {
        s.Word();
        if (s.Word() != "before") throw new CommandError("back to before (the last restart), or back <checkpoint>");
        s.End();
        var live = LiveOf();
        long frame = live.BeforeFrame;
        int edits = live.BackToBefore(who);
        return Answer.Yes($"back to before the restart (frame {frame}){(edits > 0 ? $" with {edits} saved edit{(edits == 1 ? "" : "s")} since" : "")}");
    }
}
