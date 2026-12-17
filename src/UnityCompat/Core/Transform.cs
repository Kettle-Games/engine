using System;
using System.Collections;
using System.Collections.Generic;
using Kettle.Compat;

namespace UnityEngine
{
    public enum Space { World, Self }

    /// <summary>Local TRS + parent; the world matrix is cached and invalidated down the subtree on change.</summary>
    public class Transform : Component, IEnumerable
    {
        internal Vector3 localPos;
        internal Quaternion localRot = Quaternion.identity;
        internal Vector3 localScl = Vector3.one;
        internal Transform parentRef;
        internal readonly List<Transform> children = new List<Transform>();
        Matrix4x4 worldMatrix;
        Quaternion worldRot;
        bool worldDirty = true;
        /// <summary>Bumped on every change to this transform or an ancestor (renderers use it to skip work).</summary>
        internal int version;
        public bool hasChanged { get; set; } = true;
        public int hierarchyCapacity { get; set; } = 64;
        public int hierarchyCount => root.CountDescendants() + 1;
        int CountDescendants() { int n = children.Count; foreach (var c in children) n += c.CountDescendants(); return n; }

        internal void CopyInto(Transform t)
        {
            t.localPos = localPos; t.localRot = localRot; t.localScl = localScl;
            t.parentRef = parentRef;
            if (parentRef != null) parentRef.children[parentRef.children.IndexOf(this)] = t;
            t.children.AddRange(children);
            foreach (var c in children) c.parentRef = t;
            t.MarkDirty();
        }

        internal void MarkDirty()
        {
            worldDirty = true;
            hasChanged = true;
            version++;
            var ch = children;
            for (int i = 0; i < ch.Count; i++) ch[i].MarkDirty();
        }

        void UpdateWorld()
        {
            if (!worldDirty) return;
            var local = Matrix4x4.TRS(localPos, localRot, localScl);
            if (parentRef != null)
            {
                worldMatrix = parentRef.localToWorldMatrix * local;
                worldRot = parentRef.rotation * localRot;
            }
            else { worldMatrix = local; worldRot = localRot; }
            worldDirty = false;
        }

        public Matrix4x4 localToWorldMatrix { get { UpdateWorld(); return worldMatrix; } }
        public Matrix4x4 worldToLocalMatrix => localToWorldMatrix.inverse;

        public Vector3 localPosition { get => localPos; set { localPos = value; MarkDirty(); } }
        public Quaternion localRotation { get => localRot; set { localRot = value.normalized; MarkDirty(); } }
        public Vector3 localScale { get => localScl; set { localScl = value; MarkDirty(); } }
        public Vector3 localEulerAngles { get => localRot.eulerAngles; set { localRot = Quaternion.Euler(value); MarkDirty(); } }

        public Vector3 position
        {
            get { UpdateWorld(); return new Vector3(worldMatrix.m03, worldMatrix.m13, worldMatrix.m23); }
            set { localPos = parentRef == null ? value : parentRef.InverseTransformPoint(value); MarkDirty(); }
        }
        public Quaternion rotation
        {
            get { UpdateWorld(); return worldRot; }
            set { localRot = parentRef == null ? value.normalized : (Quaternion.Inverse(parentRef.rotation) * value).normalized; MarkDirty(); }
        }
        public Vector3 eulerAngles { get => rotation.eulerAngles; set => rotation = Quaternion.Euler(value); }
        public Vector3 lossyScale
        {
            get
            {
                if (parentRef == null) return localScl;
                var p = parentRef.lossyScale;
                return new Vector3(p.x * localScl.x, p.y * localScl.y, p.z * localScl.z);
            }
        }
        public Vector3 forward { get => rotation * Vector3.forward; set => rotation = Quaternion.LookRotation(value); }
        public Vector3 right { get => rotation * Vector3.right; set => rotation = Quaternion.FromToRotation(Vector3.right, value); }
        public Vector3 up { get => rotation * Vector3.up; set => rotation = Quaternion.FromToRotation(Vector3.up, value); }

        public void SetPositionAndRotation(Vector3 p, Quaternion r) { rotation = r; position = p; }
        public void SetLocalPositionAndRotation(Vector3 p, Quaternion r) { localPos = p; localRot = r; MarkDirty(); }
        public void GetPositionAndRotation(out Vector3 p, out Quaternion r) { p = position; r = rotation; }
        public void GetLocalPositionAndRotation(out Vector3 p, out Quaternion r) { p = localPos; r = localRot; }

        public Vector3 TransformPoint(Vector3 p) => localToWorldMatrix.MultiplyPoint3x4(p);
        public Vector3 TransformPoint(float x, float y, float z) => TransformPoint(new Vector3(x, y, z));
        public Vector3 InverseTransformPoint(Vector3 p) => worldToLocalMatrix.MultiplyPoint3x4(p);
        public Vector3 InverseTransformPoint(float x, float y, float z) => InverseTransformPoint(new Vector3(x, y, z));
        public Vector3 TransformDirection(Vector3 d) => rotation * d;
        public Vector3 TransformDirection(float x, float y, float z) => rotation * new Vector3(x, y, z);
        public Vector3 InverseTransformDirection(Vector3 d) => Quaternion.Inverse(rotation) * d;
        public Vector3 TransformVector(Vector3 v) => localToWorldMatrix.MultiplyVector(v);
        public Vector3 InverseTransformVector(Vector3 v) => worldToLocalMatrix.MultiplyVector(v);

        public void Translate(Vector3 t) => Translate(t, Space.Self);
        public void Translate(Vector3 t, Space relativeTo) { if (relativeTo == Space.World) position += t; else position += TransformDirection(t); }
        public void Translate(float x, float y, float z) => Translate(new Vector3(x, y, z), Space.Self);
        public void Translate(float x, float y, float z, Space relativeTo) => Translate(new Vector3(x, y, z), relativeTo);
        public void Translate(Vector3 t, Transform relativeTo) { position += relativeTo != null ? relativeTo.TransformDirection(t) : t; }
        public void Rotate(Vector3 eulers) => Rotate(eulers, Space.Self);
        public void Rotate(Vector3 eulers, Space relativeTo)
        {
            var q = Quaternion.Euler(eulers);
            if (relativeTo == Space.Self) localRotation = localRot * q;
            else rotation = q * rotation;
        }
        public void Rotate(float x, float y, float z) => Rotate(new Vector3(x, y, z), Space.Self);
        public void Rotate(float x, float y, float z, Space relativeTo) => Rotate(new Vector3(x, y, z), relativeTo);
        public void Rotate(Vector3 axis, float angle) => Rotate(axis, angle, Space.Self);
        public void Rotate(Vector3 axis, float angle, Space relativeTo)
        {
            if (relativeTo == Space.Self) localRotation = localRot * Quaternion.AngleAxis(angle, axis);
            else rotation = Quaternion.AngleAxis(angle, axis) * rotation;
        }
        public void RotateAround(Vector3 point, Vector3 axis, float angle)
        {
            var q = Quaternion.AngleAxis(angle, axis);
            position = point + q * (position - point);
            rotation = q * rotation;
        }
        public void LookAt(Transform target) => LookAt(target.position, Vector3.up);
        public void LookAt(Transform target, Vector3 worldUp) => LookAt(target.position, worldUp);
        public void LookAt(Vector3 worldPosition) => LookAt(worldPosition, Vector3.up);
        public void LookAt(Vector3 worldPosition, Vector3 worldUp)
        {
            var d = worldPosition - position;
            if (d.sqrMagnitude > 1e-12f) rotation = Quaternion.LookRotation(d, worldUp);
        }

        // ---- hierarchy ----
        public Transform parent { get => parentRef; set => SetParent(value, true); }
        public Transform root { get { var t = this; while (t.parentRef != null) t = t.parentRef; return t; } }
        public int childCount => children.Count;
        public Transform GetChild(int index) => children[index];
        public void SetParent(Transform p) => SetParent(p, true);
        public void SetParent(Transform p, bool worldPositionStays)
        {
            if (p == parentRef || p == this) return;
            if (p != null && p.IsChildOf(this)) { Debug.LogError("SetParent: would create a cycle"); return; }
            Vector3 wp = default; Quaternion wr = default; Vector3 ws = default;
            if (worldPositionStays) { wp = position; wr = rotation; ws = lossyScale; }
            var oldParent = parentRef;
            if (oldParent != null) oldParent.children.Remove(this);
            else SceneRegistry.RemoveRoot(go);
            parentRef = p;
            if (p != null) { p.children.Add(this); SceneRegistry.Reparented(go, p.go); }
            else SceneRegistry.AddRoot(go, oldParent != null ? oldParent.go.sceneData : SceneRegistry.CreationScene);
            if (worldPositionStays)
            {
                if (p == null) { localPos = wp; localRot = wr; localScl = ws; }
                else
                {
                    localPos = p.InverseTransformPoint(wp);
                    localRot = Quaternion.Inverse(p.rotation) * wr;
                    var ps = p.lossyScale;
                    localScl = new Vector3(ps.x != 0 ? ws.x / ps.x : 0, ps.y != 0 ? ws.y / ps.y : 0, ps.z != 0 ? ws.z / ps.z : 0);
                }
            }
            MarkDirty();
            Lifecycle.RefreshActive(go);
            Lifecycle.ParentChanged(this);
        }
        public bool IsChildOf(Transform p) { for (var t = this; t != null; t = t.parentRef) if (t == p) return true; return false; }
        public Transform Find(string n)
        {
            if (n.IndexOf('/') >= 0)
            {
                var t = this;
                foreach (var part in n.Split('/')) { if (part.Length == 0) continue; t = t.FindDirect(part); if (t == null) return null; }
                return t;
            }
            return FindDirect(n);
        }
        Transform FindDirect(string n) { foreach (var c in children) if (c.go.name == n) return c; return null; }
        [Obsolete] public Transform FindChild(string n) => Find(n);
        public void DetachChildren() { foreach (var c in children.ToArray()) c.SetParent(null, true); }
        public int GetSiblingIndex() => parentRef != null ? parentRef.children.IndexOf(this) : SceneRegistry.RootIndex(go);
        public void SetSiblingIndex(int index)
        {
            if (parentRef == null) { SceneRegistry.SetRootIndex(go, index); return; }
            var l = parentRef.children; l.Remove(this);
            l.Insert(Math.Clamp(index, 0, l.Count), this);
            Lifecycle.SiblingsChanged(parentRef);
        }
        public void SetAsFirstSibling() => SetSiblingIndex(0);
        public void SetAsLastSibling() => SetSiblingIndex(int.MaxValue);
        /// <summary>Instantiate: copy subclass state (RectTransform's anchors etc.).</summary>
        internal virtual void CopyEngineState(Transform target) { }
        internal virtual void OnEngineParentChanged() { }
        internal virtual void OnEngineChildrenChanged() { }
        public IEnumerator GetEnumerator() => children.ToArray().GetEnumerator();
    }
}
