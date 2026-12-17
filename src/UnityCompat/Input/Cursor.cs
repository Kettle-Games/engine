using Kettle.Input;

namespace UnityEngine
{
    public enum CursorLockMode { None = 0, Locked = 1, Confined = 2 }
    public enum CursorMode { Auto = 0, ForceSoftware = 1 }

    /// <summary>The OS cursor. Kettle records the request in InputHub (CursorLocked / CursorVisible); the host applies
    /// it each frame with InputHub.ApplyToWindow (SDL relative mouse mode / show / hide).</summary>
    public static class Cursor
    {
        static CursorLockMode lockMode;

        public static CursorLockMode lockState
        {
            get => lockMode;
            set { lockMode = value; InputHub.CursorLocked = value == CursorLockMode.Locked; }
        }

        public static bool visible
        {
            get => InputHub.CursorVisible;
            set => InputHub.CursorVisible = value;
        }

        public static void SetCursor(Texture2D texture, Vector2 hotspot, CursorMode cursorMode)
        {
            if (texture != null) Kettle.Log.NotYet("Cursor.SetCursor (custom cursor images)");
        }
    }
}
