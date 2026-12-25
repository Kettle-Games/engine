using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>What a game asks of its window: the mouse held for mouse-look, the cursor shown or hidden, fullscreen or
/// windowed, a size, vertical sync, and the display's sizes. Each does nothing without a window (headless).</summary>
public sealed unsafe partial class GpuDevice
{
    public enum WindowMode { ExclusiveFullscreen, BorderlessFullscreen, Maximized, Windowed }

    /// <summary>Mouse-look: the cursor hidden and held, the mouse reporting only movement (<see cref="Mouse.Delta"/>).</summary>
    public void CaptureMouse(bool on) { if (Window != null) SDL_SetWindowRelativeMouseMode(Window, on); }

    public void ShowCursor(bool on) { if (Window == null) return; if (on) SDL_ShowCursor(); else SDL_HideCursor(); }

    /// <summary>Whether the window has the keyboard.</summary>
    public bool Focused => Window == null || (SDL_GetWindowFlags(Window) & SDL_WindowFlags.SDL_WINDOW_INPUT_FOCUS) != 0;

    /// <summary>The window's mode as last asked (headless too, where there's no window to change).</summary>
    public WindowMode Mode { get; private set; }

    /// <summary>Whether the window covers its display (borderless or exclusive).</summary>
    public bool Fullscreen => Mode is WindowMode.BorderlessFullscreen or WindowMode.ExclusiveFullscreen;

    /// <summary>Borderless fullscreen on the display the window is on, or back to a window (F11, Alt+Enter).</summary>
    public void ToggleFullscreen() => SetWindowMode(Fullscreen ? WindowMode.Windowed : WindowMode.BorderlessFullscreen);

    public void SetWindowMode(WindowMode mode)
    {
        Mode = mode;
        if (Window == null) return;
        switch (mode)
        {
            case WindowMode.ExclusiveFullscreen:
            {
                // the display's own mode, at the window's size if the display offers it
                var display = SDL_GetDisplayForWindow(Window);
                SDL_DisplayMode closest;
                int w, h;
                SDL_GetWindowSize(Window, &w, &h);
                if (SDL_GetClosestFullscreenDisplayMode(display, w, h, 0, false, &closest)) SDL_SetWindowFullscreenMode(Window, &closest);
                else SDL_SetWindowFullscreenMode(Window, SDL_GetDesktopDisplayMode(display));
                SDL_SetWindowFullscreen(Window, true);
                break;
            }
            case WindowMode.BorderlessFullscreen:
                SDL_SetWindowFullscreenMode(Window, null);
                SDL_SetWindowFullscreen(Window, true);
                break;
            case WindowMode.Maximized:
                SDL_SetWindowFullscreen(Window, false);
                SDL_MaximizeWindow(Window);
                break;
            default:
                SDL_SetWindowFullscreen(Window, false);
                SDL_RestoreWindow(Window);
                break;
        }
    }

    /// <summary>Sizes the window (in exclusive fullscreen, picks the display mode nearest that size).</summary>
    public void SetWindowSize(int width, int height)
    {
        if (Window == null || width <= 0 || height <= 0) return;
        if ((SDL_GetWindowFlags(Window) & SDL_WindowFlags.SDL_WINDOW_FULLSCREEN) != 0 && SDL_GetWindowFullscreenMode(Window) != null)
        {
            SDL_DisplayMode closest;
            if (SDL_GetClosestFullscreenDisplayMode(SDL_GetDisplayForWindow(Window), width, height, 0, false, &closest))
                SDL_SetWindowFullscreenMode(Window, &closest);
            return;
        }
        SDL_SetWindowSize(Window, width, height);
    }

    /// <summary>Waits for the display between frames (on), or shows each as it's ready (off, where the driver can).</summary>
    public void SetVSync(bool on) { if (Window != null) Back.SetVSync(Window, on); }

    /// <summary>The fullscreen sizes the window's display offers, largest first, and the display's own.</summary>
    public (int Width, int Height, int Hz)[] DisplayModes(out (int Width, int Height, int Hz) desktop)
    {
        desktop = (Width, Height, 60);
        if (Window == null) return [];
        var display = SDL_GetDisplayForWindow(Window);
        if (SDL_GetDesktopDisplayMode(display) is var d && d != null) desktop = (d->w, d->h, (int)MathF.Round(d->refresh_rate));
        int count;
        var modes = SDL_GetFullscreenDisplayModes(display, &count);
        if (modes == null) return [];
        var list = new (int, int, int)[count];
        for (int i = 0; i < count; i++) list[i] = (modes[i]->w, modes[i]->h, (int)MathF.Round(modes[i]->refresh_rate));
        SDL_free(modes);
        return list;
    }

    /// <summary>The system's folder picker, over the window: <paramref name="chosen"/> gets the folder, or null if
    /// none was chosen (or there is no window). It may be called on another thread, while events are pumped.</summary>
    public void ChooseFolder(string start, Action<string> chosen)
    {
        if (Window == null) { chosen(null); return; }
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(chosen);
        SDL_ShowOpenFolderDialog(&FolderChosen, System.Runtime.InteropServices.GCHandle.ToIntPtr(handle), Window,
            Directory.Exists(start) ? start : null, false);
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void FolderChosen(IntPtr user, byte** files, int filter)
    {
        var handle = System.Runtime.InteropServices.GCHandle.FromIntPtr(user);
        var chosen = (Action<string>)handle.Target!;
        handle.Free();
        string folder = files != null && files[0] != null ? System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)files[0]) : null;
        // an exception can't cross the native code that called this (it would end the process): the next Pump throws it
        try { chosen(folder); }
        catch (Exception e) { Interlocked.CompareExchange(ref fromCallback, System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e), null); }
    }

    static System.Runtime.ExceptionServices.ExceptionDispatchInfo fromCallback;

    static void RethrowFromCallback()
    {
        if (fromCallback != null) Interlocked.Exchange(ref fromCallback, null)?.Throw();
    }

    /// <summary>The system clipboard's text ("" if none).</summary>
    public static string ClipboardText
    {
        get => SDL_GetClipboardText() ?? "";
        set => SDL_SetClipboardText(value ?? "");
    }
}
