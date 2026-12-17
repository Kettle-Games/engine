using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;
using UnityEngine.UI;

namespace UnityEngine.EventSystems
{
    // ------------------------------------------------------------------ UIBehaviour
    /// <summary>Base of every uGUI component. Unity calls these as messages; our ScriptMessages finds the virtuals.</summary>
    public abstract partial class UIBehaviour : MonoBehaviour
    {
        protected virtual void Awake() { }
        protected virtual void OnEnable() { }
        protected virtual void Start() { }
        protected virtual void OnDisable() { }
        protected virtual void OnDestroy() { }
        public virtual bool IsActive() => isActiveAndEnabled;
        public bool IsDestroyed() => destroyed;
        protected virtual void OnRectTransformDimensionsChange() { }
        protected virtual void OnBeforeTransformParentChanged() { }
        protected virtual void OnTransformParentChanged() { }
        protected virtual void OnDidApplyAnimationProperties() { }
        protected virtual void OnCanvasGroupChanged() { }
        protected virtual void OnCanvasHierarchyChanged() { }

        internal void SendRectTransformDimensionsChange() => OnRectTransformDimensionsChange();
        internal void SendCanvasGroupChanged() => OnCanvasGroupChanged();
        internal void SendCanvasHierarchyChanged() => OnCanvasHierarchyChanged();
    }

    // ------------------------------------------------------------------ handler interfaces
    public interface IEventSystemHandler { }
    public interface IPointerMoveHandler : IEventSystemHandler { void OnPointerMove(PointerEventData eventData); }
    public interface IPointerEnterHandler : IEventSystemHandler { void OnPointerEnter(PointerEventData eventData); }
    public interface IPointerExitHandler : IEventSystemHandler { void OnPointerExit(PointerEventData eventData); }
    public interface IPointerDownHandler : IEventSystemHandler { void OnPointerDown(PointerEventData eventData); }
    public interface IPointerUpHandler : IEventSystemHandler { void OnPointerUp(PointerEventData eventData); }
    public interface IPointerClickHandler : IEventSystemHandler { void OnPointerClick(PointerEventData eventData); }
    public interface IInitializePotentialDragHandler : IEventSystemHandler { void OnInitializePotentialDrag(PointerEventData eventData); }
    public interface IBeginDragHandler : IEventSystemHandler { void OnBeginDrag(PointerEventData eventData); }
    public interface IDragHandler : IEventSystemHandler { void OnDrag(PointerEventData eventData); }
    public interface IEndDragHandler : IEventSystemHandler { void OnEndDrag(PointerEventData eventData); }
    public interface IDropHandler : IEventSystemHandler { void OnDrop(PointerEventData eventData); }
    public interface IScrollHandler : IEventSystemHandler { void OnScroll(PointerEventData eventData); }
    public interface IUpdateSelectedHandler : IEventSystemHandler { void OnUpdateSelected(BaseEventData eventData); }
    public interface ISelectHandler : IEventSystemHandler { void OnSelect(BaseEventData eventData); }
    public interface IDeselectHandler : IEventSystemHandler { void OnDeselect(BaseEventData eventData); }
    public interface IMoveHandler : IEventSystemHandler { void OnMove(AxisEventData eventData); }
    public interface ISubmitHandler : IEventSystemHandler { void OnSubmit(BaseEventData eventData); }
    public interface ICancelHandler : IEventSystemHandler { void OnCancel(BaseEventData eventData); }

    // ------------------------------------------------------------------ event data
    public abstract class AbstractEventData
    {
        protected bool m_Used;
        public virtual void Reset() => m_Used = false;
        public virtual void Use() => m_Used = true;
        public virtual bool used => m_Used;
    }

    public class BaseEventData : AbstractEventData
    {
        readonly EventSystem m_EventSystem;
        public BaseEventData(EventSystem eventSystem) { m_EventSystem = eventSystem; }
        public BaseInputModule currentInputModule => m_EventSystem != null ? m_EventSystem.currentInputModule : null;
        public GameObject selectedObject
        {
            get => m_EventSystem != null ? m_EventSystem.currentSelectedGameObject : null;
            set { if (m_EventSystem != null) m_EventSystem.SetSelectedGameObject(value, this); }
        }
    }

    public enum MoveDirection { Left, Up, Right, Down, None }

    public class AxisEventData : BaseEventData
    {
        public Vector2 moveVector { get; set; }
        public MoveDirection moveDir { get; set; }
        public AxisEventData(EventSystem eventSystem) : base(eventSystem) { moveVector = Vector2.zero; moveDir = MoveDirection.None; }
    }

    public class PointerEventData : BaseEventData
    {
        public enum InputButton { Left = 0, Right = 1, Middle = 2 }
        public enum FramePressState { Pressed, Released, PressedAndReleased, NotChanged }

        GameObject m_PointerPress;
        public GameObject pointerEnter { get; set; }
        public GameObject lastPress { get; private set; }
        public GameObject rawPointerPress { get; set; }
        public GameObject pointerDrag { get; set; }
        public GameObject pointerClick { get; set; }
        public RaycastResult pointerCurrentRaycast { get; set; }
        public RaycastResult pointerPressRaycast { get; set; }
        public List<GameObject> hovered = new List<GameObject>();
        public bool eligibleForClick { get; set; }
        public int displayIndex { get; set; }
        public int pointerId { get; set; }
        public Vector2 position { get; set; }
        public Vector2 delta { get; set; }
        public Vector2 pressPosition { get; set; }
        [Obsolete] public Vector3 worldPosition { get; set; }
        [Obsolete] public Vector3 worldNormal { get; set; }
        public float clickTime { get; set; }
        public int clickCount { get; set; }
        public Vector2 scrollDelta { get; set; }
        public bool useDragThreshold { get; set; }
        public bool dragging { get; set; }
        public InputButton button { get; set; }
        public float pressure { get; set; } = 1f;
        public float tangentialPressure { get; set; }
        public float altitudeAngle { get; set; }
        public float azimuthAngle { get; set; }
        public float twist { get; set; }
        public Vector2 tilt { get; set; }
        public Vector2 radius { get; set; }
        public Vector2 radiusVariance { get; set; }
        public bool fullyExited { get; set; }
        public bool reentered { get; set; }

        public PointerEventData(EventSystem eventSystem) : base(eventSystem)
        {
            eligibleForClick = false;
            pointerId = -1;
            useDragThreshold = true;
            button = InputButton.Left;
        }

        public bool IsPointerMoving() => delta.sqrMagnitude > 0f;
        public bool IsScrolling() => scrollDelta.sqrMagnitude > 0f;
        public Camera enterEventCamera => pointerCurrentRaycast.module != null ? pointerCurrentRaycast.module.eventCamera : null;
        public Camera pressEventCamera => pointerPressRaycast.module != null ? pointerPressRaycast.module.eventCamera : null;

        public GameObject pointerPress
        {
            get => m_PointerPress;
            set
            {
                if (m_PointerPress == value) return;
                lastPress = m_PointerPress;
                m_PointerPress = value;
            }
        }

        public override string ToString() => $"<b>Position</b>: {position}\n<b>delta</b>: {delta}\n<b>eligibleForClick</b>: {eligibleForClick}\n<b>pointerEnter</b>: {pointerEnter}\n<b>pointerPress</b>: {pointerPress}\n<b>pointerDrag</b>: {pointerDrag}";
    }

    // ------------------------------------------------------------------ raycasting
    public struct RaycastResult
    {
        GameObject m_GameObject;
        public GameObject gameObject { get => m_GameObject; set => m_GameObject = value; }
        public BaseRaycaster module;
        public float distance;
        public float index;
        public int depth;
        public int sortingGroupID;
        public int sortingGroupOrder;
        public int sortingLayer;
        public int sortingOrder;
        public Vector3 worldPosition;
        public Vector3 worldNormal;
        public Vector2 screenPosition;
        public int displayIndex;
        public bool isValid => module != null && gameObject != null;
        public void Clear() { this = default; }
        public override string ToString() => isValid ? $"Name: {gameObject}\nmodule: {module}\ndistance: {distance}\ndepth: {depth}\nsortingOrder: {sortingOrder}" : "";
    }

    public abstract class BaseRaycaster : UIBehaviour
    {
        internal static readonly List<BaseRaycaster> all = new List<BaseRaycaster>();
        BaseRaycaster m_RootRaycaster;

        public abstract void Raycast(PointerEventData eventData, List<RaycastResult> resultAppendList);
        public abstract Camera eventCamera { get; }
        [Obsolete] public virtual int priority => 0;
        public virtual int sortOrderPriority => int.MinValue;
        public virtual int renderOrderPriority => int.MinValue;
        public BaseRaycaster rootRaycaster
        {
            get
            {
                if (m_RootRaycaster == null)
                {
                    var list = GetComponentsInParent<BaseRaycaster>();
                    if (list.Length != 0) m_RootRaycaster = list[list.Length - 1];
                }
                return m_RootRaycaster;
            }
        }
        public override string ToString() => "Name: " + gameObject + "\neventCamera: " + eventCamera + "\nsortOrderPriority: " + sortOrderPriority + "\nrenderOrderPriority: " + renderOrderPriority;
        protected override void OnEnable() { base.OnEnable(); if (!all.Contains(this)) all.Add(this); }
        protected override void OnDisable() { all.Remove(this); base.OnDisable(); }
        protected override void OnCanvasHierarchyChanged() { base.OnCanvasHierarchyChanged(); m_RootRaycaster = null; }
        protected override void OnTransformParentChanged() { base.OnTransformParentChanged(); m_RootRaycaster = null; }
    }

    // ------------------------------------------------------------------ ExecuteEvents
    public static class ExecuteEvents
    {
        public delegate void EventFunction<T1>(T1 handler, BaseEventData eventData);

        public static T ValidateEventData<T>(BaseEventData data) where T : class
        {
            if (!(data is T t)) throw new ArgumentException($"Invalid type: {data?.GetType()} passed to event expecting {typeof(T)}");
            return t;
        }

        public static EventFunction<IPointerMoveHandler> pointerMoveHandler { get; } = (h, d) => h.OnPointerMove(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IPointerEnterHandler> pointerEnterHandler { get; } = (h, d) => h.OnPointerEnter(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IPointerExitHandler> pointerExitHandler { get; } = (h, d) => h.OnPointerExit(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IPointerDownHandler> pointerDownHandler { get; } = (h, d) => h.OnPointerDown(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IPointerUpHandler> pointerUpHandler { get; } = (h, d) => h.OnPointerUp(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IPointerClickHandler> pointerClickHandler { get; } = (h, d) => h.OnPointerClick(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IInitializePotentialDragHandler> initializePotentialDrag { get; } = (h, d) => h.OnInitializePotentialDrag(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IBeginDragHandler> beginDragHandler { get; } = (h, d) => h.OnBeginDrag(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IDragHandler> dragHandler { get; } = (h, d) => h.OnDrag(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IEndDragHandler> endDragHandler { get; } = (h, d) => h.OnEndDrag(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IDropHandler> dropHandler { get; } = (h, d) => h.OnDrop(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IScrollHandler> scrollHandler { get; } = (h, d) => h.OnScroll(ValidateEventData<PointerEventData>(d));
        public static EventFunction<IUpdateSelectedHandler> updateSelectedHandler { get; } = (h, d) => h.OnUpdateSelected(d);
        public static EventFunction<ISelectHandler> selectHandler { get; } = (h, d) => h.OnSelect(d);
        public static EventFunction<IDeselectHandler> deselectHandler { get; } = (h, d) => h.OnDeselect(d);
        public static EventFunction<IMoveHandler> moveHandler { get; } = (h, d) => h.OnMove(ValidateEventData<AxisEventData>(d));
        public static EventFunction<ISubmitHandler> submitHandler { get; } = (h, d) => h.OnSubmit(d);
        public static EventFunction<ICancelHandler> cancelHandler { get; } = (h, d) => h.OnCancel(d);

        static readonly Stack<List<Component>> pool = new Stack<List<Component>>();
        static List<Component> Rent() => pool.Count > 0 ? pool.Pop() : new List<Component>(8);
        static void Return(List<Component> l) { l.Clear(); pool.Push(l); }

        static bool ShouldSendToComponent<T>(Component c) where T : IEventSystemHandler
        {
            if (!(c is T)) return false;
            if (c is Behaviour b) return b.isActiveAndEnabled;
            return true;
        }

        public static bool Execute<T>(GameObject target, BaseEventData eventData, EventFunction<T> functor) where T : IEventSystemHandler
        {
            if (target == null || !target) return false;
            var list = Rent();
            try
            {
                target.GetComponents(list);
                int handled = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var c = list[i];
                    if (!ShouldSendToComponent<T>(c)) continue;
                    try { functor((T)(object)c, eventData); }
                    catch (Exception e) { Log.Exception(e, $"ExecuteEvents {typeof(T).Name} on '{target.name}'"); }
                    handled++;
                }
                return handled > 0 && (eventData == null || !eventData.used || true);
            }
            finally { Return(list); }
        }

        public static GameObject ExecuteHierarchy<T>(GameObject root, BaseEventData eventData, EventFunction<T> callbackFunction) where T : IEventSystemHandler
        {
            if (root == null) return null;
            for (var t = root.transform; t != null; t = t.parentRef)
                if (Execute(t.gameObject, eventData, callbackFunction)) return t.gameObject;
            return null;
        }

        public static bool CanHandleEvent<T>(GameObject go) where T : IEventSystemHandler
        {
            if (go == null) return false;
            var list = Rent();
            try
            {
                go.GetComponents(list);
                for (int i = 0; i < list.Count; i++) if (ShouldSendToComponent<T>(list[i])) return true;
                return false;
            }
            finally { Return(list); }
        }

        public static GameObject GetEventHandler<T>(GameObject root) where T : IEventSystemHandler
        {
            if (root == null) return null;
            for (var t = root.transform; t != null; t = t.parentRef)
                if (CanHandleEvent<T>(t.gameObject)) return t.gameObject;
            return null;
        }

        public static void GetEventChain(GameObject root, IList<Transform> eventChain)
        {
            eventChain.Clear();
            if (root == null) return;
            for (var t = root.transform; t != null; t = t.parentRef) eventChain.Add(t);
        }
    }

    // ------------------------------------------------------------------ EventSystem
    /// <summary>
    /// Holds the selection, runs the current input module each Update and raycasts through every enabled
    /// raycaster. Input modules (InputSystemUIInputModule lives in the Input area) derive from
    /// <see cref="BaseInputModule"/> and use its pointer/navigation helpers.
    /// </summary>
    public class EventSystem : UIBehaviour
    {
        static readonly List<EventSystem> systems = new List<EventSystem>();
        readonly List<BaseInputModule> m_SystemInputModules = new List<BaseInputModule>();
        BaseInputModule m_CurrentInputModule;

        [SerializeField] GameObject m_FirstSelected;
        [SerializeField] bool m_sendNavigationEvents = true;
        [SerializeField] int m_DragThreshold = 10;
        GameObject m_CurrentSelected;
        bool m_HasFocus = true;
        bool m_SelectionGuard;
        BaseEventData m_DummyData;

        public static EventSystem current
        {
            get => systems.Count > 0 ? systems[0] : null;
            set
            {
                int i = systems.IndexOf(value);
                if (i > 0) { systems.RemoveAt(i); systems.Insert(0, value); }
                else if (i < 0 && value != null) systems.Insert(0, value);
            }
        }

        public bool sendNavigationEvents { get => m_sendNavigationEvents; set => m_sendNavigationEvents = value; }
        public int pixelDragThreshold { get => m_DragThreshold; set => m_DragThreshold = value; }
        public BaseInputModule currentInputModule => m_CurrentInputModule;
        public GameObject firstSelectedGameObject { get => m_FirstSelected; set => m_FirstSelected = value; }
        public GameObject currentSelectedGameObject => m_CurrentSelected;
        [Obsolete] public GameObject lastSelectedGameObject => null;
        public bool isFocused => m_HasFocus;
        public bool alreadySelecting => m_SelectionGuard;

        BaseEventData baseEventDataCache => m_DummyData ??= new BaseEventData(this);

        public void UpdateModules()
        {
            GetComponents(m_SystemInputModules);
            for (int i = m_SystemInputModules.Count - 1; i >= 0; i--)
                if (m_SystemInputModules[i] == null || !m_SystemInputModules[i].IsActive()) m_SystemInputModules.RemoveAt(i);
        }

        public void SetSelectedGameObject(GameObject selected, BaseEventData pointer)
        {
            if (m_SelectionGuard)
            {
                Debug.LogError("Attempting to select " + selected + " while already selecting an object.");
                return;
            }
            m_SelectionGuard = true;
            try
            {
                if (selected == m_CurrentSelected) return;
                ExecuteEvents.Execute(m_CurrentSelected, pointer, ExecuteEvents.deselectHandler);
                m_CurrentSelected = selected;
                ExecuteEvents.Execute(m_CurrentSelected, pointer, ExecuteEvents.selectHandler);
            }
            finally { m_SelectionGuard = false; }
        }
        public void SetSelectedGameObject(GameObject selected) => SetSelectedGameObject(selected, baseEventDataCache);

        static int RaycastComparer(RaycastResult lhs, RaycastResult rhs)
        {
            if (lhs.module != rhs.module)
            {
                var lc = lhs.module.eventCamera; var rc = rhs.module.eventCamera;
                if (lhs.module.sortOrderPriority != rhs.module.sortOrderPriority) return rhs.module.sortOrderPriority.CompareTo(lhs.module.sortOrderPriority);
                if (lhs.module.renderOrderPriority != rhs.module.renderOrderPriority) return rhs.module.renderOrderPriority.CompareTo(lhs.module.renderOrderPriority);
            }
            if (lhs.sortingLayer != rhs.sortingLayer) return rhs.sortingLayer.CompareTo(lhs.sortingLayer);
            if (lhs.sortingOrder != rhs.sortingOrder) return rhs.sortingOrder.CompareTo(lhs.sortingOrder);
            if (lhs.depth != rhs.depth && lhs.module.rootRaycaster == rhs.module.rootRaycaster) return rhs.depth.CompareTo(lhs.depth);
            if (lhs.distance != rhs.distance) return lhs.distance.CompareTo(rhs.distance);
            return lhs.index.CompareTo(rhs.index);
        }
        static readonly Comparison<RaycastResult> s_RaycastComparer = RaycastComparer;

        public void RaycastAll(PointerEventData eventData, List<RaycastResult> raycastResults)
        {
            raycastResults.Clear();
            var modules = BaseRaycaster.all;
            for (int i = 0; i < modules.Count; i++)
            {
                var m = modules[i];
                if (m == null || !m.IsActive()) continue;
                m.Raycast(eventData, raycastResults);
            }
            raycastResults.Sort(s_RaycastComparer);
        }

        public bool IsPointerOverGameObject() => IsPointerOverGameObject(-1);
        public bool IsPointerOverGameObject(int pointerId) => m_CurrentInputModule != null && m_CurrentInputModule.IsPointerOverGameObject(pointerId);

        protected override void OnEnable()
        {
            base.OnEnable();
            Kettle.Compat.UIInputSink.Install();
            if (!systems.Contains(this)) systems.Add(this);
        }

        protected override void OnDisable()
        {
            if (m_CurrentInputModule != null) { m_CurrentInputModule.DeactivateModule(); m_CurrentInputModule = null; }
            systems.Remove(this);
            base.OnDisable();
        }

        void TickModules()
        {
            for (int i = 0; i < m_SystemInputModules.Count; i++)
                if (m_SystemInputModules[i] != null) m_SystemInputModules[i].UpdateModule();
        }

        protected virtual void OnApplicationFocus(bool hasFocus) => m_HasFocus = hasFocus;

        protected virtual void Update()
        {
            if (current != this) return;
            UpdateModules();
            TickModules();

            bool changedModule = false;
            for (int i = 0; i < m_SystemInputModules.Count; i++)
            {
                var module = m_SystemInputModules[i];
                if (module.IsModuleSupported() && module.ShouldActivateModule())
                {
                    if (m_CurrentInputModule != module) { ChangeEventModule(module); changedModule = true; }
                    break;
                }
            }
            if (m_CurrentInputModule == null)
            {
                for (int i = 0; i < m_SystemInputModules.Count; i++)
                {
                    var module = m_SystemInputModules[i];
                    if (module.IsModuleSupported()) { ChangeEventModule(module); changedModule = true; break; }
                }
            }
            if (!changedModule && m_CurrentInputModule != null)
            {
                try { m_CurrentInputModule.Process(); m_CurrentInputModule.FlushSink(); }
                catch (Exception e) { Log.Exception(e, m_CurrentInputModule.GetType().Name + ".Process"); }
            }
        }

        void ChangeEventModule(BaseInputModule module)
        {
            if (m_CurrentInputModule == module) return;
            m_CurrentInputModule?.DeactivateModule();
            module?.ActivateModule();
            m_CurrentInputModule = module;
        }

        public override string ToString() => "<b>Selected:</b>" + currentSelectedGameObject;
    }

    // ------------------------------------------------------------------ BaseInputModule
    /// <summary>
    /// Base of input modules. Besides Unity's protected API it offers ready-made processing helpers for a
    /// derived module (e.g. InputSystemUIInputModule) that only has to read its devices each Process():
    /// <list type="bullet">
    /// <item><see cref="ProcessPointer"/>(pointerId, screenPosition, scrollDelta, left, right, middle) — raycast,
    /// enter/exit/move, press/release/click (with click counting), drag (threshold, begin/drag/end/drop), scroll.</item>
    /// <item><see cref="ProcessNavigation"/>(move, submit, cancel) — move events with repeat delay/rate, submit, cancel
    /// to the selected object; plus <see cref="SendUpdateEventToSelectedObject"/>.</item>
    /// <item><see cref="ReleasePointer"/>(pointerId) when a pointer goes away (exits hovered objects, ends drags).</item>
    /// </list>
    /// Screen positions are pixels, origin bottom-left (Unity convention).
    /// </summary>
    [RequireComponent(typeof(EventSystem))]
    public abstract partial class BaseInputModule : UIBehaviour
    {
        protected List<RaycastResult> m_RaycastResultCache = new List<RaycastResult>();
        AxisEventData m_AxisEventData;
        EventSystem m_EventSystem;
        BaseEventData m_BaseEventData;

        /// <summary>Seconds before a held navigation direction repeats, then seconds between repeats.</summary>
        public float navigationRepeatDelay = 0.5f, navigationRepeatRate = 0.1f;
        /// <summary>Stick/d-pad magnitude needed for a move event.</summary>
        public float navigationDeadZone = 0.6f;

        protected EventSystem eventSystem => m_EventSystem;

        protected override void OnEnable()
        {
            base.OnEnable();
            m_EventSystem = GetComponent<EventSystem>();
            m_EventSystem?.UpdateModules();
        }
        protected override void OnDisable()
        {
            m_EventSystem?.UpdateModules();
            base.OnDisable();
        }

        public abstract void Process();

        protected static RaycastResult FindFirstRaycast(List<RaycastResult> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
                if (candidates[i].gameObject != null) return candidates[i];
            return default;
        }

        protected static MoveDirection DetermineMoveDirection(float x, float y) => DetermineMoveDirection(x, y, 0.6f);
        protected static MoveDirection DetermineMoveDirection(float x, float y, float deadZone)
        {
            if (new Vector2(x, y).sqrMagnitude < deadZone * deadZone) return MoveDirection.None;
            if (Mathf.Abs(x) > Mathf.Abs(y)) return x > 0 ? MoveDirection.Right : MoveDirection.Left;
            return y > 0 ? MoveDirection.Up : MoveDirection.Down;
        }

        protected static GameObject FindCommonRoot(GameObject g1, GameObject g2)
        {
            if (g1 == null || g2 == null) return null;
            for (var t1 = g1.transform; t1 != null; t1 = t1.parentRef)
                for (var t2 = g2.transform; t2 != null; t2 = t2.parentRef)
                    if (t1 == t2) return t1.gameObject;
            return null;
        }

        protected void HandlePointerExitAndEnter(PointerEventData currentPointerData, GameObject newEnterTarget)
        {
            if (newEnterTarget == null || currentPointerData.pointerEnter == null)
            {
                var hovered = currentPointerData.hovered;
                for (int i = 0; i < hovered.Count; i++)
                    ExecuteEvents.Execute(hovered[i], currentPointerData, ExecuteEvents.pointerExitHandler);
                hovered.Clear();
                if (newEnterTarget == null) { currentPointerData.pointerEnter = null; return; }
            }
            if (currentPointerData.pointerEnter == newEnterTarget && newEnterTarget) return;

            var commonRoot = FindCommonRoot(currentPointerData.pointerEnter, newEnterTarget);
            if (currentPointerData.pointerEnter != null)
            {
                for (var t = currentPointerData.pointerEnter.transform; t != null; t = t.parentRef)
                {
                    if (commonRoot != null && commonRoot.transform == t) break;
                    ExecuteEvents.Execute(t.gameObject, currentPointerData, ExecuteEvents.pointerExitHandler);
                    currentPointerData.hovered.Remove(t.gameObject);
                }
            }
            currentPointerData.pointerEnter = newEnterTarget;
            if (newEnterTarget != null)
            {
                for (var t = newEnterTarget.transform; t != null && t.gameObject != commonRoot; t = t.parentRef)
                {
                    ExecuteEvents.Execute(t.gameObject, currentPointerData, ExecuteEvents.pointerEnterHandler);
                    currentPointerData.hovered.Add(t.gameObject);
                }
            }
        }

        protected virtual AxisEventData GetAxisEventData(float x, float y, float moveDeadZone)
        {
            m_AxisEventData ??= new AxisEventData(eventSystem);
            m_AxisEventData.Reset();
            m_AxisEventData.moveVector = new Vector2(x, y);
            m_AxisEventData.moveDir = DetermineMoveDirection(x, y, moveDeadZone);
            return m_AxisEventData;
        }

        protected virtual BaseEventData GetBaseEventData()
        {
            m_BaseEventData ??= new BaseEventData(eventSystem);
            m_BaseEventData.Reset();
            return m_BaseEventData;
        }

        public virtual bool IsPointerOverGameObject(int pointerId)
        {
            if (pointerId < 0)
            {
                foreach (var kv in m_Pointers) if (kv.Value.left.pointerEnter != null) return true;
                return false;
            }
            return m_Pointers.TryGetValue(pointerId, out var p) && p.left.pointerEnter != null;
        }
        public virtual bool ShouldActivateModule() => enabled && gameObject.activeInHierarchy;
        public virtual void DeactivateModule() { }
        public virtual void ActivateModule() { }
        public virtual void UpdateModule() { }
        public virtual bool IsModuleSupported() => true;
        public virtual int ConvertUIToolkitPointerId(PointerEventData sourcePointerData) => sourcePointerData.pointerId;

        // ---------------------------------------------------------- Kettle helpers for derived modules
        sealed class PointerState
        {
            public PointerEventData left, right, middle;
            public bool leftDown, rightDown, middleDown, hasPosition;
        }
        readonly Dictionary<int, PointerState> m_Pointers = new Dictionary<int, PointerState>();
        MoveDirection m_LastMoveDir = MoveDirection.None;
        float m_NextMoveTime;
        int m_ConsecutiveMoves;

        PointerState GetState(int pointerId)
        {
            if (!m_Pointers.TryGetValue(pointerId, out var s))
            {
                s = new PointerState
                {
                    left = new PointerEventData(eventSystem) { pointerId = pointerId, button = PointerEventData.InputButton.Left },
                    right = new PointerEventData(eventSystem) { pointerId = pointerId, button = PointerEventData.InputButton.Right },
                    middle = new PointerEventData(eventSystem) { pointerId = pointerId, button = PointerEventData.InputButton.Middle },
                };
                m_Pointers[pointerId] = s;
            }
            return s;
        }

        /// <summary>The left-button event data of a pointer (Kettle helper; created on first use).</summary>
        protected PointerEventData GetPointerEventData(int pointerId) => GetState(pointerId).left;

        /// <summary>
        /// One frame of a pointer (mouse, pen, touch): position in screen pixels (bottom-left origin), scroll this
        /// frame (Unity units: 1 per notch... the Input System gives 120 per notch on Windows — pass what you want
        /// ScrollRect to see), and the current down state of each button.
        /// </summary>
        protected void ProcessPointer(int pointerId, Vector2 screenPosition, Vector2 scrollDelta, bool leftPressed, bool rightPressed = false, bool middlePressed = false)
        {
            if (eventSystem == null) return;
            var s = GetState(pointerId);
            var data = s.left;
            data.Reset();
            data.delta = s.hasPosition ? screenPosition - data.position : Vector2.zero;
            data.position = screenPosition;
            data.scrollDelta = scrollDelta;
            s.hasPosition = true;

            eventSystem.RaycastAll(data, m_RaycastResultCache);
            var raycast = FindFirstRaycast(m_RaycastResultCache);
            data.pointerCurrentRaycast = raycast;
            m_RaycastResultCache.Clear();
            CopyPointer(data, s.right);
            CopyPointer(data, s.middle);

            // left button first: it owns hover
            ProcessButton(data, leftPressed && !s.leftDown, !leftPressed && s.leftDown);
            ProcessMoveAndEnter(data);
            ProcessDrag(data);
            ProcessButton(s.right, rightPressed && !s.rightDown, !rightPressed && s.rightDown);
            ProcessDrag(s.right);
            ProcessButton(s.middle, middlePressed && !s.middleDown, !middlePressed && s.middleDown);
            ProcessDrag(s.middle);
            s.leftDown = leftPressed; s.rightDown = rightPressed; s.middleDown = middlePressed;

            if (!Mathf.Approximately(scrollDelta.sqrMagnitude, 0f))
            {
                var scrollHandler = ExecuteEvents.GetEventHandler<IScrollHandler>(raycast.gameObject);
                ExecuteEvents.ExecuteHierarchy(scrollHandler, data, ExecuteEvents.scrollHandler);
            }
        }

        /// <summary>The pointer left (touch ended, mouse removed): release its buttons and exit everything it hovered.</summary>
        protected void ReleasePointer(int pointerId)
        {
            if (!m_Pointers.TryGetValue(pointerId, out var s)) return;
            if (s.leftDown) ProcessButton(s.left, false, true);
            if (s.rightDown) ProcessButton(s.right, false, true);
            if (s.middleDown) ProcessButton(s.middle, false, true);
            s.leftDown = s.rightDown = s.middleDown = false;
            HandlePointerExitAndEnter(s.left, null);
            m_Pointers.Remove(pointerId);
        }

        static void CopyPointer(PointerEventData from, PointerEventData to)
        {
            to.Reset();
            to.position = from.position;
            to.delta = from.delta;
            to.scrollDelta = from.scrollDelta;
            to.pointerCurrentRaycast = from.pointerCurrentRaycast;
            to.pointerEnter = from.pointerEnter;
        }

        void ProcessMoveAndEnter(PointerEventData data)
        {
            var target = data.pointerCurrentRaycast.gameObject;
            HandlePointerExitAndEnter(data, target);
            if (data.IsPointerMoving())
                for (int i = 0; i < data.hovered.Count; i++)
                    ExecuteEvents.Execute(data.hovered[i], data, ExecuteEvents.pointerMoveHandler);
        }

        protected void DeselectIfSelectionChanged(GameObject currentOverGo, BaseEventData pointerEvent)
        {
            var selectHandlerGO = ExecuteEvents.GetEventHandler<ISelectHandler>(currentOverGo);
            if (eventSystem != null && selectHandlerGO != eventSystem.currentSelectedGameObject)
                eventSystem.SetSelectedGameObject(null, pointerEvent);
        }

        void ProcessButton(PointerEventData data, bool pressed, bool released)
        {
            var currentOverGo = data.pointerCurrentRaycast.gameObject;
            if (pressed)
            {
                data.eligibleForClick = true;
                data.delta = Vector2.zero;
                data.dragging = false;
                data.useDragThreshold = true;
                data.pressPosition = data.position;
                data.pointerPressRaycast = data.pointerCurrentRaycast;
                DeselectIfSelectionChanged(currentOverGo, data);

                var newPressed = ExecuteEvents.ExecuteHierarchy(currentOverGo, data, ExecuteEvents.pointerDownHandler);
                var newClick = ExecuteEvents.GetEventHandler<IPointerClickHandler>(currentOverGo);
                if (newPressed == null) newPressed = newClick;
                float time = Time.unscaledTime;
                if (newPressed == data.lastPress && time - data.clickTime < 0.3f) data.clickCount++;
                else data.clickCount = 1;
                data.clickTime = time;
                data.pointerPress = newPressed;
                data.rawPointerPress = currentOverGo;
                data.pointerClick = newClick;
                data.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(currentOverGo);
                if (data.pointerDrag != null) ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.initializePotentialDrag);
            }
            if (released)
            {
                ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerUpHandler);
                var clickHandler = ExecuteEvents.GetEventHandler<IPointerClickHandler>(currentOverGo);
                if (data.pointerClick != null && data.pointerClick == clickHandler && data.eligibleForClick)
                    ExecuteEvents.Execute(data.pointerClick, data, ExecuteEvents.pointerClickHandler);
                if (data.pointerDrag != null && data.dragging)
                    ExecuteEvents.ExecuteHierarchy(currentOverGo, data, ExecuteEvents.dropHandler);
                data.eligibleForClick = false;
                data.pointerPress = null;
                data.rawPointerPress = null;
                data.pointerClick = null;
                if (data.pointerDrag != null && data.dragging)
                    ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.endDragHandler);
                data.dragging = false;
                data.pointerDrag = null;
                if (data.button == PointerEventData.InputButton.Left && currentOverGo != data.pointerEnter)
                {
                    HandlePointerExitAndEnter(data, null);
                    HandlePointerExitAndEnter(data, currentOverGo);
                }
            }
        }

        static bool ShouldStartDrag(Vector2 pressPos, Vector2 currentPos, float threshold, bool useDragThreshold)
            => !useDragThreshold || (pressPos - currentPos).sqrMagnitude >= threshold * threshold;

        void ProcessDrag(PointerEventData data)
        {
            if (!data.IsPointerMoving() || data.pointerDrag == null) return;
            if (!data.dragging && ShouldStartDrag(data.pressPosition, data.position, eventSystem.pixelDragThreshold, data.useDragThreshold))
            {
                ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.beginDragHandler);
                data.dragging = true;
            }
            if (data.dragging)
            {
                if (data.pointerPress != data.pointerDrag)
                {
                    ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerUpHandler);
                    data.eligibleForClick = false;
                    data.pointerPress = null;
                    data.rawPointerPress = null;
                }
                ExecuteEvents.Execute(data.pointerDrag, data, ExecuteEvents.dragHandler);
            }
        }

        /// <summary>
        /// Navigation for this frame: <paramref name="move"/> is the stick/d-pad/arrow vector (sent as move events with
        /// repeat), <paramref name="submitPressed"/>/<paramref name="cancelPressed"/> are true on the frame the button went down.
        /// Returns true if an event was used.
        /// </summary>
        protected bool ProcessNavigation(Vector2 move, bool submitPressed, bool cancelPressed)
        {
            if (eventSystem == null || !eventSystem.sendNavigationEvents) return false;
            bool used = false;
            var selected = eventSystem.currentSelectedGameObject;
            if (selected != null)
            {
                if (submitPressed)
                {
                    var data = GetBaseEventData();
                    ExecuteEvents.Execute(selected, data, ExecuteEvents.submitHandler);
                    used |= data.used;
                }
                if (cancelPressed)
                {
                    var data = GetBaseEventData();
                    ExecuteEvents.Execute(eventSystem.currentSelectedGameObject, data, ExecuteEvents.cancelHandler);
                    used |= data.used;
                }
            }

            var dir = DetermineMoveDirection(move.x, move.y, navigationDeadZone);
            if (dir == MoveDirection.None) { m_LastMoveDir = MoveDirection.None; m_ConsecutiveMoves = 0; return used; }
            float now = Time.unscaledTime;
            bool similar = dir == m_LastMoveDir;
            if (similar && now < m_NextMoveTime) return used;
            var axis = GetAxisEventData(move.x, move.y, navigationDeadZone);
            if (eventSystem.currentSelectedGameObject != null)
                ExecuteEvents.Execute(eventSystem.currentSelectedGameObject, axis, ExecuteEvents.moveHandler);
            used |= axis.used;
            m_ConsecutiveMoves = similar ? m_ConsecutiveMoves + 1 : 0;
            m_NextMoveTime = now + (m_ConsecutiveMoves == 0 ? navigationRepeatDelay : navigationRepeatRate);
            m_LastMoveDir = dir;
            return used;
        }

        // ---------------------------------------------------------------- IKettlePointerSink (Input area's module)
        struct SinkState
        {
            public bool active, havePos, left, right, middle;
            public Vector2 pos, scroll;
        }
        SinkState m_Sink;

        internal void SinkPointerMove(Vector2 pos) { m_Sink.active = true; m_Sink.havePos = true; m_Sink.pos = pos; }
        internal void SinkButton(int button, bool down, Vector2 pos)
        {
            m_Sink.active = true; m_Sink.havePos = true; m_Sink.pos = pos;
            if (button == 0) m_Sink.left = down; else if (button == 1) m_Sink.right = down; else m_Sink.middle = down;
            // edges right away, so a press and release in the same frame still click
            ProcessPointer(0, pos, Vector2.zero, m_Sink.left, m_Sink.right, m_Sink.middle);
        }
        internal void SinkScroll(Vector2 pos, Vector2 delta) { m_Sink.active = true; m_Sink.havePos = true; m_Sink.pos = pos; m_Sink.scroll += delta; }
        internal void SinkMove(Vector2 dir)
        {
            if (eventSystem == null || !eventSystem.sendNavigationEvents) return;
            var selected = eventSystem.currentSelectedGameObject;
            if (selected == null) return;
            var axis = GetAxisEventData(dir.x, dir.y, 0.5f);
            ExecuteEvents.Execute(selected, axis, ExecuteEvents.moveHandler);
        }
        internal void SinkSubmitOrCancel(bool submit)
        {
            if (eventSystem == null || !eventSystem.sendNavigationEvents || eventSystem.currentSelectedGameObject == null) return;
            var data = GetBaseEventData();
            if (submit) ExecuteEvents.Execute(eventSystem.currentSelectedGameObject, data, ExecuteEvents.submitHandler);
            else ExecuteEvents.Execute(eventSystem.currentSelectedGameObject, data, ExecuteEvents.cancelHandler);
        }
        /// <summary>After Process(): one pointer pass per frame (hover, drag, scroll) for sink-fed modules, plus OnUpdateSelected.</summary>
        internal void FlushSink()
        {
            if (!m_Sink.active) return;
            if (m_Sink.havePos) ProcessPointer(0, m_Sink.pos, m_Sink.scroll, m_Sink.left, m_Sink.right, m_Sink.middle);
            m_Sink.scroll = Vector2.zero;
            SendUpdateEventToSelectedObject();
        }

        /// <summary>Sends OnUpdateSelected to the selected object (TMP_InputField types through this).</summary>
        protected bool SendUpdateEventToSelectedObject()
        {
            if (eventSystem == null || eventSystem.currentSelectedGameObject == null) return false;
            var data = GetBaseEventData();
            ExecuteEvents.Execute(eventSystem.currentSelectedGameObject, data, ExecuteEvents.updateSelectedHandler);
            return data.used;
        }
    }
}
