using System.Numerics;
using Kettle;

namespace Meadow;

/// <summary>The character you steer: walks with Horizontal/Vertical, jumps with Jump, lands back on its ground.
/// Its movement is live only: it never reaches the saved scene.</summary>
public sealed class Hero : Behaviour
{
    public float speed = 4;
    public float jumpHeight = 1.5f;
    public float gravity = 20;
    /// <summary>Degrees a second it turns to face where it walks.</summary>
    public float turnSpeed = 720;

    float ground, rise;
    bool airborne;

    /// <summary>Highest point of the current or last jump above the ground (for checks and the HUD).</summary>
    public float lastJumpPeak { get; private set; }
    public int jumps { get; private set; }

    protected override void Start() => ground = transform.position.Y;

    protected override void Update()
    {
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

        if (!airborne && Input.GetButtonDown(Input.Jump))
        {
            rise = MathF.Sqrt(2 * gravity * jumpHeight);
            airborne = true;
            lastJumpPeak = 0;
            jumps++;
        }
        if (airborne)
        {
            p.Y += rise * dt;
            rise -= gravity * dt;
            lastJumpPeak = MathF.Max(lastJumpPeak, p.Y - ground);
            if (p.Y <= ground) { p.Y = ground; airborne = false; rise = 0; }
        }
        transform.position = p;
    }

    static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(a, b))));
}
