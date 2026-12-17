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

        public static void Frame(GpuDevice gpu, float dt, string screenshot)
        {
            BeforeFrame?.Invoke();
            gpu.BeginFrame();
            PlayerLoop.Render = () => RenderFrame?.Invoke(gpu);
            PlayerLoop.Frame(dt);
            gpu.EndFrame(screenshot);
            AfterFrame?.Invoke();
        }

        public static void Shutdown()
        {
            PlayerLoop.Broadcast(m => m.OnApplicationQuit);
            OnShutdown?.Invoke();
        }
    }
}
