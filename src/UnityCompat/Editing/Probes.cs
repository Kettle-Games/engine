using System.Diagnostics;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>For checks of safe live edits: a behaviour that makes every frame slow (busy-waits).</summary>
    public sealed class SlowProbe : MonoBehaviour
    {
        public float busyMs = 60f;
        void Update() { var s = Stopwatch.StartNew(); while (s.Elapsed.TotalMilliseconds < busyMs) { } }
    }

    /// <summary>For checks of safe live edits: a behaviour that throws every frame.</summary>
    public sealed class ThrowProbe : MonoBehaviour
    {
        void Update() => throw new System.InvalidOperationException("ThrowProbe: thrown on purpose");
    }
}
