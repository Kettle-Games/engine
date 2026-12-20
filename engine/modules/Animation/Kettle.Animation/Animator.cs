using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Animation;

/// <summary>
/// Plays a <see cref="StateMachine"/> on this object's children, as Unity's Animator does on a rig of GameObjects.
/// The skeleton is this object and every object under it (parents first); their transforms when the animator wakes
/// are the rest pose, and a clip's track names its bone by index (<see cref="Bone"/>). A script builds the states in
/// Awake or Start (<see cref="Controller"/>), then drives it with parameters. Runs after other scripts' Update, as in
/// Unity, so parameters set this frame show this frame; nothing allocates once it is set up.
/// </summary>
[Order(1000)]
[PlayOnly]   // waits for Play: stopped, the editor shows it but it doesn't act
public sealed class Animator : Behaviour
{
    /// <summary>Playback speed for every state.</summary>
    public float speed = 1f;
    /// <summary>Move this object by the root bone's animated movement instead of playing it on the root bone.</summary>
    public bool applyRootMotion;
    /// <summary>Name of the bone whose movement is root motion (empty: this object's first child).</summary>
    public string rootBone = "";

    Skeleton skeleton;
    Transform[] bones;
    Pose pose;
    StateMachine machine;

    /// <summary>The bones: index 0 is this object, then its children depth first.</summary>
    public Skeleton Skeleton { get { Build(); return skeleton; } }

    /// <summary>The state machine to add parameters, states and transitions to.</summary>
    public StateMachine Controller { get { Build(); return machine; } }

    /// <summary>The bone index of the object with this name under the animator (or the animator's own), or -1.</summary>
    public int Bone(string name) => Skeleton.Find(name);

    /// <summary>The bone's object.</summary>
    public Transform BoneObject(int bone) { Build(); return bones[bone]; }

    void Build() { if (skeleton == null) BuildNow(); }

    // Kept apart from Build so the common path doesn't pay for this one's closure.
    void BuildNow()
    {
        var list = new List<Transform>();
        var parents = new List<int>();
        void Walk(Entity e, int parent)
        {
            int me = list.Count;
            list.Add(e.transform);
            parents.Add(parent);
            foreach (var c in e.children) if (!c.destroyed) Walk(c, me);
        }
        Walk(entity, -1);
        bones = list.ToArray();
        var names = new string[bones.Length];
        var bind = new BoneTransform[bones.Length];
        for (int i = 0; i < bones.Length; i++)
        {
            names[i] = bones[i].entity.name;
            bind[i] = new BoneTransform(bones[i].localPosition, bones[i].localRotation, bones[i].localScale);
        }
        skeleton = new Skeleton(names, parents.ToArray(), bind, null);
        pose = new Pose(bones.Length);
        machine = new StateMachine(skeleton);
        machine.Event += name => Event?.Invoke(name);
    }

    /// <summary>Raised with the name of each clip event that playback crosses.</summary>
    public event Action<string> Event;

    /// <summary>How far root motion moved this object in the last update (world space).</summary>
    public Vector3 deltaPosition { get; private set; }

    public void SetFloat(string name, float value) => Controller.SetFloat(name, value);
    public float GetFloat(string name) => Controller.GetFloat(name);
    public void SetBool(string name, bool value) => Controller.SetBool(name, value);
    public bool GetBool(string name) => Controller.GetBool(name);
    public void SetTrigger(string name) => Controller.SetTrigger(name);
    public void ResetTrigger(string name) => Controller.ResetTrigger(name);
    public void Play(string state, float normalizedTime = 0f) => Controller.Play(state, normalizedTime);
    public void CrossFade(string state, float duration) => Controller.CrossFade(state, duration);
    public string CurrentState => machine?.CurrentState;
    public bool IsInTransition => machine != null && machine.IsInTransition;

    protected override void Awake() => Build();

    protected override void Update()
    {
        if (machine == null) return;
        int root = -1;
        if (applyRootMotion)
        {
            root = string.IsNullOrEmpty(rootBone) ? (bones.Length > 1 ? 1 : -1) : skeleton.Find(rootBone);
        }
        machine.RootBone = root;
        machine.RootMotion = root > 0;
        machine.Update(Time.deltaTime * speed, pose);

        // Bone 0 is this object: scripts and root motion move it, never the clip.
        var local = pose.Local;
        for (int i = 1; i < bones.Length; i++)
        {
            var t = bones[i];
            if (t.entity.destroyed) continue;
            t.localPosition = local[i].T;
            t.localRotation = local[i].R;
            t.localScale = local[i].S;
        }

        deltaPosition = Vector3.Zero;
        if (machine.RootMotion)
        {
            // The root bone's movement is in its parent's space, which is this object's.
            var d = Vector3.TransformNormal(machine.RootDelta, transform.localToWorldMatrix);
            transform.position += d;
            deltaPosition = d;
        }
    }
}

/// <summary>Registers the Animation module's components with a runtime.</summary>
public static class AnimationModule
{
    public static void Register(Runtime runtime) => runtime.Types.Register<Animator>();
}
