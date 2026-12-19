using System.Numerics;
using Kettle;
using Kettle.Audio;
using Kettle.Net;
using Kettle.Physics;

namespace Meadow;

/// <summary>The character you steer: walks with Horizontal/Vertical, jumps with Jump, stands on whatever collider is
/// under its feet (the ground, a rock), steps up onto low things and falls off edges. Plays its jump and landing sounds if it
/// has an AudioSource. Its movement is live only: it never reaches the saved scene. In a networked game only its owner
/// steers it; the others see it move through its NetworkTransform.</summary>
public sealed class Hero : Behaviour
{
    public float speed = 4;
    public float jumpHeight = 1.5f;
    public float gravity = 20;
    /// <summary>Degrees a second it turns to face where it walks.</summary>
    public float turnSpeed = 720;
    /// <summary>The highest thing it walks up onto without jumping.</summary>
    public float stepHeight = 0.6f;
    /// <summary>From the object's origin down to its feet (a capsule shape is centred: height 2, so 1).</summary>
    public float feet = 1;
    public string jumpSound = "sounds/jump.wav";
    public string landSound = "sounds/land.wav";

    float rise;
    bool airborne;
    AudioSource audio;
    NetworkObject net;

    /// <summary>Highest point of the current or last jump above where it took off (for checks and the HUD).</summary>
    public float lastJumpPeak { get; private set; }
    public int jumps { get; private set; }
    public int landings { get; private set; }
    float takeOff;

    protected override void Start()
    {
        audio = GetComponent<AudioSource>();
        net = GetComponent<NetworkObject>();
    }

    protected override void Update()
    {
        if (net != null && !net.IsOwner) return;
        float dt = Time.deltaTime;
        var move = new Vector3(Input.GetAxis(Input.Horizontal), 0, Input.GetAxis(Input.Vertical));
        if (move.LengthSquared() > 1) move = Vector3.Normalize(move);
        var p = transform.position + move * (speed * dt);

        if (move.LengthSquared() > 1e-6f)
        {
            float want = MathF.Atan2(move.X, move.Z);
            var target = Quaternion.CreateFromAxisAngle(Vector3.UnitY, want);
            float t = Math.Min(1, turnSpeed * (MathF.PI / 180) * dt / MathF.Max(1e-4f, Angle(transform.rotation, target)));
            transform.rotation = Quaternion.Slerp(transform.rotation, target, t);
        }

        // what's underfoot: the first collider below a step's height above the feet (none: keep falling)
        float floor = Physics.Raycast(p + new Vector3(0, stepHeight - feet, 0), -Vector3.UnitY, out var hit, 50) ? hit.point.Y + feet : float.NegativeInfinity;

        if (!airborne && Input.GetButtonDown(Input.Jump))
        {
            rise = MathF.Sqrt(2 * gravity * jumpHeight);
            airborne = true;
            takeOff = p.Y;
            lastJumpPeak = 0;
            jumps++;
            audio?.PlayOneShot(jumpSound);
        }
        else if (!airborne && p.Y > floor + 1e-3f)
        {
            airborne = true;   // walked off an edge
            rise = 0;
            takeOff = p.Y;
        }

        if (airborne)
        {
            p.Y += rise * dt;
            rise -= gravity * dt;
            lastJumpPeak = MathF.Max(lastJumpPeak, p.Y - takeOff);
            if (rise <= 0 && p.Y <= floor)
            {
                p.Y = floor;
                airborne = false;
                rise = 0;
                landings++;
                audio?.PlayOneShot(landSound);
            }
        }
        else p.Y = floor;   // stand on it (and step up onto low things)
        transform.position = p;
    }

    static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(a, b))));
}
