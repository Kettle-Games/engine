using System;
using Kettle.Render;
using SDL;
using UnityEngine;
using static SDL.SDL3;

namespace Kettle.Compat
{
    /// <summary>Wires the engine subsystems to the compat layer and runs one host frame:
    /// events → input → player loop (scripts, physics, render hooks) → present.</summary>
    public static unsafe class HostSystems
    {
        public static GpuDevice Gpu;
        public static EngineOptions Options;
        public static event Action<GpuDevice> RenderFrame;      // the scene renderer bridge
        public static event Action<IntPtr> SdlEvent;            // input, editor (SDL_Event*)
        public static event Action BeforeFrame, AfterFrame, OnShutdown, BeforePump, AfterPump;
        /// <summary>After the pump, before the game's input devices read the hub: the editor takes the input it wants.</summary>
        public static event Action BeforeGameInput;
        /// <summary>After the game's frame is drawn, before present: tools drawn over everything (the editor).</summary>
        public static event Action<GpuDevice> Overlay;
        internal static void RaiseBeforeGameInput() => BeforeGameInput?.Invoke();

        public static void Init(GpuDevice gpu, EngineOptions options)
        {
            Gpu = gpu; Options = options;
            InitAreas?.Invoke();
        }

        /// <summary>Area initialisers (graphics, physics, audio, input, net, UI, editor) register here.</summary>
        public static Action InitAreas;

        public static void PumpEvents(GpuDevice gpu)
        {
            BeforePump?.Invoke();
            SDL_Event e;
            while (SDL_PollEvent(&e))
            {
                if (e.type == (uint)SDL_EventType.SDL_EVENT_QUIT) Engine.RequestQuit();
                else if (e.type == (uint)SDL_EventType.SDL_EVENT_WINDOW_FOCUS_GAINED) Application.RaiseFocus(true);
                else if (e.type == (uint)SDL_EventType.SDL_EVENT_WINDOW_FOCUS_LOST) Application.RaiseFocus(false);
                SdlEvent?.Invoke((IntPtr)(&e));
            }
            AfterPump?.Invoke();
        }

        /// <summary>The editor's game speed (slow motion): scales the frame's time before the game sees it.</summary>
        public static float TimeScale = 1f;

        public static void Frame(GpuDevice gpu, float dt, string screenshot)
        {
            dt *= TimeScale;
            long t0 = FrameTimes.Now();
            BeforeFrame?.Invoke();
            gpu.BeginFrame();
            PlayerLoop.Render = () => RenderFrame?.Invoke(gpu);
            PlayerLoop.Frame(dt);
            Overlay?.Invoke(gpu);
            long tg = FrameTimes.Now();
            gpu.EndFrame(screenshot);
            FrameTimes.Add(FrameTimes.Section.GpuSubmit, tg);
            AfterFrame?.Invoke();
            FrameTimes.EndFrame(t0);
        }

        public static void Shutdown()
        {
            PlayerLoop.Broadcast(m => m.OnApplicationQuit);
            OnShutdown?.Invoke();
        }
    }
}
