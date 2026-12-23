using static SDL.SDL3;

namespace Kettle.Platform;

public sealed unsafe partial class GpuDevice
{
    /// <summary>The system's own error box, for a program that can't draw its own words any more. It waits for OK; without
    /// a window (headless) it does nothing.</summary>
    public void ShowError(string title, string text)
    {
        if (Window != null) SDL_ShowSimpleMessageBox(SDL.SDL_MessageBoxFlags.SDL_MESSAGEBOX_ERROR, title, text, Window);
    }
}
