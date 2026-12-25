using System.Numerics;
using Kettle.Platform.Xr;
using Kettle.Render;

namespace Kettle.XR;

/// <summary>Unity's XR Origin: the tracking space's place in the world. Its children named <c>Head</c> (or
/// <c>Camera</c>), <c>LeftHand</c> and <c>RightHand</c> follow the headset and the controllers each frame; the eyes are
/// drawn from the origin's world transform with the headset's eye poses on top.</summary>
[PlayOnly]   // waits for Play: stopped, the editor shows it but it doesn't act
public sealed class XrOrigin : Behaviour
{
    internal Transform head, left, right;
    bool found;

    internal void Find()
    {
        if (found) return;
        found = true;
        foreach (var c in entity.children)
        {
            if (c.destroyed) continue;
            if (c.name is "Head" or "Camera") head = c.transform;
            else if (c.name == "LeftHand") left = c.transform;
            else if (c.name == "RightHand") right = c.transform;
        }
    }

    protected override void OnEnable() { XrRig.origins.Add(this); }
    protected override void OnDisable() { XrRig.origins.Remove(this); }
}

/// <summary>A tracked hand or controller as scripts see it (world space, through the origin).</summary>
public struct XrHandState
{
    public bool active;
    public Vector3 position;
    public Quaternion rotation;
    public float trigger, squeeze;
    public Vector2 stick;
    public bool primary, primaryDown;
    public Vector3 forward => Vector3.Transform(Vector3.UnitZ, rotation);
}

/// <summary>Scripts' view of the headset: <c>Headset.isPresent</c>, <c>Headset.headPosition</c>, <c>Headset.leftHand</c>, <c>Headset.rightHand</c>,
/// <c>Headset.Haptic</c>. World space, this frame. Without a headset nothing is present and the poses stay put.</summary>
public static class Headset
{
    public static bool isPresent => XrRig.Current?.Session != null;
    public static Vector3 headPosition => XrRig.Current?.HeadPosition ?? default;
    public static Quaternion headRotation => XrRig.Current?.HeadRotation ?? Quaternion.Identity;
    public static XrHandState leftHand => XrRig.Current?.Hands[XrInput.Left] ?? default;
    public static XrHandState rightHand => XrRig.Current?.Hands[XrInput.Right] ?? default;
    /// <summary>A buzz on a hand (0 left, 1 right; amplitude 0..1).</summary>
    public static void Haptic(int hand, float amplitude, float seconds) => XrRig.Current?.Session?.Input?.Haptic(hand, amplitude, seconds);
}

/// <summary>The XR module's system. The host gives it a <see cref="Session"/> and, each frame:
/// <code>
/// rig.BeforeFrame();                 // runtime events, xrWaitFrame/BeginFrame, poses onto the origin, input names
/// runtime.Tick(dt);
/// rig.RenderEyes(renderer, scene);   // both eyes into the headset; xrEndFrame
/// </code>
/// The renderer must be the eyes' size (<see cref="XrSession.EyeWidth"/> × <see cref="XrSession.EyeHeight"/>).
/// Nothing is allocated per frame.</summary>
public sealed class XrRig : IRuntimeSystem
{
    internal static readonly List<XrOrigin> origins = new();
    public static XrRig Current { get; private set; }

    public XrSession Session;
    public float Near = 0.05f, Far = 1000;
    /// <summary>Controllers drive the runtime's input names (left stick: Horizontal/Vertical; right trigger: Fire;
    /// right primary button: Jump).</summary>
    public bool FeedInput = true;
    public Vector3 HeadPosition { get; private set; }
    public Quaternion HeadRotation { get; private set; } = Quaternion.Identity;
    public readonly XrHandState[] Hands = new XrHandState[2];
    /// <summary>Frames both eyes went to the headset.</summary>
    public long EyesSubmitted { get; private set; }

    readonly Runtime runtime;
    internal XrRig(Runtime runtime) { this.runtime = runtime; Current = this; }

    /// <summary>The origin's world transform (identity without an <see cref="XrOrigin"/>).</summary>
    public Matrix4x4 OriginMatrix
    {
        get
        {
            var o = Origin;
            if (o == null) return Matrix4x4.Identity;
            var t = o.transform;
            return Matrix4x4.CreateFromQuaternion(t.rotation) * Matrix4x4.CreateTranslation(t.position);
        }
    }

    /// <summary>This game's origin: another runtime in the process (a check's, a thumbnail's) has its own.</summary>
    XrOrigin Origin
    {
        get
        {
            for (int i = 0; i < origins.Count; i++) if (!origins[i].isDestroyed && origins[i].enabled && origins[i].entity.scene?.runtime == runtime) return origins[i];
            return null;
        }
    }

    public void BeforeFrame()
    {
        var s = Session;
        if (s == null) return;
        s.PollEvents();
        s.BeginFrame();
        if (!s.FrameBegun) return;
        var origin = OriginMatrix;
        var originRot = Quaternion.CreateFromRotationMatrix(origin);
        s.HeadPose(out var hp, out var hr);
        HeadPosition = Vector3.Transform(hp, origin); HeadRotation = originRot * hr;
        var o = Origin;
        o?.Find();
        if (o?.head != null) { o.head.localPosition = hp; o.head.localRotation = hr; }
        var input = s.Input;
        for (int h = 0; h < 2; h++)
        {
            ref var dst = ref Hands[h];
            if (input == null) { dst = default; continue; }
            ref readonly var src = ref input.Hands[h];
            dst.active = src.Active;
            dst.position = Vector3.Transform(src.GripPosition, origin);
            dst.rotation = originRot * src.GripRotation;
            dst.trigger = src.Trigger; dst.squeeze = src.Squeeze; dst.stick = src.Stick;
            dst.primary = src.Primary; dst.primaryDown = src.PrimaryPressed;
            var t = h == XrInput.Left ? o?.left : o?.right;
            if (t != null && src.GripValid) { t.localPosition = src.GripPosition; t.localRotation = src.GripRotation; }
        }
        if (FeedInput && input != null)
        {
            // what the controllers hold goes in; what they let go of since last frame is let go (keys and pads keep
            // what they set themselves)
            ref readonly var l = ref input.Hands[XrInput.Left];
            ref readonly var r = ref input.Hands[XrInput.Right];
            bool moving = l.Active && l.Stick.LengthSquared() > 0.04f, firing = r.Active && r.Trigger > 0.5f, jumping = r.Active && r.Primary;
            if (moving) { Input.SetAxis(Input.Horizontal, l.Stick.X); Input.SetAxis(Input.Vertical, l.Stick.Y); }
            else if (wasMoving) { Input.SetAxis(Input.Horizontal, 0); Input.SetAxis(Input.Vertical, 0); }
            if (firing || wasFiring) Input.SetButton(Input.Fire, firing);
            if (jumping || wasJumping) Input.SetButton(Input.Jump, jumping);
            wasMoving = moving; wasFiring = firing; wasJumping = jumping;
        }
    }

    bool wasMoving, wasFiring, wasJumping;

    /// <summary>Draws both eyes from the origin and the headset's eye poses, hands them to the headset and ends the
    /// frame. Leaves the renderer on the scene camera.</summary>
    public void RenderEyes(SceneRenderer renderer, LiveScene scene)
    {
        var s = Session;
        if (s == null || !s.FrameBegun) return;
        if (s.ShouldRender && scene != null)
        {
            var origin = OriginMatrix;
            for (int e = 0; e < 2; e++)
            {
                s.EyePose(e, out var p, out var q, out var fov);
                var eyeWorld = Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(p) * origin;
                Matrix4x4.Invert(eyeWorld, out var view);
                renderer.SetView(view, XrSession.Projection(fov, Near, Far), eyeWorld.Translation);
                renderer.Render(scene);
                s.SubmitEye(e, renderer.Output);
            }
            renderer.UseSceneCamera();
            EyesSubmitted++;
        }
        s.EndFrame();
    }

    void IRuntimeSystem.RuntimeDone() { if (Current == this) Current = null; }

    void IRuntimeSystem.SceneUnloaded(LiveScene scene)
    {
        for (int i = origins.Count - 1; i >= 0; i--) if (origins[i].isDestroyed) origins.RemoveAt(i);
    }
}

public static class XrModule
{
    /// <summary>Adds the XR Origin component and the rig (no headset until the host sets <see cref="XrRig.Session"/>).</summary>
    public static XrRig Register(Runtime runtime)
    {
        runtime.Types.Register<XrOrigin>();
        return runtime.Add(new XrRig(runtime));
    }
}
