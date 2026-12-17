using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;

namespace Kettle.Compat
{
    /// <summary>
    /// Connects the Input area's InputSystemUIInputModule (which reads devices and reports edges through
    /// <see cref="IKettlePointerSink"/>) to the EventSystem: the events go to the current EventSystem's
    /// current module; button edges are processed immediately, and one pointer pass (hover, drag, scroll)
    /// runs after the module's Process each frame. Installed as InputSystemUIInputModule.DefaultSink.
    /// </summary>
    public sealed class UIInputSink : IKettlePointerSink
    {
        public static readonly UIInputSink Instance = new UIInputSink();

        /// <summary>Makes the EventSystem the default sink of every InputSystemUIInputModule.</summary>
        public static void Install() { if (InputSystemUIInputModule.DefaultSink == null) InputSystemUIInputModule.DefaultSink = Instance; }

        static BaseInputModule Module
        {
            get
            {
                var es = EventSystem.current;
                return es != null ? es.currentInputModule : null;
            }
        }

        public void PointerMove(Vector2 screenPosition, Vector2 delta) => Module?.SinkPointerMove(screenPosition);
        public void PointerButton(int button, bool down, Vector2 screenPosition) => Module?.SinkButton(button, down, screenPosition);
        public void Scroll(Vector2 screenPosition, Vector2 scrollDelta) => Module?.SinkScroll(screenPosition, scrollDelta);
        public void Move(Vector2 direction) => Module?.SinkMove(direction);
        public void Submit() => Module?.SinkSubmitOrCancel(true);
        public void Cancel() => Module?.SinkSubmitOrCancel(false);
    }
}
