using System;
using UnityEngine.EventSystems;

namespace UnityEngine.InputSystem.UI
{
    /// <summary>Where InputSystemUIInputModule.Process sends pointer and navigation input. The UI's EventSystem
    /// implements it (raycast, enter/exit, press/click/drag, scroll, selection). All positions are Unity screen
    /// coordinates (pixels, origin bottom-left).</summary>
    public interface IKettlePointerSink
    {
        /// <summary>The pointer moved (also sent once when the module first runs).</summary>
        void PointerMove(Vector2 screenPosition, Vector2 delta);
        /// <summary>A mouse button went down / up. button: 0 left, 1 right, 2 middle.</summary>
        void PointerButton(int button, bool down, Vector2 screenPosition);
        /// <summary>Scroll this frame, in Unity UI units (notches × scrollDeltaPerTick, 6 by default; +y = away from the user).</summary>
        void Scroll(Vector2 screenPosition, Vector2 scrollDelta);
        /// <summary>A navigation step: one of (±1, 0) / (0, ±1), with the module's repeat delay / rate while held.</summary>
        void Move(Vector2 direction);
        void Submit();
        void Cancel();
    }

    public enum UIPointerBehavior { SingleMouseOrPenButMultiTouchAndTrack, SingleUnifiedPointer, AllPointersAsIs }

    /// <summary>Feeds actions (point, click, scroll, navigate, submit, cancel) into the UI. Kettle: <see cref="Process"/>
    /// reads the actions once per call and forwards edges to an <see cref="IKettlePointerSink"/> — the instance's
    /// <see cref="pointerSink"/>, else <see cref="DefaultSink"/>. The actions are enabled by AssignDefaultActions
    /// and on the first Process.</summary>
    public class InputSystemUIInputModule : BaseInputModule
    {
        public enum CursorLockBehavior { OutsideScreen, ScreenCenter }

        [SerializeField] InputActionAsset m_ActionsAsset;
        [SerializeField] InputActionReference m_PointAction;
        [SerializeField] InputActionReference m_MoveAction;
        [SerializeField] InputActionReference m_SubmitAction;
        [SerializeField] InputActionReference m_CancelAction;
        [SerializeField] InputActionReference m_LeftClickAction;
        [SerializeField] InputActionReference m_MiddleClickAction;
        [SerializeField] InputActionReference m_RightClickAction;
        [SerializeField] InputActionReference m_ScrollWheelAction;
        [SerializeField] InputActionReference m_TrackedDevicePositionAction;
        [SerializeField] InputActionReference m_TrackedDeviceOrientationAction;
        [SerializeField] bool m_DeselectOnBackgroundClick = true;
        [SerializeField] UIPointerBehavior m_PointerBehavior = UIPointerBehavior.SingleMouseOrPenButMultiTouchAndTrack;
        [SerializeField] CursorLockBehavior m_CursorLockBehavior = CursorLockBehavior.OutsideScreen;
        [SerializeField] float m_MoveRepeatDelay = 0.5f;
        [SerializeField] float m_MoveRepeatRate = 0.1f;
        [SerializeField] float m_ScrollDeltaPerTick = 6f;
        [SerializeField] GameObject m_XRTrackingOrigin;

        /// <summary>The sink every module without its own pointerSink uses (set by the engine's UI).</summary>
        public static IKettlePointerSink DefaultSink;
        public IKettlePointerSink pointerSink { get; set; }

        public InputActionAsset actionsAsset { get => m_ActionsAsset; set => m_ActionsAsset = value; }
        public InputActionReference point { get => m_PointAction; set => m_PointAction = value; }
        public InputActionReference move { get => m_MoveAction; set => m_MoveAction = value; }
        public InputActionReference submit { get => m_SubmitAction; set => m_SubmitAction = value; }
        public InputActionReference cancel { get => m_CancelAction; set => m_CancelAction = value; }
        public InputActionReference leftClick { get => m_LeftClickAction; set => m_LeftClickAction = value; }
        public InputActionReference middleClick { get => m_MiddleClickAction; set => m_MiddleClickAction = value; }
        public InputActionReference rightClick { get => m_RightClickAction; set => m_RightClickAction = value; }
        public InputActionReference scrollWheel { get => m_ScrollWheelAction; set => m_ScrollWheelAction = value; }
        public InputActionReference trackedDevicePosition { get => m_TrackedDevicePositionAction; set => m_TrackedDevicePositionAction = value; }
        public InputActionReference trackedDeviceOrientation { get => m_TrackedDeviceOrientationAction; set => m_TrackedDeviceOrientationAction = value; }
        public bool deselectOnBackgroundClick { get => m_DeselectOnBackgroundClick; set => m_DeselectOnBackgroundClick = value; }
        public UIPointerBehavior pointerBehavior { get => m_PointerBehavior; set => m_PointerBehavior = value; }
        public CursorLockBehavior cursorLockBehavior { get => m_CursorLockBehavior; set => m_CursorLockBehavior = value; }
        public float moveRepeatDelay { get => m_MoveRepeatDelay; set => m_MoveRepeatDelay = value; }
        public float moveRepeatRate { get => m_MoveRepeatRate; set => m_MoveRepeatRate = value; }
        public float scrollDeltaPerTick { get => m_ScrollDeltaPerTick; set => m_ScrollDeltaPerTick = value; }
        public GameObject xrTrackingOrigin { get => m_XRTrackingOrigin; set => m_XRTrackingOrigin = value; }

        bool actionsEnabled, havePointer;
        Vector2 lastPointer;
        Vector2 lastMoveDir;
        double lastMoveTime;
        int moveCount;

        /// <summary>Uses the built-in default UI actions (DefaultInputActions' UI map) and enables them.</summary>
        public void AssignDefaultActions()
        {
            var asset = DefaultInputActions.SharedAsset;
            m_ActionsAsset = asset;
            m_PointAction = asset.GetReference(asset.FindAction("UI/Point"));
            m_MoveAction = asset.GetReference(asset.FindAction("UI/Navigate"));
            m_SubmitAction = asset.GetReference(asset.FindAction("UI/Submit"));
            m_CancelAction = asset.GetReference(asset.FindAction("UI/Cancel"));
            m_LeftClickAction = asset.GetReference(asset.FindAction("UI/Click"));
            m_MiddleClickAction = asset.GetReference(asset.FindAction("UI/MiddleClick"));
            m_RightClickAction = asset.GetReference(asset.FindAction("UI/RightClick"));
            m_ScrollWheelAction = asset.GetReference(asset.FindAction("UI/ScrollWheel"));
            m_TrackedDevicePositionAction = asset.GetReference(asset.FindAction("UI/TrackedDevicePosition"));
            m_TrackedDeviceOrientationAction = asset.GetReference(asset.FindAction("UI/TrackedDeviceOrientation"));
            actionsEnabled = false;
            EnableActions();
        }

        public void UnassignActions()
        {
            DisableActions();
            m_ActionsAsset = null;
            m_PointAction = m_MoveAction = m_SubmitAction = m_CancelAction = m_LeftClickAction = m_MiddleClickAction =
                m_RightClickAction = m_ScrollWheelAction = m_TrackedDevicePositionAction = m_TrackedDeviceOrientationAction = null;
        }

        void EnableActions()
        {
            if (actionsEnabled) return;
            actionsEnabled = true;
            Enable(m_PointAction); Enable(m_MoveAction); Enable(m_SubmitAction); Enable(m_CancelAction);
            Enable(m_LeftClickAction); Enable(m_MiddleClickAction); Enable(m_RightClickAction); Enable(m_ScrollWheelAction);
        }

        void DisableActions()
        {
            if (!actionsEnabled) return;
            actionsEnabled = false;
            Disable(m_PointAction); Disable(m_MoveAction); Disable(m_SubmitAction); Disable(m_CancelAction);
            Disable(m_LeftClickAction); Disable(m_MiddleClickAction); Disable(m_RightClickAction); Disable(m_ScrollWheelAction);
        }

        static void Enable(InputActionReference r) { var a = r != null ? r.action : null; a?.Enable(); }
        static void Disable(InputActionReference r) { var a = r != null ? r.action : null; a?.Disable(); }
        static InputAction A(InputActionReference r) => r != null ? r.action : null;

        /// <summary>Reads this frame's UI input and forwards it to the sink. Call once per frame (the EventSystem's update).</summary>
        public override void Process()
        {
            var sink = pointerSink ?? DefaultSink;
            if (!isActiveAndEnabled) return;
            EnableActions();
            if (sink == null) return;

            // pointer
            var pointAction = A(m_PointAction);
            Vector2 pos = pointAction != null && pointAction.enabled ? pointAction.ReadValue<Vector2>() : (Mouse.current != null ? Mouse.current.position.ReadValue() : lastPointer);
            if (Cursor.lockState == CursorLockMode.Locked)
                pos = m_CursorLockBehavior == CursorLockBehavior.ScreenCenter
                    ? new Vector2(Kettle.Input.InputHub.WindowWidth * 0.5f, Kettle.Input.InputHub.WindowHeight * 0.5f)
                    : new Vector2(-1, -1);
            if (!havePointer || pos != lastPointer)
            {
                sink.PointerMove(pos, havePointer ? pos - lastPointer : Vector2.zero);
                lastPointer = pos;
                havePointer = true;
            }
            Button(sink, A(m_LeftClickAction), 0, pos);
            Button(sink, A(m_RightClickAction), 1, pos);
            Button(sink, A(m_MiddleClickAction), 2, pos);

            var scroll = A(m_ScrollWheelAction);
            if (scroll != null && scroll.enabled)
            {
                var s = scroll.ReadValue<Vector2>();
                if (s != Vector2.zero) sink.Scroll(pos, s * m_ScrollDeltaPerTick);
            }

            // navigation
            var moveAction = A(m_MoveAction);
            if (moveAction != null && moveAction.enabled)
            {
                var v = moveAction.ReadValue<Vector2>();
                Vector2 dir = Vector2.zero;
                if (v.sqrMagnitude >= 0.6f * 0.6f)
                    dir = Math.Abs(v.x) > Math.Abs(v.y) ? new Vector2(Math.Sign(v.x), 0) : new Vector2(0, Math.Sign(v.y));
                double now = Time.unscaledTimeAsDouble;
                if (dir == Vector2.zero) { moveCount = 0; lastMoveDir = Vector2.zero; }
                else if (dir != lastMoveDir || moveCount == 0
                    || now - lastMoveTime >= (moveCount == 1 ? m_MoveRepeatDelay : m_MoveRepeatRate))
                {
                    if (dir != lastMoveDir) moveCount = 0;
                    sink.Move(dir);
                    lastMoveDir = dir;
                    lastMoveTime = now;
                    moveCount++;
                }
            }

            var submitAction = A(m_SubmitAction);
            if (submitAction != null && submitAction.WasPressedThisFrame()) sink.Submit();
            var cancelAction = A(m_CancelAction);
            if (cancelAction != null && cancelAction.WasPressedThisFrame()) sink.Cancel();
        }

        static void Button(IKettlePointerSink sink, InputAction a, int button, Vector2 pos)
        {
            if (a == null || !a.enabled) return;
            if (a.WasPressedThisFrame()) sink.PointerButton(button, true, pos);
            if (a.WasReleasedThisFrame()) sink.PointerButton(button, false, pos);
        }
    }
}

namespace UnityEngine.InputSystem
{
    /// <summary>The input system's default actions: a "Player" map (Move, Look, Fire) and a "UI" map
    /// (Navigate, Submit, Cancel, Point, Click, ScrollWheel, MiddleClick, RightClick, TrackedDevicePosition,
    /// TrackedDeviceOrientation). Bindings written from the package documentation.</summary>
    public class DefaultInputActions : IInputActionCollection2, IDisposable
    {
        public InputActionAsset asset { get; }
        public DefaultInputActions() { asset = InputActionAsset.FromJson(Json); }

        static InputActionAsset s_Shared;
        internal static InputActionAsset SharedAsset => s_Shared != null ? s_Shared : s_Shared = InputActionAsset.FromJson(Json);

        public InputActionMap Player => asset.FindActionMap("Player");
        public InputActionMap UI => asset.FindActionMap("UI");

        public InputBinding? bindingMask { get => asset.bindingMask; set => asset.bindingMask = value; }
        public Utilities.ReadOnlyArray<InputDevice>? devices { get => asset.devices; set => asset.devices = value; }
        public Utilities.ReadOnlyArray<InputControlScheme> controlSchemes => asset.controlSchemes;
        public System.Collections.Generic.IEnumerable<InputBinding> bindings => asset.bindings;
        public bool Contains(InputAction action) => asset.Contains(action);
        public System.Collections.Generic.IEnumerator<InputAction> GetEnumerator() => asset.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public void Enable() => asset.Enable();
        public void Disable() => asset.Disable();
        public InputAction FindAction(string actionNameOrId, bool throwIfNotFound = false) => asset.FindAction(actionNameOrId, throwIfNotFound);
        public int FindBinding(InputBinding bindingMask, out InputAction action) => asset.FindBinding(bindingMask, out action);
        public void Dispose() => Object.Destroy(asset);

        const string Json = @"{
  ""name"": ""DefaultInputActions"",
  ""maps"": [
    { ""name"": ""Player"",
      ""actions"": [
        { ""name"": ""Move"", ""type"": ""Value"", ""expectedControlType"": ""Vector2"" },
        { ""name"": ""Look"", ""type"": ""Value"", ""expectedControlType"": ""Vector2"" },
        { ""name"": ""Fire"", ""type"": ""Button"" } ],
      ""bindings"": [
        { ""path"": ""<Gamepad>/leftStick"", ""action"": ""Move"" },
        { ""name"": ""WASD"", ""path"": ""Dpad"", ""action"": ""Move"", ""isComposite"": true },
        { ""name"": ""up"", ""path"": ""<Keyboard>/w"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""name"": ""up"", ""path"": ""<Keyboard>/upArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""name"": ""down"", ""path"": ""<Keyboard>/s"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""name"": ""down"", ""path"": ""<Keyboard>/downArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""name"": ""left"", ""path"": ""<Keyboard>/a"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""name"": ""left"", ""path"": ""<Keyboard>/leftArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""name"": ""right"", ""path"": ""<Keyboard>/d"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""name"": ""right"", ""path"": ""<Keyboard>/rightArrow"", ""action"": ""Move"", ""isPartOfComposite"": true },
        { ""path"": ""<Gamepad>/rightStick"", ""action"": ""Look"" },
        { ""path"": ""<Pointer>/delta"", ""action"": ""Look"" },
        { ""path"": ""<Gamepad>/rightTrigger"", ""action"": ""Fire"" },
        { ""path"": ""<Mouse>/leftButton"", ""action"": ""Fire"" } ] },
    { ""name"": ""UI"",
      ""actions"": [
        { ""name"": ""Navigate"", ""type"": ""PassThrough"", ""expectedControlType"": ""Vector2"" },
        { ""name"": ""Submit"", ""type"": ""Button"" },
        { ""name"": ""Cancel"", ""type"": ""Button"" },
        { ""name"": ""Point"", ""type"": ""PassThrough"", ""expectedControlType"": ""Vector2"" },
        { ""name"": ""Click"", ""type"": ""PassThrough"", ""expectedControlType"": ""Button"" },
        { ""name"": ""ScrollWheel"", ""type"": ""PassThrough"", ""expectedControlType"": ""Vector2"" },
        { ""name"": ""MiddleClick"", ""type"": ""PassThrough"", ""expectedControlType"": ""Button"" },
        { ""name"": ""RightClick"", ""type"": ""PassThrough"", ""expectedControlType"": ""Button"" },
        { ""name"": ""TrackedDevicePosition"", ""type"": ""PassThrough"", ""expectedControlType"": ""Vector3"" },
        { ""name"": ""TrackedDeviceOrientation"", ""type"": ""PassThrough"", ""expectedControlType"": ""Quaternion"" } ],
      ""bindings"": [
        { ""path"": ""<Gamepad>/leftStick"", ""action"": ""Navigate"" },
        { ""path"": ""<Gamepad>/rightStick"", ""action"": ""Navigate"" },
        { ""path"": ""<Gamepad>/dpad"", ""action"": ""Navigate"" },
        { ""name"": ""WASD"", ""path"": ""2DVector"", ""action"": ""Navigate"", ""isComposite"": true },
        { ""name"": ""up"", ""path"": ""<Keyboard>/w"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""name"": ""up"", ""path"": ""<Keyboard>/upArrow"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""name"": ""down"", ""path"": ""<Keyboard>/s"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""name"": ""down"", ""path"": ""<Keyboard>/downArrow"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""name"": ""left"", ""path"": ""<Keyboard>/a"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""name"": ""left"", ""path"": ""<Keyboard>/leftArrow"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""name"": ""right"", ""path"": ""<Keyboard>/d"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""name"": ""right"", ""path"": ""<Keyboard>/rightArrow"", ""action"": ""Navigate"", ""isPartOfComposite"": true },
        { ""path"": ""*/{Submit}"", ""action"": ""Submit"" },
        { ""path"": ""*/{Cancel}"", ""action"": ""Cancel"" },
        { ""path"": ""<Mouse>/position"", ""action"": ""Point"" },
        { ""path"": ""<Mouse>/leftButton"", ""action"": ""Click"" },
        { ""path"": ""<Mouse>/scroll"", ""action"": ""ScrollWheel"" },
        { ""path"": ""<Mouse>/middleButton"", ""action"": ""MiddleClick"" },
        { ""path"": ""<Mouse>/rightButton"", ""action"": ""RightClick"" } ] } ],
  ""controlSchemes"": []
}";
    }
}
