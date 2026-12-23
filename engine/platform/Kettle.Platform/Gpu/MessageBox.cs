using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

public sealed unsafe partial class GpuDevice
{
    /// <summary>The system's own error box, for a program that can't draw its own words any more. It waits for OK; without
    /// a window (headless) it does nothing.</summary>
    public void ShowError(string title, string text)
    {
        if (Window != null) SDL_ShowSimpleMessageBox(SDL_MessageBoxFlags.SDL_MESSAGEBOX_ERROR, title, text, Window);
    }

    /// <summary>A question in the system's own box, from a program with no window: whether the first answer was chosen
    /// (false where no box can be shown).</summary>
    public static bool Ask(string title, string text, string yes, string no)
    {
        fixed (byte* t = Utf8(title), m = Utf8(text), y = Utf8(yes), n = Utf8(no))
        {
            var buttons = stackalloc SDL_MessageBoxButtonData[2];
            buttons[0] = new SDL_MessageBoxButtonData { flags = SDL_MessageBoxButtonFlags.SDL_MESSAGEBOX_BUTTON_RETURNKEY_DEFAULT, buttonID = 1, text = y };
            buttons[1] = new SDL_MessageBoxButtonData { flags = SDL_MessageBoxButtonFlags.SDL_MESSAGEBOX_BUTTON_ESCAPEKEY_DEFAULT, buttonID = 0, text = n };
            var box = new SDL_MessageBoxData { flags = SDL_MessageBoxFlags.SDL_MESSAGEBOX_ERROR, title = t, message = m, numbuttons = 2, buttons = buttons };
            int chosen = 0;
            return SDL_ShowMessageBox(&box, &chosen) && chosen == 1;
        }
    }

    static byte[] Utf8(string s) => System.Text.Encoding.UTF8.GetBytes(s + "\0");
}

/// <summary>The GPU's device is gone (a driver update, reset or crash; a laptop's GPU switched off): nothing made on it
/// draws again, and only a new device, with everything loaded anew, does.</summary>
public sealed class GpuDeviceLostException(string message) : InvalidOperationException(message);
