using System.Numerics;

namespace Kettle.Net;

/// <summary>The session's side of <see cref="PredictedMovement{TInput}"/> (inputs in, states out), without the input type.</summary>
public abstract class PredictedBase : NetworkBehaviour
{
    internal abstract void ReadInputs(NetReader r);
    internal abstract void ReadState(NetReader r);
    internal abstract void Reset();
}

/// <summary>
/// Host-authoritative movement that the owner doesn't wait for. Each fixed step the owner reads its input
/// (<see cref="ReadInput"/>), moves at once (<see cref="Simulate"/>) and sends the input to the host, together with the
/// few before it in case some are lost. The host runs the same inputs in the same order, sends the poses on to
/// everyone (the object's <see cref="NetworkTransform"/>, which must be host-moved), and tells the owner the result
/// and the step it reached. If that differs from what the owner predicted for that step, the owner takes the host's
/// state and runs its later inputs again on top (<see cref="Corrections"/> counts these). Other players see the host's
/// poses, interpolated. The host's own object, and every object offline, simply runs its input each step.
/// <para><see cref="Simulate"/> must depend only on the input, the state (the transform and <see cref="Velocity"/>) and
/// the step's length, so that the host and the owner get the same result from the same inputs.</para>
/// Nothing here allocates per step.
/// </summary>
public abstract class PredictedMovement<TInput> : PredictedBase where TInput : unmanaged
{
    /// <summary>How many earlier inputs go with each (a lost packet is covered by the next ones).</summary>
    public int inputRedundancy = 4;
    /// <summary>A difference from the host smaller than this (metres) isn't corrected.</summary>
    public float tolerance = 0.001f;

    /// <summary>The owner's input for this step.</summary>
    protected abstract TInput ReadInput();
    /// <summary>Moves the object for one step of <paramref name="dt"/> seconds under <paramref name="input"/>.</summary>
    protected abstract void Simulate(in TInput input, float dt);

    /// <summary>Part of the predicted state, with the transform (falling, sliding: whatever carries over between steps).</summary>
    protected Vector3 Velocity;

    /// <summary>Times the owner had to take the host's state and run its inputs again.</summary>
    public int Corrections { get; private set; }
    /// <summary>The owner: the last step it ran. The host: the last of the owner's steps it ran.</summary>
    public uint Tick => tick;
    /// <summary>The owner: the last of its steps the host has confirmed.</summary>
    public uint Acknowledged => acked;
    /// <summary>The host: steps it ran without the owner's input (lost for good), with the input before.</summary>
    public int Guessed { get; private set; }

    const int Ring = 64;
    struct Step { public uint Tick; public TInput Input; public Vector3 P, V; public Quaternion R; }
    readonly Step[] steps = new Step[Ring];   // the owner: inputs and what they led to; the host: inputs received
    uint tick, acked, newest;
    TInput last;

    internal override void Reset()
    {
        tick = acked = newest = 0;
        last = default;
        Array.Clear(steps);
        if (NetworkObject?.netTransform is { } t) t.predicted = false;
    }

    protected override void FixedUpdate()
    {
        var o = NetworkObject;
        var s = o?.session;
        float dt = Time.fixedDeltaTime;
        if (s == null || !s.IsConnected || !o.IsSpawned)
        {
            if (o == null || IsOwner) Simulate(ReadInput(), dt);
            return;
        }
        if (s.IsServer)
        {
            if (IsOwner) Simulate(ReadInput(), dt);   // the host's own
            else Host(s, dt);
            return;
        }
        if (!IsOwner || !s.Synced) return;
        if (o.netTransform is { } t) t.predicted = true;   // the host's poses don't move it here any more
        if (tick - acked >= Ring - 1) return;          // the host has gone quiet: wait for it
        var input = ReadInput();
        Simulate(input, dt);
        tick++;
        ref var step = ref steps[tick % Ring];
        step.Tick = tick; step.Input = input;
        step.P = transform.position; step.R = transform.rotation; step.V = Velocity;
        // this input and the ones before it the host hasn't confirmed, newest first
        int n = (int)Math.Min((uint)Math.Max(1, inputRedundancy + 1), tick - acked);
        var w = s.BeginPredicted(this, input: true);
        w.WriteUInt(tick);
        w.WriteByte((byte)n);
        for (int i = 0; i < n; i++) w.WriteUnmanaged(steps[(tick - (uint)i) % Ring].Input);
        s.EndPredicted(w, NetworkSession.ServerClientId);
    }

    /// <summary>The host: runs the owner's next inputs in order (more than one when behind), then tells the owner.</summary>
    void Host(NetworkSession s, float dt)
    {
        uint backlog = newest - tick;
        int budget = backlog > 4 ? 3 : 1;
        int ran = 0;
        while (ran < budget && newest > tick)
        {
            uint next = tick + 1;
            ref var step = ref steps[next % Ring];
            if (step.Tick == next) last = step.Input;
            else if (newest - next < 3) break;      // it may still come
            else Guessed++;                         // lost for good: the input before stands in (the owner corrects)
            Simulate(last, dt);
            tick = next;
            ran++;
        }
        if (ran == 0) return;
        var w = s.BeginPredicted(this, input: false);
        w.WriteUInt(tick);
        w.WriteUnmanaged(transform.position);
        w.WriteUnmanaged(transform.rotation);
        w.WriteUnmanaged(Velocity);
        s.EndPredicted(w, NetworkObject.ownerClientId);
    }

    internal override void ReadInputs(NetReader r)
    {
        uint t = r.ReadUInt();
        int n = r.ReadByte();
        for (int i = 0; i < n; i++)
        {
            var input = r.ReadUnmanaged<TInput>();
            uint at = t - (uint)i;
            if (at <= tick || at > tick + Ring - 1) continue;   // run already, or too far ahead to keep
            ref var step = ref steps[at % Ring];
            step.Tick = at; step.Input = input;
        }
        if (t > newest && t <= tick + Ring - 1) newest = t;
    }

    internal override void ReadState(NetReader r)
    {
        uint t = r.ReadUInt();
        var p = r.ReadUnmanaged<Vector3>();
        var q = r.ReadUnmanaged<Quaternion>();
        var v = r.ReadUnmanaged<Vector3>();
        if (!IsOwner || t <= acked || t > tick) return;   // old, out of order, or not ours
        acked = t;
        ref var step = ref steps[t % Ring];
        if (step.Tick == t && Vector3.DistanceSquared(step.P, p) <= tolerance * tolerance
            && Vector3.DistanceSquared(step.V, v) <= tolerance * tolerance && MathF.Abs(Quaternion.Dot(step.R, q)) > 0.99999f)
            return;
        // the host saw it differently: take its state and run the later inputs again
        Corrections++;
        transform.position = p; transform.rotation = q; Velocity = v;
        float dt = Time.fixedDeltaTime;
        for (uint i = t + 1; i <= tick; i++)
        {
            ref var later = ref steps[i % Ring];
            Simulate(later.Input, dt);
            later.P = transform.position; later.R = transform.rotation; later.V = Velocity;
        }
    }
}
