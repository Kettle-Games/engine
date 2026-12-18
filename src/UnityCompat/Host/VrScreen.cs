using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>
    /// A flat screen floating in VR: a render texture on a world quad, kept in the rig's space (it stays with you when you
    /// move, turn or scale the world), with the right controller's ray as its pointer (trigger = button, stick = wheel).
    /// The editor draws itself onto one; <see cref="VrTools"/> moves them and routes the ray.
    /// </summary>
    public sealed class VrScreen
    {
        internal static readonly List<VrScreen> All = new List<VrScreen>();

        public readonly int Width, Height;
        public readonly float WorldWidth;
        public RenderTexture Texture { get; private set; }
        GameObject quad;
        Vector3 localPos; Quaternion localRot = Quaternion.identity;
        bool placed;
        public bool Visible { get; private set; }

        /// <summary>The pointer this frame, in screen pixels (top left 0,0).</summary>
        public bool PointerOn, PointerDown;
        public float PointerX, PointerY, Scroll;
        /// <summary>Set by the owner: the pointer is over a see-through part (nothing drawn there), so the ray goes on into
        /// the world. Read from the last frame's hover.</summary>
        public bool PassThrough;

        /// <param name="transparent">Alpha-blended (premultiplied content, cleared to transparent): the world shows where
        /// nothing is drawn.</param>
        public VrScreen(string name, int width, int height, float worldWidth, bool transparent = false)
        {
            Width = width; Height = height; WorldWidth = worldWidth;
            Texture = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB) { name = name, filterMode = FilterMode.Trilinear };
            quad = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(quad);
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0) };
            mesh.uv = new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 0), new Vector2(1, 0) };   // render targets keep row 0 at the top
            mesh.normals = new[] { -Vector3.forward, -Vector3.forward, -Vector3.forward, -Vector3.forward };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            if (transparent) mesh.colors32 = new[] { new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255) };
            mesh.RecalculateBounds();
            quad.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mat = new Material(Shader.Find(transparent ? "Sprites/Default" : "Universal Render Pipeline/Unlit")) { name = name };
            mat.SetTexture("_BaseMap", Texture); mat.mainTexture = Texture;
            mat.SetColor("_BaseColor", Color.white);
            var mr = quad.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            quad.SetActive(false);
            All.Add(this);
        }

        /// <summary>Shows or hides it; the first time it's shown (or with <paramref name="recentre"/>) it is put in front of the head.</summary>
        public void Show(bool on, bool recentre = false)
        {
            if (on && (!placed || recentre)) PlaceInFront();
            Visible = on;
            if (!on) PointerOn = PointerDown = false;
            if (quad) quad.SetActive(on);
        }

        /// <summary>About an arm's length in front of the head, a little below the eyes, upright, facing it.</summary>
        public void PlaceInFront()
        {
            if (!VrTools.HeadLocal(out var head, out var rot)) return;
            var fwd = rot * Vector3.forward; fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            localPos = head + fwd * 0.95f + Vector3.down * 0.2f;
            localRot = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(12f, 0, 0);   // tilted back a little
            placed = true;
        }

        /// <summary>Follows the rig (called by VrTools each frame).</summary>
        internal void Follow(Matrix4x4 rig, float rigScale)
        {
            if (!Visible || !quad) return;
            var t = quad.transform;
            t.position = rig.MultiplyPoint3x4(localPos);
            t.rotation = RenderBridge.XrRigRotation * localRot;
            t.localScale = new Vector3(WorldWidth * rigScale, WorldWidth * Height / Width * rigScale, 1);
        }

        /// <summary>Where a world ray meets the screen's front: distance and pixel.</summary>
        internal bool Hit(Ray ray, out float distance, out float x, out float y)
        {
            distance = x = y = 0;
            if (!Visible || !quad) return false;
            var t = quad.transform;
            var n = t.forward;
            float denom = Vector3.Dot(ray.direction, n);
            if (denom <= 1e-5f) return false;    // from behind or edge-on
            float d = Vector3.Dot(t.position - ray.origin, n) / denom;
            if (d <= 0) return false;
            var local = t.InverseTransformPoint(ray.GetPoint(d));
            if (local.x < -0.5f || local.x > 0.5f || local.y < -0.5f || local.y > 0.5f) return false;
            distance = d; x = (local.x + 0.5f) * Width; y = (0.5f - local.y) * Height;
            return true;
        }
    }
}
