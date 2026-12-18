using System;
using System.Collections.Generic;
using Kettle.Animation;
using Kettle.Assets.Gltf;
using UnityEngine;
using NV3 = System.Numerics.Vector3;

namespace Kettle.Compat.Loading
{
    /// <summary>
    /// Plays an imported model's animations (M13 on M14): a <see cref="Skeleton"/> over the model's nodes, one
    /// <see cref="Clip"/> per glTF animation, a <see cref="StateMachine"/> with a state per clip (the first is the default)
    /// that crossfades on <see cref="Play"/>, and the pose written back to the node transforms each frame. The skinned
    /// meshes follow their joints as any skinned mesh does. Root motion, when on, moves this object instead of the root
    /// bone. Parameters pass through to the state machine, so games can add their own blend states and transitions.
    /// </summary>
    public sealed class ModelAnimator : MonoBehaviour
    {
        public Skeleton Skeleton { get; private set; }
        public StateMachine States { get; private set; }
        public readonly List<Clip> Clips = new List<Clip>();
        public float Speed = 1f;
        public float CrossFade = 0.25f;
        public bool RootMotion;
        /// <summary>The last clip event raised (tests read it).</summary>
        public string LastEvent;
        public int EventCount;

        Transform[] bones;
        bool[] written;
        Pose pose;
        bool paused;

        internal void Setup(GltfModel model, Transform[] nodes)
        {
            // bones in parent-first order: every node of the scene
            var order = new List<int>();
            var seen = new bool[model.Nodes.Count];
            void Visit(int n) { if (n < 0 || n >= seen.Length || seen[n]) return; seen[n] = true; order.Add(n); foreach (var c in model.Nodes[n].Children) Visit(c); }
            foreach (var r in model.SceneRoots) Visit(r);
            for (int i = 0; i < seen.Length; i++) if (!seen[i] && model.Nodes[i].Parent < 0) Visit(i);
            var boneOf = new int[model.Nodes.Count];
            for (int i = 0; i < boneOf.Length; i++) boneOf[i] = -1;
            for (int b = 0; b < order.Count; b++) boneOf[order[b]] = b;
            var names = new string[order.Count]; var parents = new int[order.Count]; var bind = new BoneTransform[order.Count];
            bones = new Transform[order.Count];
            for (int b = 0; b < order.Count; b++)
            {
                var n = model.Nodes[order[b]];
                names[b] = n.Name; parents[b] = n.Parent >= 0 ? boneOf[n.Parent] : -1;
                bind[b] = new BoneTransform { T = n.Translation, R = n.Rotation, S = n.Scale };
                bones[b] = nodes[order[b]];
            }
            Skeleton = new Skeleton(names, parents, bind, null);
            pose = new Pose(Skeleton.Count);
            pose.SetBind(Skeleton);
            written = new bool[Skeleton.Count];

            States = new StateMachine(Skeleton);
            States.AddTrigger("play");
            int rootBone = -1;
            foreach (var a in model.Animations)
            {
                var clip = new Clip { Name = a.Name, Length = a.Length };
                foreach (var ch in a.Channels)
                {
                    int b = ch.Node >= 0 && ch.Node < boneOf.Length ? boneOf[ch.Node] : -1;
                    if (b < 0) continue;
                    clip.Tracks.Add(new Track
                    {
                        Bone = b,
                        Path = ch.Path == GltfPath.Translation ? TrackPath.Translation : ch.Path == GltfPath.Rotation ? TrackPath.Rotation : TrackPath.Scale,
                        Interpolation = ch.Interpolation == GltfInterpolation.Step ? Interpolation.Step : ch.Interpolation == GltfInterpolation.CubicSpline ? Interpolation.CubicSpline : Interpolation.Linear,
                        Times = ch.Times, Values = ch.Values,
                    });
                    written[b] = true;
                    if (ch.Path == GltfPath.Translation && rootBone < 0 && Skeleton.Parents[b] >= 0 && IsSkinRoot(model, ch.Node)) rootBone = b;
                }
                Clips.Add(clip);
                States.AddState(clip.Name, clip);
                States.AddTrigger("play " + clip.Name);
            }
            foreach (var c in Clips)
                States.AddAnyTransition(c.Name, CrossFade, null, new Condition("play " + c.Name, ConditionOp.Trigger, 0));
            if (Clips.Count > 0) States.SetDefault(Clips[0].Name);
            States.RootBone = rootBone;
            States.Event += OnEvent;
        }

        static bool IsSkinRoot(GltfModel model, int node)
        {
            foreach (var s in model.Skins) if (s.SkeletonRoot == node || (s.Joints.Length > 0 && s.Joints[0] == node)) return true;
            return false;
        }

        void OnEvent(string name) { LastEvent = name; EventCount++; }

        /// <summary>Crossfades to the named clip.</summary>
        public void Play(string clip)
        {
            if (States == null) return;
            States.SetTrigger("play " + clip);
            paused = false;
        }

        /// <summary>Adds an event to a clip at a time (seconds).</summary>
        public void AddEvent(string clip, float time, string name)
        {
            foreach (var c in Clips) if (c.Name == clip) c.Events.Add(new ClipEvent { Time = time, Name = name });
        }

        public void SetFloat(string name, float v) => States?.SetFloat(name, v);
        public void SetBool(string name, bool v) => States?.SetBool(name, v);
        public void Pause(bool on) => paused = on;
        public void SetRootMotion(bool on) { RootMotion = on; if (States != null) States.RootMotion = on; }
        public string Current => States?.CurrentState;

        void Update()
        {
            if (States == null || paused) return;
            States.RootMotion = RootMotion && States.RootBone >= 0;
            States.Update(Time.deltaTime * Speed, pose);
            Apply();
            if (States.RootMotion)
            {
                var d = States.RootDelta;
                var parent = bones[States.RootBone].parent;
                var world = parent != null ? parent.TransformVector(GltfImport.Pos(d)) : GltfImport.Pos(d);
                transform.position += world;
            }
        }

        /// <summary>Writes the pose to the bones the clips animate.</summary>
        void Apply()
        {
            var local = pose.Local;
            for (int b = 0; b < bones.Length; b++)
            {
                if (!written[b] || bones[b] == null) continue;
                ref var bt = ref local[b];
                bones[b].localPosition = GltfImport.Pos(bt.T);
                bones[b].localRotation = GltfImport.Rot(bt.R);
                bones[b].localScale = new Vector3(bt.S.X, bt.S.Y, bt.S.Z);
            }
        }
    }
}
