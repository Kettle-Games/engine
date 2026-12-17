using System;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Process-wide state the compat layer needs from the host.</summary>
    public static class Engine
    {
        public static EngineOptions Options;
        public static string ProjectRoot = ".";
        public static bool QuitRequested;
        public static void RequestQuit() { if (Application.RaiseWantsToQuit()) QuitRequested = true; }
    }

    /// <summary>Builds primitives (GameObject.CreatePrimitive). Set by the rendering/physics compat once Mesh and colliders exist.</summary>
    public static class Primitives
    {
        public static Func<PrimitiveType, GameObject> Builder;
        public static GameObject Create(PrimitiveType type)
        {
            if (Builder != null) return Builder(type);
            Log.NotYet("GameObject.CreatePrimitive");
            return new GameObject(type.ToString());
        }
    }
}
