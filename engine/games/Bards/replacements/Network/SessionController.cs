using System;
using Kettle;
using Kettle.Net;

// Bards' SessionController, rewritten for Kettle (a clean rewrite: the original signs in to Unity Services and makes
// Relay rooms through Unity's Multiplayer service).
// Owns the multiplayer session's life: creating a room (this machine hosts; the room code is its LAN address and
// port, Kettle's RoomCode), joining one by code, playing offline (the game scene with no session at all: the
// PlayerSpawner places one plain player), and going back to the menu. Kept across scene loads. UI reads Phase,
// JoinCode and Error, and draws again on Changed.
//
// What changed from the Unity version, and why:
// - No Unity Services sign-in, Relay or session service. Where the game runs with Steam, the player sets Steam as the
//   manager's transport: a room is a Steam lobby holding its six-character code, reached over Steam's relay (over the
//   internet, no ports). Without Steam a room's code is its LAN address and port (Kettle's RoomCode). Same codes, same
//   six-letter field either way.
// - Joining counts as connected once the host's room has arrived (Unity's session reported it as the join started).
// - Hosting and joining start at once, so there's no async flow; a failure comes back as the session's reason.
// - The editor-only auto-host (Play pressed in another scene) is gone: Kettle has no play mode.
// - The object keeps itself across scene loads (DontDestroyOnLoad); NGO used to keep its NetworkManager object.
public class SessionController : Behaviour
{
    // Idle = in the menu, nothing running. Solo = playing offline with no session.
    public enum SessionPhase { Idle, Creating, Joining, Connected, Solo }

    [Tooltip("Most players a room will accept, including the host.")]
    [SerializeField, Min(2), Engineering] int maxPlayers = 8;

    static SessionController instance;
    NetworkManager hooked;
    bool ending;

    public SessionPhase Phase { get; private set; } = SessionPhase.Idle;

    // shareable room code once connected; null otherwise
    public string JoinCode { get; private set; }

    // JoinCode the way people read it out: "ABC DEF"; null when there is no room
    public string DisplayCode =>
        string.IsNullOrEmpty(JoinCode) || JoinCode.Length <= 3
            ? JoinCode
            : $"{JoinCode.Substring(0, 3)} {JoinCode.Substring(3)}";

    // last failure message; cleared when a new attempt starts
    public string Error { get; private set; }

    // raised whenever Phase, JoinCode or Error change
    public event Action Changed;

    // the scene this host loaded for the room, or the scene being played solo; null when idle or a client
    public string HostedScene { get; private set; }

    // Loads the game scene with no session: networking never starts, so every networked script runs its unspawned
    // path and PlayerSpawner places one plain player. Leave() returns to the menu as usual.
    public void PlayOffline(string gameScene = null)
    {
        if (Phase != SessionPhase.Idle) return;
        HostedScene = string.IsNullOrEmpty(gameScene) ? GameScenes.Game : gameScene;
        SetState(SessionPhase.Solo, null);
        SceneManager.LoadScene(HostedScene, LoadSceneMode.Single);
    }

    // Hosts a room and loads the game scene, or another scene if given.
    public void CreateRoom(string gameScene = null)
    {
        if (Phase != SessionPhase.Idle) return;
        var manager = Manager();
        if (manager == null) { SetState(SessionPhase.Idle, UiText.Current.disconnected); return; }
        SetState(SessionPhase.Creating, null);
        string scene = string.IsNullOrEmpty(gameScene) ? GameScenes.Game : gameScene;
        manager.Port = RoomCode.DefaultPort;
        if (!manager.HostRoom(maxPlayers))
        {
            EndSession(manager.DisconnectReason);
            return;
        }
        // a LAN room's code is known at once; a Steam room's once its lobby opens (Update shows it then)
        JoinCode = manager.RoomCode;
        HostedScene = scene;
        SetState(SessionPhase.Connected, null);
        // players who join later are brought to this scene by the session
        manager.SceneManager.LoadScene(scene, LoadSceneMode.Single);
    }

    public void JoinRoom(string code)
    {
        if (Phase != SessionPhase.Idle) return;
        // codes are shown as "ABC DEF"; people may type or paste the space
        code = code == null ? "" : code.Replace(" ", "").Trim().ToUpperInvariant();
        var manager = Manager();
        // without Steam a code must be a LAN code; through Steam the lobby search says whether the room is there
        if (code.Length == 0 || (manager?.Transport == null && !RoomCode.TryDecode(code, out _, out _)))
        {
            SetState(SessionPhase.Idle, UiText.Current.enterRoomCode);
            return;
        }
        if (manager == null) { SetState(SessionPhase.Idle, UiText.Current.disconnected); return; }
        JoinCode = code;
        SetState(SessionPhase.Joining, null);
        if (!manager.JoinRoom(code)) EndSession(manager.DisconnectReason);
    }

    public void Leave()
    {
        if (Phase == SessionPhase.Idle) return;
        EndSession(null);
    }

    // drops a stale failure message (the menu calls this when the player moves to another screen)
    public void ClearError()
    {
        if (Error == null) return;
        Error = null;
        Changed?.Invoke();
    }

    protected override void Awake()
    {
        // coming back to the menu brings the scene's copy again: the first one stays
        if (instance != null && instance != this && !instance.isDestroyed) { Destroy(entity); return; }
        instance = this;
        DontDestroyOnLoad(entity);
    }

    protected override void OnEnable() => Manager();

    // a Steam room's code arrives once its lobby opens: show it then
    protected override void Update()
    {
        if (Phase == SessionPhase.Connected && JoinCode == null && hooked?.RoomCode is { Length: > 0 } code)
        {
            JoinCode = code;
            Changed?.Invoke();
        }
    }

    protected override void OnDisable()
    {
        if (hooked == null) return;
        hooked.OnClientConnectedCallback -= OnClientConnected;
        hooked.OnClientStopped -= OnClientStopped;
        hooked = null;
    }

    protected override void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    // the running game's manager, listened to once
    NetworkManager Manager()
    {
        var manager = NetworkManager.Singleton;
        if (manager != null && hooked != manager)
        {
            OnDisable();
            hooked = manager;
            manager.OnClientConnectedCallback += OnClientConnected;
            manager.OnClientStopped += OnClientStopped;
        }
        return manager;
    }

    void OnClientConnected(ulong clientId)
    {
        if (Phase == SessionPhase.Joining && hooked != null && clientId == hooked.LocalClientId) SetState(SessionPhase.Connected, null);
    }

    void OnClientStopped(bool wasHost)
    {
        if (ending || Phase == SessionPhase.Idle) return;
        EndSession(wasHost ? null : UiText.Current.disconnected);
    }

    // The one way down, for leaving, a lost connection and a failed attempt: stops the session if it's still up and
    // goes back to the menu scene. An error shows on the menu.
    void EndSession(string error)
    {
        ending = true;
        try
        {
            var manager = NetworkManager.Singleton;
            if (manager != null && manager.IsListening) manager.Shutdown();
        }
        finally { ending = false; }

        JoinCode = null;
        HostedScene = null;
        SetState(SessionPhase.Idle, string.IsNullOrEmpty(error) ? null : error);

        if (SceneManager.GetActiveScene()?.name != GameScenes.Menu)
            SceneManager.LoadScene(GameScenes.Menu);
    }

    void SetState(SessionPhase phase, string error)
    {
        Phase = phase;
        Error = error;
        Changed?.Invoke();
    }
}
