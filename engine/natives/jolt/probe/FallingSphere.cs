// The spike's proof: one sphere dropped on a box, 60 steps at 60 Hz, its height printed each step. The same file runs
// on Linux x64 (official JoltPhysics.Native), in a browser (our wasm joltc) and in the iOS simulator (our iOS joltc);
// the printed lines must match. Heights are printed round-trip ("R") with their bits, so a match is exact or not.
using System;
using System.Numerics;
using JoltPhysicsSharp;

namespace Kettle.JoltProbe;

public static class FallingSphere
{
    public static int Run(Action<string> print)
    {
        string runtime = Type.GetType("Mono.RuntimeStructs") != null ? "Mono" : System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? "CoreCLR" : "NativeAOT";
        print($"jolt-probe on {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier} ({runtime})");
        if (!JoltPhysicsSharp.Foundation.Init(false)) { print("Foundation.Init failed"); return 1; }

        var broad = new BroadPhaseLayerInterfaceTable(2, 2);
        broad.MapObjectToBroadPhaseLayer(0, 0);   // static
        broad.MapObjectToBroadPhaseLayer(1, 1);   // moving
        var pairs = new ObjectLayerPairFilterTable(2);
        pairs.EnableCollision(0, 1);
        pairs.EnableCollision(1, 1);
        var vsBroad = new ObjectVsBroadPhaseLayerFilterTable(broad, 2, pairs, 2);

        using var system = new PhysicsSystem(new PhysicsSystemSettings
        {
            MaxBodies = 64, MaxBodyPairs = 64, MaxContactConstraints = 64,
            ObjectLayerPairFilter = pairs, BroadPhaseLayerInterface = broad, ObjectVsBroadPhaseLayerFilter = vsBroad,
        });
        // the browser build is single-threaded: no worker threads, jobs run on the calling thread
        var cfg = new JobSystemThreadPoolConfig { maxJobs = 64, maxBarriers = 4, numThreads = OperatingSystem.IsBrowser() ? 0 : 2 };
        using var jobs = new JobSystemThreadPool(cfg);
        using var temp = TempAllocator.CreateImplWithMallocFallback(1024 * 1024);

        var bodies = system.BodyInterface;
        using (var box = new BodyCreationSettings(new BoxShape(new Vector3(5f, 0.5f, 5f)), new Vector3(0, -0.5f, 0), Quaternion.Identity, MotionType.Static, 0))
            bodies.CreateAndAddBody(box, Activation.DontActivate);
        BodyID sphere;
        using (var ball = new BodyCreationSettings(new SphereShape(0.5f), new Vector3(0, 2f, 0), Quaternion.Identity, MotionType.Dynamic, 1))
            sphere = bodies.CreateAndAddBody(ball, Activation.Activate);

        uint hash = 2166136261;
        for (int step = 1; step <= 60; step++)
        {
            var err = system.Update(1f / 60f, 1, temp, jobs);
            if (err != PhysicsUpdateError.None) { print($"step {step}: update error {err}"); return 1; }
            float y = bodies.GetCenterOfMassPosition(sphere).Y;
            uint bits = BitConverter.SingleToUInt32Bits(y);
            hash = (hash ^ bits) * 16777619;
            print($"step {step,2} y={y.ToString("R", System.Globalization.CultureInfo.InvariantCulture)} bits={bits:x8}");
        }
        print($"jolt-probe done hash={hash:x8}");
        return 0;
    }
}
