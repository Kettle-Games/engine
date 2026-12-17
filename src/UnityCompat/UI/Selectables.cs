using Kettle;
using System;
using System.Collections;
using System.Collections.Generic;
using Kettle.Compat;
using UnityEngine.Events;
using UnityEngine.EventSystems;

namespace UnityEngine.UI
{
    [Serializable]
    public struct Navigation : IEquatable<Navigation>
    {
        [Flags]
        public enum Mode { None = 0, Horizontal = 1, Vertical = 2, Automatic = 3, Explicit = 4 }

        [SerializeField] Mode m_Mode;
        [SerializeField] bool m_WrapAround;
        [SerializeField] Selectable m_SelectOnUp, m_SelectOnDown, m_SelectOnLeft, m_SelectOnRight;

        public Mode mode { get => m_Mode; set => m_Mode = value; }
        public bool wrapAround { get => m_WrapAround; set => m_WrapAround = value; }
        public Selectable selectOnUp { get => m_SelectOnUp; set => m_SelectOnUp = value; }
        public Selectable selectOnDown { get => m_SelectOnDown; set => m_SelectOnDown = value; }
        public Selectable selectOnLeft { get => m_SelectOnLeft; set => m_SelectOnLeft = value; }
        public Selectable selectOnRight { get => m_SelectOnRight; set => m_SelectOnRight = value; }
        public static Navigation defaultNavigation => new Navigation { m_Mode = Mode.Automatic, m_WrapAround = false };
        public bool Equals(Navigation other) => mode == other.mode && selectOnUp == other.selectOnUp && selectOnDown == other.selectOnDown && selectOnLeft == other.selectOnLeft && selectOnRight == other.selectOnRight;
    }

    [Serializable]
    public struct ColorBlock : IEquatable<ColorBlock>
    {
        [SerializeField] Color m_NormalColor, m_HighlightedColor, m_PressedColor, m_SelectedColor, m_DisabledColor;
        [Range(1, 5)] [SerializeField] float m_ColorMultiplier;
        [SerializeField] float m_FadeDuration;

        public Color normalColor { get => m_NormalColor; set => m_NormalColor = value; }
        public Color highlightedColor { get => m_HighlightedColor; set => m_HighlightedColor = value; }
        public Color pressedColor { get => m_PressedColor; set => m_PressedColor = value; }
        public Color selectedColor { get => m_SelectedColor; set => m_SelectedColor = value; }
        public Color disabledColor { get => m_DisabledColor; set => m_DisabledColor = value; }
        public float colorMultiplier { get => m_ColorMultiplier; set => m_ColorMultiplier = value; }
        public float fadeDuration { get => m_FadeDuration; set => m_FadeDuration = value; }

        public static ColorBlock defaultColorBlock = new ColorBlock
        {
            m_NormalColor = new Color32(255, 255, 255, 255),
            m_HighlightedColor = new Color32(245, 245, 245, 255),
            m_PressedColor = new Color32(200, 200, 200, 255),
            m_SelectedColor = new Color32(245, 245, 245, 255),
            m_DisabledColor = new Color32(200, 200, 200, 128),
            m_ColorMultiplier = 1.0f,
            m_FadeDuration = 0.1f,
        };
        public bool Equals(ColorBlock o) => normalColor == o.normalColor && highlightedColor == o.highlightedColor && pressedColor == o.pressedColor && selectedColor == o.selectedColor && disabledColor == o.disabledColor && colorMultiplier == o.colorMultiplier && fadeDuration == o.fadeDuration;
        public override bool Equals(object obj) => obj is ColorBlock cb && Equals(cb);
        public override int GetHashCode() => normalColor.GetHashCode();
        public static bool operator ==(ColorBlock a, ColorBlock b) => a.Equals(b);
        public static bool operator !=(ColorBlock a, ColorBlock b) => !a.Equals(b);
    }

    [Serializable]
    public struct SpriteState : IEquatable<SpriteState>
    {
        [SerializeField] Sprite m_HighlightedSprite, m_PressedSprite, m_SelectedSprite, m_DisabledSprite;
        public Sprite highlightedSprite { get => m_HighlightedSprite; set => m_HighlightedSprite = value; }
        public Sprite pressedSprite { get => m_PressedSprite; set => m_PressedSprite = value; }
        public Sprite selectedSprite { get => m_SelectedSprite; set => m_SelectedSprite = value; }
        public Sprite disabledSprite { get => m_DisabledSprite; set => m_DisabledSprite = value; }
        public bool Equals(SpriteState o) => highlightedSprite == o.highlightedSprite && pressedSprite == o.pressedSprite && selectedSprite == o.selectedSprite && disabledSprite == o.disabledSprite;
    }

    [Serializable]
    public class AnimationTriggers
    {
        [SerializeField] string m_NormalTrigger = "Normal", m_HighlightedTrigger = "Highlighted", m_PressedTrigger = "Pressed", m_SelectedTrigger = "Selected", m_DisabledTrigger = "Disabled";
        public string normalTrigger { get => m_NormalTrigger; set => m_NormalTrigger = value; }
        public string highlightedTrigger { get => m_HighlightedTrigger; set => m_HighlightedTrigger = value; }
        public string pressedTrigger { get => m_PressedTrigger; set => m_PressedTrigger = value; }
        public string selectedTrigger { get => m_SelectedTrigger; set => m_SelectedTrigger = value; }
        public string disabledTrigger { get => m_DisabledTrigger; set => m_DisabledTrigger = value; }
    }

    // ------------------------------------------------------------------ Selectable
    [ExecuteAlways]
    [SelectionBase]
    [DisallowMultipleComponent]
    public class Selectable : UIBehaviour, IMoveHandler, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler
    {
        public enum Transition { None, ColorTint, SpriteSwap, Animation }
        protected enum SelectionState { Normal, Highlighted, Pressed, Selected, Disabled }

        protected static Selectable[] s_Selectables = new Selectable[10];
        protected static int s_SelectableCount = 0;
        int m_CurrentIndex = -1;

        [SerializeField] Navigation m_Navigation = Navigation.defaultNavigation;
        [SerializeField] Transition m_Transition = Transition.ColorTint;
        [SerializeField] ColorBlock m_Colors = ColorBlock.defaultColorBlock;
        [SerializeField] SpriteState m_SpriteState;
        [SerializeField] AnimationTriggers m_AnimationTriggers = new AnimationTriggers();
        [SerializeField] bool m_Interactable = true;
        [SerializeField] Graphic m_TargetGraphic;

        bool m_GroupsAllowInteraction = true;
        bool m_EnableCalled;
        bool isPointerInside, isPointerDown, hasSelection;

        public static Selectable[] allSelectablesArray { get { var temp = new Selectable[s_SelectableCount]; Array.Copy(s_Selectables, temp, s_SelectableCount); return temp; } }
        public static int allSelectableCount => s_SelectableCount;
        [Obsolete] public static List<Selectable> allSelectables => new List<Selectable>(allSelectablesArray);
        public static int AllSelectablesNoAlloc(Selectable[] selectables)
        {
            int copyCount = Math.Min(selectables.Length, s_SelectableCount);
            Array.Copy(s_Selectables, selectables, copyCount);
            return copyCount;
        }

        public Navigation navigation { get => m_Navigation; set { m_Navigation = value; } }
        public Transition transition { get => m_Transition; set { m_Transition = value; OnSetProperty(); } }
        public ColorBlock colors { get => m_Colors; set { m_Colors = value; OnSetProperty(); } }
        public SpriteState spriteState { get => m_SpriteState; set { m_SpriteState = value; OnSetProperty(); } }
        public AnimationTriggers animationTriggers { get => m_AnimationTriggers; set { m_AnimationTriggers = value; OnSetProperty(); } }
        public Graphic targetGraphic { get => m_TargetGraphic; set { m_TargetGraphic = value; OnSetProperty(); } }
        public bool interactable
        {
            get => m_Interactable;
            set
            {
                if (m_Interactable == value) return;
                m_Interactable = value;
                if (!m_Interactable && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == gameObject)
                    EventSystem.current.SetSelectedGameObject(null);
                OnSetProperty();
            }
        }
        public Image image { get => m_TargetGraphic as Image; set => m_TargetGraphic = value; }

        protected Selectable() { }

        protected override void Awake()
        {
            if (m_TargetGraphic == null) m_TargetGraphic = GetComponent<Graphic>();
        }

        protected override void OnCanvasGroupChanged()
        {
            bool groupAllowInteraction = CanvasGroup.AllowsInteraction(transform);
            if (groupAllowInteraction != m_GroupsAllowInteraction)
            {
                m_GroupsAllowInteraction = groupAllowInteraction;
                OnSetProperty();
            }
        }

        public virtual bool IsInteractable() => m_GroupsAllowInteraction && m_Interactable;
        protected override void OnDidApplyAnimationProperties() => OnSetProperty();

        protected override void OnEnable()
        {
            if (m_EnableCalled) return;
            base.OnEnable();
            if (s_SelectableCount == s_Selectables.Length) Array.Resize(ref s_Selectables, s_Selectables.Length * 2);
            if (EventSystem.current && EventSystem.current.currentSelectedGameObject == gameObject) hasSelection = true;
            m_CurrentIndex = s_SelectableCount;
            s_Selectables[m_CurrentIndex] = this;
            s_SelectableCount++;
            isPointerDown = false;
            m_GroupsAllowInteraction = CanvasGroup.AllowsInteraction(transform);
            DoStateTransition(currentSelectionState, true);
            m_EnableCalled = true;
        }

        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            OnCanvasGroupChanged();
        }

        void OnSetProperty() => DoStateTransition(currentSelectionState, false);

        protected override void OnDisable()
        {
            if (!m_EnableCalled) return;
            s_SelectableCount--;
            if (m_CurrentIndex >= 0 && m_CurrentIndex <= s_SelectableCount)
            {
                s_Selectables[s_SelectableCount].m_CurrentIndex = m_CurrentIndex;
                s_Selectables[m_CurrentIndex] = s_Selectables[s_SelectableCount];
            }
            s_Selectables[s_SelectableCount] = null;
            m_CurrentIndex = -1;
            InstantClearState();
            base.OnDisable();
            m_EnableCalled = false;
        }

        protected SelectionState currentSelectionState
        {
            get
            {
                if (!IsInteractable()) return SelectionState.Disabled;
                if (isPointerDown) return SelectionState.Pressed;
                if (hasSelection) return SelectionState.Selected;
                if (isPointerInside) return SelectionState.Highlighted;
                return SelectionState.Normal;
            }
        }

        protected virtual void InstantClearState()
        {
            isPointerInside = false; isPointerDown = false; hasSelection = false;
            switch (m_Transition)
            {
                case Transition.ColorTint: StartColorTween(Color.white, true); break;
                case Transition.SpriteSwap: DoSpriteSwap(null); break;
            }
        }

        protected virtual void DoStateTransition(SelectionState state, bool instant)
        {
            if (!gameObject.activeInHierarchy) return;
            Color tintColor; Sprite transitionSprite;
            switch (state)
            {
                case SelectionState.Normal: tintColor = m_Colors.normalColor; transitionSprite = null; break;
                case SelectionState.Highlighted: tintColor = m_Colors.highlightedColor; transitionSprite = m_SpriteState.highlightedSprite; break;
                case SelectionState.Pressed: tintColor = m_Colors.pressedColor; transitionSprite = m_SpriteState.pressedSprite; break;
                case SelectionState.Selected: tintColor = m_Colors.selectedColor; transitionSprite = m_SpriteState.selectedSprite; break;
                case SelectionState.Disabled: tintColor = m_Colors.disabledColor; transitionSprite = m_SpriteState.disabledSprite; break;
                default: tintColor = Color.black; transitionSprite = null; break;
            }
            switch (m_Transition)
            {
                case Transition.ColorTint: StartColorTween(tintColor * m_Colors.colorMultiplier, instant); break;
                case Transition.SpriteSwap: DoSpriteSwap(transitionSprite); break;
                case Transition.Animation: Log.NotYet("Selectable.Transition.Animation"); break;
            }
        }

        public Selectable FindSelectable(Vector3 dir)
        {
            dir = dir.normalized;
            var localDir = Quaternion.Inverse(transform.rotation) * dir;
            var pos = transform.TransformPoint(GetPointOnRectEdge(transform as RectTransform, localDir));
            float maxScore = Mathf.NegativeInfinity, maxFurthestScore = Mathf.NegativeInfinity;
            bool wantsWrapAround = navigation.wrapAround && (m_Navigation.mode == Navigation.Mode.Vertical || m_Navigation.mode == Navigation.Mode.Horizontal);
            Selectable bestPick = null, bestFurthestPick = null;
            for (int i = 0; i < s_SelectableCount; ++i)
            {
                var sel = s_Selectables[i];
                if (sel == this || !sel.IsInteractable() || sel.navigation.mode == Navigation.Mode.None) continue;
                var selRect = sel.transform as RectTransform;
                Vector3 selCenter = selRect != null ? (Vector3)selRect.rect.center : Vector3.zero;
                var myVector = sel.transform.TransformPoint(selCenter) - pos;
                float dot = Vector3.Dot(dir, myVector);
                if (wantsWrapAround && dot < 0)
                {
                    float furthest = -dot * myVector.sqrMagnitude;
                    if (furthest > maxFurthestScore) { maxFurthestScore = furthest; bestFurthestPick = sel; }
                    continue;
                }
                if (dot <= 0) continue;
                float score = dot / myVector.sqrMagnitude;
                if (score > maxScore) { maxScore = score; bestPick = sel; }
            }
            if (wantsWrapAround && bestPick == null) return bestFurthestPick;
            return bestPick;
        }

        static Vector3 GetPointOnRectEdge(RectTransform rect, Vector2 dir)
        {
            if (rect == null) return Vector3.zero;
            if (dir != Vector2.zero) dir /= Mathf.Max(Mathf.Abs(dir.x), Mathf.Abs(dir.y));
            var r = rect.rect;
            dir = r.center + Vector2.Scale(r.size, dir * 0.5f);
            return dir;
        }

        void Navigate(AxisEventData eventData, Selectable sel)
        {
            if (sel != null && sel.IsActive()) eventData.selectedObject = sel.gameObject;
        }

        public virtual Selectable FindSelectableOnLeft()
        {
            if (m_Navigation.mode == Navigation.Mode.Explicit) return m_Navigation.selectOnLeft;
            if ((m_Navigation.mode & Navigation.Mode.Horizontal) != 0) return FindSelectable(transform.rotation * Vector3.left);
            return null;
        }
        public virtual Selectable FindSelectableOnRight()
        {
            if (m_Navigation.mode == Navigation.Mode.Explicit) return m_Navigation.selectOnRight;
            if ((m_Navigation.mode & Navigation.Mode.Horizontal) != 0) return FindSelectable(transform.rotation * Vector3.right);
            return null;
        }
        public virtual Selectable FindSelectableOnUp()
        {
            if (m_Navigation.mode == Navigation.Mode.Explicit) return m_Navigation.selectOnUp;
            if ((m_Navigation.mode & Navigation.Mode.Vertical) != 0) return FindSelectable(transform.rotation * Vector3.up);
            return null;
        }
        public virtual Selectable FindSelectableOnDown()
        {
            if (m_Navigation.mode == Navigation.Mode.Explicit) return m_Navigation.selectOnDown;
            if ((m_Navigation.mode & Navigation.Mode.Vertical) != 0) return FindSelectable(transform.rotation * Vector3.down);
            return null;
        }

        public virtual void OnMove(AxisEventData eventData)
        {
            switch (eventData.moveDir)
            {
                case MoveDirection.Right: Navigate(eventData, FindSelectableOnRight()); break;
                case MoveDirection.Up: Navigate(eventData, FindSelectableOnUp()); break;
                case MoveDirection.Left: Navigate(eventData, FindSelectableOnLeft()); break;
                case MoveDirection.Down: Navigate(eventData, FindSelectableOnDown()); break;
            }
        }

        void StartColorTween(Color targetColor, bool instant)
        {
            if (m_TargetGraphic == null) return;
            m_TargetGraphic.CrossFadeColor(targetColor, instant ? 0f : m_Colors.fadeDuration, true, true);
        }
        void DoSpriteSwap(Sprite newSprite)
        {
            if (image == null) return;
            image.overrideSprite = newSprite;
        }

        protected bool IsHighlighted() => IsActive() && IsInteractable() && isPointerInside && !isPointerDown && !hasSelection;
        protected bool IsPressed() => IsActive() && IsInteractable() && isPointerDown;

        void EvaluateAndTransitionToSelectionState()
        {
            if (!IsActive() || !IsInteractable()) return;
            DoStateTransition(currentSelectionState, false);
        }

        public virtual void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            if (IsInteractable() && navigation.mode != Navigation.Mode.None && EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(gameObject, eventData);
            isPointerDown = true;
            EvaluateAndTransitionToSelectionState();
        }
        public virtual void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            isPointerDown = false;
            EvaluateAndTransitionToSelectionState();
        }
        public virtual void OnPointerEnter(PointerEventData eventData) { isPointerInside = true; EvaluateAndTransitionToSelectionState(); }
        public virtual void OnPointerExit(PointerEventData eventData) { isPointerInside = false; EvaluateAndTransitionToSelectionState(); }
        public virtual void OnSelect(BaseEventData eventData) { hasSelection = true; EvaluateAndTransitionToSelectionState(); }
        public virtual void OnDeselect(BaseEventData eventData) { hasSelection = false; EvaluateAndTransitionToSelectionState(); }

        public virtual void Select()
        {
            if (EventSystem.current == null || EventSystem.current.alreadySelecting) return;
            EventSystem.current.SetSelectedGameObject(gameObject);
        }

        /// <summary>Unity's editor-time Reset (wires targetGraphic); AddComponent skips it at runtime.</summary>
        protected virtual void Reset() { m_TargetGraphic = GetComponent<Graphic>(); }
    }

    [AttributeUsage(AttributeTargets.Class)] public sealed class SelectionBaseAttribute : Attribute { }

    // ------------------------------------------------------------------ Button
    [AddComponentMenu("UI/Button", 30)]
    public class Button : Selectable, IPointerClickHandler, ISubmitHandler
    {
        [Serializable] public class ButtonClickedEvent : UnityEvent { }
        [SerializeField] ButtonClickedEvent m_OnClick = new ButtonClickedEvent();

        protected Button() { }
        public ButtonClickedEvent onClick { get => m_OnClick; set => m_OnClick = value; }

        void Press()
        {
            if (!IsActive() || !IsInteractable()) return;
            m_OnClick.Invoke();
        }
        public virtual void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            Press();
        }
        public virtual void OnSubmit(BaseEventData eventData)
        {
            Press();
            if (!IsActive() || !IsInteractable()) return;
            DoStateTransition(SelectionState.Pressed, false);
            StartCoroutine(OnFinishSubmit());
        }
        IEnumerator OnFinishSubmit()
        {
            float fadeTime = colors.fadeDuration, elapsedTime = 0f;
            while (elapsedTime < fadeTime) { elapsedTime += Time.unscaledDeltaTime; yield return null; }
            DoStateTransition(currentSelectionState, false);
        }
    }

    // ------------------------------------------------------------------ Toggle / ToggleGroup
    [AddComponentMenu("UI/Toggle", 30)]
    [RequireComponent(typeof(RectTransform))]
    public class Toggle : Selectable, IPointerClickHandler, ISubmitHandler, ICanvasElement
    {
        public enum ToggleTransition { None, Fade }
        [Serializable] public class ToggleEvent : UnityEvent<bool> { }

        public ToggleTransition toggleTransition = ToggleTransition.Fade;
        public Graphic graphic;
        [SerializeField] ToggleGroup m_Group;
        public ToggleEvent onValueChanged = new ToggleEvent();
        [SerializeField] bool m_IsOn;

        protected Toggle() { }
        public ToggleGroup group { get => m_Group; set { SetToggleGroup(value, true); PlayEffect(true); } }
        public bool isOn { get => m_IsOn; set => Set(value); }
        public void SetIsOnWithoutNotify(bool value) => Set(value, false);

        public virtual void Rebuild(CanvasUpdate executing) { }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }

        protected override void OnDestroy() { if (m_Group != null) m_Group.EnsureValidState(); base.OnDestroy(); }
        protected override void OnEnable() { base.OnEnable(); SetToggleGroup(m_Group, false); PlayEffect(true); }
        protected override void OnDisable() { SetToggleGroup(null, false); base.OnDisable(); }
        protected override void OnDidApplyAnimationProperties()
        {
            if (graphic != null)
            {
                bool oldValue = !Mathf.Approximately(graphic.canvasRenderer.GetColor().a, 0);
                if (m_IsOn != oldValue) { m_IsOn = oldValue; Set(!oldValue); }
            }
            base.OnDidApplyAnimationProperties();
        }

        void SetToggleGroup(ToggleGroup newGroup, bool setMemberValue)
        {
            if (m_Group != null) m_Group.UnregisterToggle(this);
            if (setMemberValue) m_Group = newGroup;
            if (newGroup != null && IsActive()) newGroup.RegisterToggle(this);
            if (newGroup != null && isOn && IsActive()) newGroup.NotifyToggleOn(this);
        }

        void Set(bool value, bool sendCallback = true)
        {
            if (m_IsOn == value) return;
            m_IsOn = value;
            if (m_Group != null && m_Group.isActiveAndEnabled && IsActive())
            {
                if (m_IsOn || (!m_Group.AnyTogglesOn() && !m_Group.allowSwitchOff))
                {
                    m_IsOn = true;
                    m_Group.NotifyToggleOn(this, sendCallback);
                }
            }
            PlayEffect(toggleTransition == ToggleTransition.None);
            if (sendCallback) onValueChanged.Invoke(m_IsOn);
        }

        void PlayEffect(bool instant)
        {
            if (graphic == null) return;
            graphic.CrossFadeAlpha(m_IsOn ? 1f : 0f, instant ? 0f : 0.1f, true);
        }

        protected override void Start() { PlayEffect(true); }

        void InternalToggle()
        {
            if (!IsActive() || !IsInteractable()) return;
            isOn = !isOn;
        }
        public virtual void OnPointerClick(PointerEventData eventData) { if (eventData.button != PointerEventData.InputButton.Left) return; InternalToggle(); }
        public virtual void OnSubmit(BaseEventData eventData) => InternalToggle();
    }

    [AddComponentMenu("UI/Toggle Group", 31)]
    [DisallowMultipleComponent]
    public class ToggleGroup : UIBehaviour
    {
        [SerializeField] bool m_AllowSwitchOff = false;
        protected List<Toggle> m_Toggles = new List<Toggle>();
        public bool allowSwitchOff { get => m_AllowSwitchOff; set => m_AllowSwitchOff = value; }

        protected ToggleGroup() { }
        protected override void Start() { EnsureValidState(); base.Start(); }
        protected override void OnEnable() { EnsureValidState(); base.OnEnable(); }

        void ValidateToggleIsInGroup(Toggle toggle)
        {
            if (toggle == null || !m_Toggles.Contains(toggle)) throw new ArgumentException($"Toggle {toggle} is not part of ToggleGroup {this}");
        }
        public void NotifyToggleOn(Toggle toggle, bool sendCallback = true)
        {
            ValidateToggleIsInGroup(toggle);
            for (var i = 0; i < m_Toggles.Count; i++)
            {
                if (m_Toggles[i] == toggle) continue;
                if (sendCallback) m_Toggles[i].isOn = false; else m_Toggles[i].SetIsOnWithoutNotify(false);
            }
        }
        public void UnregisterToggle(Toggle toggle) { if (m_Toggles.Contains(toggle)) m_Toggles.Remove(toggle); }
        public void RegisterToggle(Toggle toggle) { if (!m_Toggles.Contains(toggle)) m_Toggles.Add(toggle); }
        public void EnsureValidState()
        {
            if (!allowSwitchOff && !AnyTogglesOn() && m_Toggles.Count != 0)
            {
                m_Toggles[0].isOn = true;
                NotifyToggleOn(m_Toggles[0]);
            }
            Toggle first = null;
            foreach (var t in m_Toggles)
            {
                if (!t.isOn) continue;
                if (first == null) first = t; else t.isOn = false;
            }
        }
        public bool AnyTogglesOn() { foreach (var t in m_Toggles) if (t.isOn) return true; return false; }
        public IEnumerable<Toggle> ActiveToggles() { foreach (var t in m_Toggles) if (t.isOn) yield return t; }
        public Toggle GetFirstActiveToggle() { foreach (var t in m_Toggles) if (t.isOn) return t; return null; }
        public void SetAllTogglesOff(bool sendCallback = true)
        {
            bool old = m_AllowSwitchOff;
            m_AllowSwitchOff = true;
            foreach (var t in m_Toggles) { if (sendCallback) t.isOn = false; else t.SetIsOnWithoutNotify(false); }
            m_AllowSwitchOff = old;
        }
    }

    // ------------------------------------------------------------------ Slider
    [AddComponentMenu("UI/Slider", 33)]
    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    public class Slider : Selectable, IDragHandler, IInitializePotentialDragHandler, ICanvasElement
    {
        public enum Direction { LeftToRight, RightToLeft, BottomToTop, TopToBottom }
        [Serializable] public class SliderEvent : UnityEvent<float> { }
        enum Axis { Horizontal = 0, Vertical = 1 }

        [SerializeField] RectTransform m_FillRect;
        [SerializeField] RectTransform m_HandleRect;
        [SerializeField] Direction m_Direction = Direction.LeftToRight;
        [SerializeField] float m_MinValue = 0;
        [SerializeField] float m_MaxValue = 1;
        [SerializeField] bool m_WholeNumbers = false;
        [SerializeField] protected float m_Value;
        [SerializeField] SliderEvent m_OnValueChanged = new SliderEvent();

        Image m_FillImage; Transform m_FillTransform; RectTransform m_FillContainerRect;
        Transform m_HandleTransform; RectTransform m_HandleContainerRect;
        Vector2 m_Offset = Vector2.zero;

        public RectTransform fillRect { get => m_FillRect; set { m_FillRect = value; UpdateCachedReferences(); UpdateVisuals(); } }
        public RectTransform handleRect { get => m_HandleRect; set { m_HandleRect = value; UpdateCachedReferences(); UpdateVisuals(); } }
        public Direction direction { get => m_Direction; set { if (m_Direction == value) return; m_Direction = value; UpdateVisuals(); } }
        public float minValue { get => m_MinValue; set { if (m_MinValue == value) return; m_MinValue = value; Set(m_Value); UpdateVisuals(); } }
        public float maxValue { get => m_MaxValue; set { if (m_MaxValue == value) return; m_MaxValue = value; Set(m_Value); UpdateVisuals(); } }
        public bool wholeNumbers { get => m_WholeNumbers; set { if (m_WholeNumbers == value) return; m_WholeNumbers = value; Set(m_Value); UpdateVisuals(); } }
        public virtual float value { get => wholeNumbers ? Mathf.Round(m_Value) : m_Value; set => Set(value); }
        public virtual void SetValueWithoutNotify(float input) => Set(input, false);
        public float normalizedValue
        {
            get => Mathf.Approximately(minValue, maxValue) ? 0 : Mathf.InverseLerp(minValue, maxValue, value);
            set => this.value = Mathf.Lerp(minValue, maxValue, value);
        }
        public SliderEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }
        float stepSize => wholeNumbers ? 1 : (maxValue - minValue) * 0.1f;

        protected Slider() { }

        public virtual void Rebuild(CanvasUpdate executing) { }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }

        protected override void OnEnable() { base.OnEnable(); UpdateCachedReferences(); Set(m_Value, false); UpdateVisuals(); }
        protected override void OnDisable() { base.OnDisable(); }
        protected override void OnDidApplyAnimationProperties() { m_Value = ClampValue(m_Value); UpdateVisuals(); base.OnDidApplyAnimationProperties(); }

        void UpdateCachedReferences()
        {
            if (m_FillRect && m_FillRect != (RectTransform)transform)
            {
                m_FillTransform = m_FillRect.transform;
                m_FillImage = m_FillRect.GetComponent<Image>();
                m_FillContainerRect = m_FillTransform.parent as RectTransform;
            }
            else { m_FillRect = null; m_FillContainerRect = null; m_FillImage = null; }
            if (m_HandleRect && m_HandleRect != (RectTransform)transform)
            {
                m_HandleTransform = m_HandleRect.transform;
                m_HandleContainerRect = m_HandleTransform.parent as RectTransform;
            }
            else { m_HandleRect = null; m_HandleContainerRect = null; }
        }

        float ClampValue(float input)
        {
            float newValue = Mathf.Clamp(input, minValue, maxValue);
            if (wholeNumbers) newValue = Mathf.Round(newValue);
            return newValue;
        }

        protected virtual void Set(float input, bool sendCallback = true)
        {
            float newValue = ClampValue(input);
            if (m_Value == newValue) return;
            m_Value = newValue;
            UpdateVisuals();
            if (sendCallback) m_OnValueChanged.Invoke(newValue);
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            if (!IsActive()) return;
            UpdateVisuals();
        }

        Axis axis => (m_Direction == Direction.LeftToRight || m_Direction == Direction.RightToLeft) ? Axis.Horizontal : Axis.Vertical;
        bool reverseValue => m_Direction == Direction.RightToLeft || m_Direction == Direction.TopToBottom;

        void UpdateVisuals()
        {
            if (m_FillContainerRect != null && m_FillRect != null)
            {
                var anchorMin = Vector2.zero; var anchorMax = Vector2.one;
                if (m_FillImage != null && m_FillImage.type == Image.Type.Filled) m_FillImage.fillAmount = normalizedValue;
                else if (reverseValue) anchorMin[(int)axis] = 1 - normalizedValue;
                else anchorMax[(int)axis] = normalizedValue;
                m_FillRect.anchorMin = anchorMin;
                m_FillRect.anchorMax = anchorMax;
            }
            if (m_HandleContainerRect != null && m_HandleRect != null)
            {
                var anchorMin = Vector2.zero; var anchorMax = Vector2.one;
                anchorMin[(int)axis] = anchorMax[(int)axis] = reverseValue ? (1 - normalizedValue) : normalizedValue;
                m_HandleRect.anchorMin = anchorMin;
                m_HandleRect.anchorMax = anchorMax;
            }
        }

        void UpdateDrag(PointerEventData eventData, Camera cam)
        {
            var clickRect = m_HandleContainerRect ?? m_FillContainerRect;
            if (clickRect == null || clickRect.rect.size[(int)axis] <= 0) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(clickRect, eventData.position, cam, out var localCursor)) return;
            localCursor -= clickRect.rect.position;
            float val = Mathf.Clamp01((localCursor - m_Offset)[(int)axis] / clickRect.rect.size[(int)axis]);
            normalizedValue = reverseValue ? 1f - val : val;
        }

        bool MayDrag(PointerEventData eventData) => IsActive() && IsInteractable() && eventData.button == PointerEventData.InputButton.Left;

        public override void OnPointerDown(PointerEventData eventData)
        {
            if (!MayDrag(eventData)) return;
            base.OnPointerDown(eventData);
            m_Offset = Vector2.zero;
            if (m_HandleContainerRect != null && RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, eventData.pointerPressRaycast.screenPosition, eventData.enterEventCamera))
            {
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(m_HandleRect, eventData.pointerPressRaycast.screenPosition, eventData.pressEventCamera, out var localMousePos))
                    m_Offset = localMousePos;
            }
            else UpdateDrag(eventData, eventData.pressEventCamera);
        }
        public virtual void OnDrag(PointerEventData eventData) { if (!MayDrag(eventData)) return; UpdateDrag(eventData, eventData.pressEventCamera); }

        public override void OnMove(AxisEventData eventData)
        {
            if (!IsActive() || !IsInteractable()) { base.OnMove(eventData); return; }
            switch (eventData.moveDir)
            {
                case MoveDirection.Left:
                    if (axis == Axis.Horizontal && FindSelectableOnLeft() == null) Set(reverseValue ? value + stepSize : value - stepSize); else base.OnMove(eventData);
                    break;
                case MoveDirection.Right:
                    if (axis == Axis.Horizontal && FindSelectableOnRight() == null) Set(reverseValue ? value - stepSize : value + stepSize); else base.OnMove(eventData);
                    break;
                case MoveDirection.Up:
                    if (axis == Axis.Vertical && FindSelectableOnUp() == null) Set(reverseValue ? value - stepSize : value + stepSize); else base.OnMove(eventData);
                    break;
                case MoveDirection.Down:
                    if (axis == Axis.Vertical && FindSelectableOnDown() == null) Set(reverseValue ? value + stepSize : value - stepSize); else base.OnMove(eventData);
                    break;
            }
        }
        public override Selectable FindSelectableOnLeft() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnLeft();
        public override Selectable FindSelectableOnRight() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnRight();
        public override Selectable FindSelectableOnUp() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnUp();
        public override Selectable FindSelectableOnDown() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnDown();
        public virtual void OnInitializePotentialDrag(PointerEventData eventData) { eventData.useDragThreshold = false; }

        public void SetDirection(Direction direction, bool includeRectLayouts)
        {
            var oldAxis = axis; bool oldReverse = reverseValue;
            this.direction = direction;
            if (!includeRectLayouts) return;
            if (axis != oldAxis) RectTransformUtility.FlipLayoutAxes(transform as RectTransform, true, true);
            if (reverseValue != oldReverse) RectTransformUtility.FlipLayoutOnAxis(transform as RectTransform, (int)axis, true, true);
        }
    }

    // ------------------------------------------------------------------ Scrollbar
    [AddComponentMenu("UI/Scrollbar", 34)]
    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    public class Scrollbar : Selectable, IBeginDragHandler, IDragHandler, IInitializePotentialDragHandler, ICanvasElement
    {
        public enum Direction { LeftToRight, RightToLeft, BottomToTop, TopToBottom }
        [Serializable] public class ScrollEvent : UnityEvent<float> { }
        enum Axis { Horizontal = 0, Vertical = 1 }

        [SerializeField] RectTransform m_HandleRect;
        [SerializeField] Direction m_Direction = Direction.LeftToRight;
        [Range(0f, 1f)] [SerializeField] float m_Value;
        [Range(0f, 1f)] [SerializeField] float m_Size = 0.2f;
        [Range(0, 11)] [SerializeField] int m_NumberOfSteps = 0;
        [SerializeField] ScrollEvent m_OnValueChanged = new ScrollEvent();

        RectTransform m_ContainerRect;
        Vector2 m_Offset = Vector2.zero;
        bool isPointerDownAndNotDragging;

        public RectTransform handleRect { get => m_HandleRect; set { m_HandleRect = value; UpdateCachedReferences(); UpdateVisuals(); } }
        public Direction direction { get => m_Direction; set { if (m_Direction == value) return; m_Direction = value; UpdateVisuals(); } }
        public float value
        {
            get
            {
                float val = m_Value;
                if (m_NumberOfSteps > 1) val = Mathf.Round(val * (m_NumberOfSteps - 1)) / (m_NumberOfSteps - 1);
                return val;
            }
            set => Set(value);
        }
        public virtual void SetValueWithoutNotify(float input) => Set(input, false);
        public float size { get => m_Size; set { value = Mathf.Clamp01(value); if (m_Size == value) return; m_Size = value; UpdateVisuals(); } }
        public int numberOfSteps { get => m_NumberOfSteps; set { if (m_NumberOfSteps == value) return; m_NumberOfSteps = value; Set(m_Value); UpdateVisuals(); } }
        public ScrollEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }
        float stepSize => m_NumberOfSteps > 1 ? 1f / (m_NumberOfSteps - 1) : 0.1f;

        protected Scrollbar() { }

        public virtual void Rebuild(CanvasUpdate executing) { }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }

        protected override void OnEnable() { base.OnEnable(); UpdateCachedReferences(); Set(m_Value, false); UpdateVisuals(); }
        protected override void OnDisable() { base.OnDisable(); }

        void UpdateCachedReferences()
        {
            if (m_HandleRect && m_HandleRect.parent != null) m_ContainerRect = m_HandleRect.parent.GetComponent<RectTransform>();
            else m_ContainerRect = null;
        }

        void Set(float input, bool sendCallback = true)
        {
            float currentValue = m_Value;
            m_Value = Mathf.Clamp01(input);
            if (currentValue == value) return;
            UpdateVisuals();
            if (sendCallback) m_OnValueChanged.Invoke(value);
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            if (!IsActive()) return;
            UpdateVisuals();
        }

        Axis axis => (m_Direction == Direction.LeftToRight || m_Direction == Direction.RightToLeft) ? Axis.Horizontal : Axis.Vertical;
        bool reverseValue => m_Direction == Direction.RightToLeft || m_Direction == Direction.TopToBottom;

        void UpdateVisuals()
        {
            if (m_ContainerRect == null || m_HandleRect == null) return;
            var anchorMin = Vector2.zero; var anchorMax = Vector2.one;
            float movement = Mathf.Clamp01(value) * (1 - size);
            if (reverseValue) { anchorMin[(int)axis] = 1 - movement - size; anchorMax[(int)axis] = 1 - movement; }
            else { anchorMin[(int)axis] = movement; anchorMax[(int)axis] = movement + size; }
            m_HandleRect.anchorMin = anchorMin;
            m_HandleRect.anchorMax = anchorMax;
        }

        void UpdateDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || m_ContainerRect == null) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(m_ContainerRect, eventData.position, eventData.pressEventCamera, out var localCursor)) return;
            var handleCenterRelativeToContainerCorner = localCursor - m_Offset - m_ContainerRect.rect.position;
            var handleCorner = handleCenterRelativeToContainerCorner - (m_HandleRect.rect.size - m_HandleRect.sizeDelta) * 0.5f;
            float parentSize = axis == 0 ? m_ContainerRect.rect.width : m_ContainerRect.rect.height;
            float remainingSize = parentSize * (1 - size);
            if (remainingSize <= 0) return;
            switch (m_Direction)
            {
                case Direction.LeftToRight: Set(Mathf.Clamp01(handleCorner.x / remainingSize)); break;
                case Direction.RightToLeft: Set(Mathf.Clamp01(1f - handleCorner.x / remainingSize)); break;
                case Direction.BottomToTop: Set(Mathf.Clamp01(handleCorner.y / remainingSize)); break;
                case Direction.TopToBottom: Set(Mathf.Clamp01(1f - handleCorner.y / remainingSize)); break;
            }
        }

        bool MayDrag(PointerEventData eventData) => IsActive() && IsInteractable() && eventData.button == PointerEventData.InputButton.Left;

        public virtual void OnBeginDrag(PointerEventData eventData)
        {
            isPointerDownAndNotDragging = false;
            if (!MayDrag(eventData) || m_ContainerRect == null) return;
            m_Offset = Vector2.zero;
            if (RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, eventData.pointerPressRaycast.screenPosition, eventData.enterEventCamera))
            {
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(m_HandleRect, eventData.pointerPressRaycast.screenPosition, eventData.pressEventCamera, out var localMousePos))
                    m_Offset = localMousePos - m_HandleRect.rect.center;
            }
        }
        public virtual void OnDrag(PointerEventData eventData) { if (!MayDrag(eventData)) return; if (m_ContainerRect != null) UpdateDrag(eventData); }

        public override void OnPointerDown(PointerEventData eventData)
        {
            if (!MayDrag(eventData)) return;
            base.OnPointerDown(eventData);
            isPointerDownAndNotDragging = true;
            // a click on the track pages toward the pointer
            if (m_HandleRect != null && !RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, eventData.position, eventData.enterEventCamera)
                && RectTransformUtility.ScreenPointToLocalPointInRectangle(m_HandleRect, eventData.position, eventData.pressEventCamera, out var localMousePos))
            {
                float axisCoordinate = axis == 0 ? localMousePos.x : localMousePos.y;
                float change = axisCoordinate < 0 ? size : -size;
                value += reverseValue ? change : -change;
            }
        }
        public override void OnPointerUp(PointerEventData eventData) { base.OnPointerUp(eventData); isPointerDownAndNotDragging = false; }

        public override void OnMove(AxisEventData eventData)
        {
            if (!IsActive() || !IsInteractable()) { base.OnMove(eventData); return; }
            switch (eventData.moveDir)
            {
                case MoveDirection.Left: if (axis == Axis.Horizontal && FindSelectableOnLeft() == null) Set(Mathf.Clamp01(reverseValue ? value + stepSize : value - stepSize)); else base.OnMove(eventData); break;
                case MoveDirection.Right: if (axis == Axis.Horizontal && FindSelectableOnRight() == null) Set(Mathf.Clamp01(reverseValue ? value - stepSize : value + stepSize)); else base.OnMove(eventData); break;
                case MoveDirection.Up: if (axis == Axis.Vertical && FindSelectableOnUp() == null) Set(Mathf.Clamp01(reverseValue ? value - stepSize : value + stepSize)); else base.OnMove(eventData); break;
                case MoveDirection.Down: if (axis == Axis.Vertical && FindSelectableOnDown() == null) Set(Mathf.Clamp01(reverseValue ? value + stepSize : value - stepSize)); else base.OnMove(eventData); break;
            }
        }
        public override Selectable FindSelectableOnLeft() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnLeft();
        public override Selectable FindSelectableOnRight() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnRight();
        public override Selectable FindSelectableOnUp() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnUp();
        public override Selectable FindSelectableOnDown() => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnDown();
        public virtual void OnInitializePotentialDrag(PointerEventData eventData) { eventData.useDragThreshold = false; }

        public void SetDirection(Direction direction, bool includeRectLayouts)
        {
            var oldAxis = axis; bool oldReverse = reverseValue;
            this.direction = direction;
            if (!includeRectLayouts) return;
            if (axis != oldAxis) RectTransformUtility.FlipLayoutAxes(transform as RectTransform, true, true);
            if (reverseValue != oldReverse) RectTransformUtility.FlipLayoutOnAxis(transform as RectTransform, (int)axis, true, true);
        }
    }
}
