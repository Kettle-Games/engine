using System;
using Kettle.Net;
using UnityEngine;

namespace Unity.Netcode.Components
{
    /// <summary>
    /// Replicates a transform from its authority (the server, or the owner when <see cref="OnIsServerAuthoritative"/>
    /// returns false, as Bards' ClientNetworkTransform does). The authority sends its pose on network ticks when it
    /// moved past the thresholds; everyone else buffers the timestamped poses and plays them back a couple of ticks
    /// behind server time, interpolated (or snapped when Interpolate is off). Field names mirror NGO's for the YAML.
    /// </summary>
    [DisallowMultipleComponent]
    public class NetworkTransform : NetworkBehaviour
    {
        public enum AuthorityModes { Server, Owner }
        public enum InterpolationTypes { Lerp, SmoothDampening, LegacyLerp }

        // ---- serialized (NGO names) ----
        public bool ShowTopMostFoldoutHeaderGroup = true;
        public bool NetworkTransformExpanded;
        public bool AutoOwnerAuthorityTickOffset = true;
        public InterpolationTypes PositionInterpolationType;
        public InterpolationTypes RotationInterpolationType;
        public InterpolationTypes ScaleInterpolationType;
        public bool PositionLerpSmoothing = true;
        public float PositionMaxInterpolationTime = 0.1f;
        public bool RotationLerpSmoothing = true;
        public float RotationMaxInterpolationTime = 0.1f;
        public bool ScaleLerpSmoothing = true;
        public float ScaleMaxInterpolationTime = 0.1f;
        public AuthorityModes AuthorityMode;
        public bool TickSyncChildren;
        public bool UseUnreliableDeltas;
        public bool SyncPositionX = true, SyncPositionY = true, SyncPositionZ = true;
        public bool SyncRotAngleX = true, SyncRotAngleY = true, SyncRotAngleZ = true;
        public bool SyncScaleX = true, SyncScaleY = true, SyncScaleZ = true;
        public float PositionThreshold = 0.001f;
        [Range(0.00001f, 360.0f)] public float RotAngleThreshold = 0.01f;
        public float ScaleThreshold = 0.01f;
        public bool UseQuaternionSynchronization;
        public bool UseQuaternionCompression;
        public bool UseHalfFloatPrecision;
        public bool InLocalSpace;
        public bool SwitchTransformSpaceWhenParented;
        public bool Interpolate = true;
        public bool SlerpPosition;

        public bool CanCommitToTransform { get; protected set; }
        public bool SyncPositions => SyncPositionX || SyncPositionY || SyncPositionZ;
        public bool SyncRotations => SyncRotAngleX || SyncRotAngleY || SyncRotAngleZ;
        public bool SyncScale => SyncScaleX || SyncScaleY || SyncScaleZ;

        /// <summary>Server-authoritative unless overridden (ClientNetworkTransform returns false: the owner moves it).</summary>
        protected virtual bool OnIsServerAuthoritative() => AuthorityMode == AuthorityModes.Server;
        public bool IsServerAuthoritative() => OnIsServerAuthoritative();

        public event Action<Vector3, Quaternion, Vector3> OnTeleported;

        internal struct State
        {
            public const byte Teleport = 1;
            public double Time;
            public byte Flags;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
        }

        // authority: what was last sent
        State lastSent;
        bool hasSent, teleportPending;
        // non-authority: playback buffer (ring)
        const int BufferSize = 16;
        readonly State[] buffer = new State[BufferSize];
        int bufferStart, bufferCount;

        internal NetworkObject NetworkObjectRef => NetworkObject;

        internal void RefreshAuthority()
        {
            var m = NetworkManager;
            bool spawned = IsSpawned && m != null && m.IsListening;
            CanCommitToTransform = spawned && (IsServerAuthoritative() ? m.IsServer : NetworkObject.OwnerClientId == m.LocalClientId);
        }

        internal override void InternalOnNetworkSpawn()
        {
            RefreshAuthority();
            hasSent = false;
            teleportPending = false;
            bufferStart = bufferCount = 0;
            var now = NetworkManager != null ? NetworkManager.ServerTime.Time : 0;
            if (!CanCommitToTransform) PushState(CurrentState(now, true));
        }

        internal override void InternalOnNetworkDespawn()
        {
            CanCommitToTransform = false;
            bufferCount = 0;
        }

        // ---- authority ----

        internal State CurrentState(double now, bool teleport)
        {
            var t = transform;
            return new State
            {
                Time = now,
                Flags = teleport ? State.Teleport : (byte)0,
                Position = InLocalSpace ? t.localPosition : t.position,
                Rotation = InLocalSpace ? t.localRotation : t.rotation,
                Scale = t.localScale,
            };
        }

        internal bool TakeStateIfChanged(double now, bool force, out State s)
        {
            s = CurrentState(now, teleportPending);
            bool changed = force || !hasSent || teleportPending;
            if (!changed && SyncPositions)
            {
                var d = s.Position - lastSent.Position;
                changed = (SyncPositionX && Mathf.Abs(d.x) >= PositionThreshold) || (SyncPositionY && Mathf.Abs(d.y) >= PositionThreshold) || (SyncPositionZ && Mathf.Abs(d.z) >= PositionThreshold);
            }
            if (!changed && SyncRotations) changed = Quaternion.Angle(s.Rotation, lastSent.Rotation) >= RotAngleThreshold;
            if (!changed && SyncScale)
            {
                var d = s.Scale - lastSent.Scale;
                changed = Mathf.Abs(d.x) >= ScaleThreshold || Mathf.Abs(d.y) >= ScaleThreshold || Mathf.Abs(d.z) >= ScaleThreshold;
            }
            if (!changed) return false;
            lastSent = s;
            hasSent = true;
            teleportPending = false;
            return true;
        }

        public void Teleport(Vector3 newPosition, Quaternion newRotation, Vector3 newScale)
        {
            if (IsSpawned && !CanCommitToTransform) { Kettle.Log.Error("[Netcode] Teleport is only allowed on the transform's authority."); return; }
            var t = transform;
            if (InLocalSpace) { t.localPosition = newPosition; t.localRotation = newRotation; }
            else t.SetPositionAndRotation(newPosition, newRotation);
            t.localScale = newScale;
            teleportPending = true;
            OnTeleported?.Invoke(newPosition, newRotation, newScale);
        }

        public void SetState(Vector3? posIn = null, Quaternion? rotIn = null, Vector3? scaleIn = null, bool teleportDisabled = true)
        {
            if (IsSpawned && !CanCommitToTransform) { Kettle.Log.Error("[Netcode] SetState is only allowed on the transform's authority."); return; }
            var t = transform;
            if (posIn.HasValue) { if (InLocalSpace) t.localPosition = posIn.Value; else t.position = posIn.Value; }
            if (rotIn.HasValue) { if (InLocalSpace) t.localRotation = rotIn.Value; else t.rotation = rotIn.Value; }
            if (scaleIn.HasValue) t.localScale = scaleIn.Value;
            if (!teleportDisabled) teleportPending = true;
        }

        public Vector3 GetSpaceRelativePosition(bool getCurrentState = false) => InLocalSpace ? transform.localPosition : transform.position;
        public Quaternion GetSpaceRelativeRotation(bool getCurrentState = false) => InLocalSpace ? transform.localRotation : transform.rotation;
        public Vector3 GetScale(bool getCurrentState = false) => transform.localScale;

        // ---- wire ----

        internal void WriteState(NetWriter w, in State s)
        {
            w.WriteDouble(s.Time);
            w.WriteByte(s.Flags);
            w.WriteRaw(s.Position);
            w.WriteRaw(s.Rotation);
            w.WriteRaw(s.Scale);
        }

        internal State ReadState(NetReader r) => new State
        {
            Time = r.ReadDouble(),
            Flags = r.ReadByte(),
            Position = r.ReadRaw<Vector3>(),
            Rotation = r.ReadRaw<Quaternion>(),
            Scale = r.ReadRaw<Vector3>(),
        };

        // ---- non-authority playback ----

        internal void PushState(State s)
        {
            if ((s.Flags & State.Teleport) != 0) { bufferStart = 0; bufferCount = 0; }
            if (bufferCount > 0)
            {
                ref var last = ref buffer[(bufferStart + bufferCount - 1) % BufferSize];
                if (s.Time < last.Time) return;   // out of order (unreliable): drop
                // The authority only sends when something moved. After a pause, hold the old pose until one tick
                // before the new one, so the motion doesn't stretch across the whole pause.
                double tick = 1.0 / Math.Max(1u, NetworkManager != null ? NetworkManager.NetworkTickSystem.TickRate : 30u);
                if (s.Time - last.Time > tick * 1.5)
                {
                    var hold = last;
                    hold.Time = s.Time - tick;
                    hold.Flags = 0;
                    Append(hold);
                }
            }
            Append(s);
        }

        void Append(in State s)
        {
            if (bufferCount == BufferSize) { bufferStart = (bufferStart + 1) % BufferSize; bufferCount--; }
            buffer[(bufferStart + bufferCount) % BufferSize] = s;
            bufferCount++;
        }

        internal void ApplyRemote(double renderTime)
        {
            if (bufferCount == 0) return;
            State a, b;
            if (!Interpolate || bufferCount == 1)
            {
                a = buffer[(bufferStart + bufferCount - 1) % BufferSize];
                Apply(a.Position, a.Rotation, a.Scale);
                return;
            }
            // drop samples older than the pair that brackets renderTime
            while (bufferCount > 2 && buffer[(bufferStart + 1) % BufferSize].Time <= renderTime) { bufferStart = (bufferStart + 1) % BufferSize; bufferCount--; }
            a = buffer[bufferStart];
            b = buffer[(bufferStart + 1) % BufferSize];
            if (renderTime <= a.Time) { Apply(a.Position, a.Rotation, a.Scale); return; }
            if (renderTime >= b.Time) { Apply(b.Position, b.Rotation, b.Scale); return; }
            float k = (float)((renderTime - a.Time) / Math.Max(1e-6, b.Time - a.Time));
            Apply(SlerpPosition ? Vector3.Slerp(a.Position, b.Position, k) : Vector3.Lerp(a.Position, b.Position, k),
                  Quaternion.Slerp(a.Rotation, b.Rotation, k),
                  Vector3.Lerp(a.Scale, b.Scale, k));
        }

        void Apply(Vector3 p, Quaternion r, Vector3 s)
        {
            var t = transform;
            if (InLocalSpace)
            {
                var lp = t.localPosition; var lr = t.localRotation.eulerAngles;
                t.localPosition = new Vector3(SyncPositionX ? p.x : lp.x, SyncPositionY ? p.y : lp.y, SyncPositionZ ? p.z : lp.z);
                if (SyncRotations) t.localRotation = AllRot ? r : MaskedRotation(r, lr);
            }
            else
            {
                var wp = t.position; var wr = t.rotation.eulerAngles;
                var np = new Vector3(SyncPositionX ? p.x : wp.x, SyncPositionY ? p.y : wp.y, SyncPositionZ ? p.z : wp.z);
                if (SyncRotations) t.SetPositionAndRotation(np, AllRot ? r : MaskedRotation(r, wr));
                else t.position = np;
            }
            if (SyncScale)
            {
                var ls = t.localScale;
                t.localScale = new Vector3(SyncScaleX ? s.x : ls.x, SyncScaleY ? s.y : ls.y, SyncScaleZ ? s.z : ls.z);
            }
        }

        bool AllRot => SyncRotAngleX && SyncRotAngleY && SyncRotAngleZ;
        Quaternion MaskedRotation(Quaternion r, Vector3 current)
        {
            var e = r.eulerAngles;
            return Quaternion.Euler(SyncRotAngleX ? e.x : current.x, SyncRotAngleY ? e.y : current.y, SyncRotAngleZ ? e.z : current.z);
        }
    }
}
