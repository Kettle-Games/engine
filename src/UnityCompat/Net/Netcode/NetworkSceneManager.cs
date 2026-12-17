using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Unity.Netcode
{
    public enum SceneEventType : byte { Load, Unload, Synchronize, ReSynchronize, LoadEventCompleted, UnloadEventCompleted, LoadComplete, UnloadComplete, SynchronizeComplete, ActiveSceneChanged, ObjectSceneChanged }
    public enum SceneEventProgressStatus { None, Started, SceneNotLoaded, SceneEventInProgress, InvalidSceneName, SceneFailedVerification, InternalNetcodeError, SceneManagementNotEnabled, ServerOnlyAction }

    public class SceneEvent
    {
        public AsyncOperation AsyncOperation;
        public SceneEventType SceneEventType;
        public LoadSceneMode LoadSceneMode;
        public string SceneName;
        public Scene Scene;
        public ulong ClientId;
        public List<ulong> ClientsThatCompleted;
        public List<ulong> ClientsThatTimedOut;
    }

    /// <summary>
    /// Server-driven scene switching: the server loads a scene and every client follows; in-scene NetworkObjects
    /// are spawned on the server and matched on clients by GlobalObjectIdHash. Late joiners are synchronized
    /// to the server's active scene. Events arrive through <see cref="OnSceneEvent"/> as in NGO.
    /// </summary>
    public class NetworkSceneManager
    {
        public delegate void SceneEventDelegate(SceneEvent sceneEvent);
        public delegate void OnLoadCompleteDelegateHandler(ulong clientId, string sceneName, LoadSceneMode loadSceneMode);
        public delegate void OnEventCompletedDelegateHandler(string sceneName, LoadSceneMode loadSceneMode, List<ulong> clientsCompleted, List<ulong> clientsTimedOut);
        public delegate void OnSynchronizeCompleteDelegateHandler(ulong clientId);
        public delegate bool VerifySceneBeforeLoadingDelegateHandler(int sceneIndex, string sceneName, LoadSceneMode loadSceneMode);

        public event SceneEventDelegate OnSceneEvent;
        public event OnLoadCompleteDelegateHandler OnLoadComplete;
        public event OnEventCompletedDelegateHandler OnLoadEventCompleted;
        public event OnSynchronizeCompleteDelegateHandler OnSynchronizeComplete;
        public VerifySceneBeforeLoadingDelegateHandler VerifySceneBeforeLoading;
        public bool ActiveSceneSynchronizationEnabled { get; set; }
        public LoadSceneMode ClientSynchronizationMode { get; private set; } = LoadSceneMode.Single;
        public void SetClientSynchronizationMode(LoadSceneMode mode) => ClientSynchronizationMode = mode;
        public void DisableValidationWarnings(bool disabled) { }

        readonly NetworkManager manager;
        internal NetworkSceneManager(NetworkManager manager) { this.manager = manager; }

        // ---- server: pending and in-progress loads ----
        internal string pendingScene;
        internal LoadSceneMode pendingMode;
        internal uint eventCounter;
        internal uint activeEventId;
        internal string activeScene;
        internal LoadSceneMode activeMode;
        internal readonly List<ulong> waitingFor = new List<ulong>();
        internal readonly List<ulong> completed = new List<ulong>();
        internal double activeStarted;
        internal bool loadInProgress;

        public SceneEventProgressStatus LoadScene(string sceneName, LoadSceneMode loadSceneMode)
        {
            if (!manager.IsListening || !manager.IsServer) { Kettle.Log.Error("[Netcode] Only the server can start a scene event."); return SceneEventProgressStatus.ServerOnlyAction; }
            if (!manager.NetworkConfig.EnableSceneManagement) return SceneEventProgressStatus.SceneManagementNotEnabled;
            if (pendingScene != null || loadInProgress) return SceneEventProgressStatus.SceneEventInProgress;
            if (string.IsNullOrEmpty(sceneName)) return SceneEventProgressStatus.InvalidSceneName;
            pendingScene = sceneName;
            pendingMode = loadSceneMode;
            return SceneEventProgressStatus.Started;
        }

        public SceneEventProgressStatus UnloadScene(Scene scene)
        {
            Kettle.Log.NotYet("NetworkSceneManager.UnloadScene");
            return SceneEventProgressStatus.InternalNetcodeError;
        }

        internal void Raise(SceneEventType type, string sceneName, LoadSceneMode mode, ulong clientId, List<ulong> completedList = null, List<ulong> timedOut = null)
        {
            var e = new SceneEvent
            {
                SceneEventType = type,
                SceneName = sceneName,
                LoadSceneMode = mode,
                ClientId = clientId,
                Scene = sceneName != null ? SceneManager.GetSceneByName(sceneName) : default,
                ClientsThatCompleted = completedList,
                ClientsThatTimedOut = timedOut,
            };
            try { OnSceneEvent?.Invoke(e); } catch (Exception ex) { Kettle.Log.Exception(ex, "NetworkSceneManager.OnSceneEvent"); }
            try
            {
                switch (type)
                {
                    case SceneEventType.LoadComplete: OnLoadComplete?.Invoke(clientId, sceneName, mode); break;
                    case SceneEventType.LoadEventCompleted: OnLoadEventCompleted?.Invoke(sceneName, mode, completedList, timedOut); break;
                    case SceneEventType.SynchronizeComplete: OnSynchronizeComplete?.Invoke(clientId); break;
                }
            }
            catch (Exception ex) { Kettle.Log.Exception(ex, "NetworkSceneManager." + type); }
        }
    }
}
