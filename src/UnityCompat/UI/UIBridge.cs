using Kettle;
using System;
using System.Reflection;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>
    /// The screen size the UI lays out against. Reads <c>UnityEngine.Screen.width/height</c> once the Graphics
    /// area provides it (bound by reflection at first use, so no compile-time dependency); until then, or to
    /// override it, the host sets <see cref="Width"/>/<see cref="Height"/> (headless default 1920x1080).
    /// </summary>
    public static class UIScreen
    {
        static int width = 1920, height = 1080;
        static bool overridden;
        static Func<int> screenW, screenH;
        static bool bound;

        /// <summary>Host override: fixes the UI screen size (e.g. the window/backbuffer size).</summary>
        public static void Set(int w, int h) { width = Math.Max(1, w); height = Math.Max(1, h); overridden = true; }
        public static void ClearOverride() => overridden = false;

        public static int Width { get { Resolve(); return width; } set => Set(value, height); }
        public static int Height { get { Resolve(); return height; } set => Set(width, value); }

        static void Resolve()
        {
            if (overridden) return;
            if (!bound)
            {
                bound = true;
                screenW = UIBridge.BindStatic<int>("UnityEngine.Screen", "width");
                screenH = UIBridge.BindStatic<int>("UnityEngine.Screen", "height");
            }
            if (screenW != null && screenH != null)
            {
                int w = screenW(), h = screenH();
                if (w > 0 && h > 0) { width = w; height = h; }
            }
        }
    }

    /// <summary>
    /// Late-bound access to members other compat areas own (Sprite, Texture, Camera), found by reflection on
    /// first use so this folder compiles on its own. When a member is missing the call returns a default and
    /// logs "not yet". (Once all areas are merged these can become direct calls.)
    /// </summary>
    public static class UIBridge
    {
        static Func<Sprite, Texture> spriteTexture;
        static Func<Sprite, Rect> spriteRect, spriteTextureRect;
        static Func<Sprite, Vector4> spriteBorder;
        static Func<Sprite, float> spritePpu;
        static Func<Sprite, Vector2> spritePivot;
        static Func<Texture, int> texWidth, texHeight;
        static Func<Camera, Vector3, Ray> camRay;
        static Func<Camera, Vector3, Vector3> camW2S;
        static Func<Camera, float> camFov, camOrthoSize, camAspect, camNear;
        static Func<Camera, bool> camOrtho;
        static Func<Camera, Rect> camPixelRect;
        static Func<Camera> camMain;
        static bool bound;

        static void Bind()
        {
            if (bound) return;
            bound = true;
            spriteTexture = Prop<Sprite, Texture>("texture");
            spriteRect = Prop<Sprite, Rect>("rect");
            spriteTextureRect = Prop<Sprite, Rect>("textureRect");
            spriteBorder = Prop<Sprite, Vector4>("border");
            spritePpu = Prop<Sprite, float>("pixelsPerUnit");
            spritePivot = Prop<Sprite, Vector2>("pivot");
            texWidth = Prop<Texture, int>("width");
            texHeight = Prop<Texture, int>("height");
            camRay = Method<Camera, Vector3, Ray>("ScreenPointToRay");
            camW2S = Method<Camera, Vector3, Vector3>("WorldToScreenPoint");
            camFov = Prop<Camera, float>("fieldOfView");
            camOrthoSize = Prop<Camera, float>("orthographicSize");
            camAspect = Prop<Camera, float>("aspect");
            camNear = Prop<Camera, float>("nearClipPlane");
            camOrtho = Prop<Camera, bool>("orthographic");
            camPixelRect = Prop<Camera, Rect>("pixelRect");
            camMain = BindStatic<Camera>("UnityEngine.Camera", "main");
        }

        internal static Func<T, R> Prop<T, R>(string name)
        {
            try
            {
                var p = typeof(T).GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
                var g = p?.GetGetMethod();
                if (g == null || !typeof(R).IsAssignableFrom(p.PropertyType)) return null;
                if (p.PropertyType != typeof(R)) // covariant reference return
                    return (Func<T, R>)Delegate.CreateDelegate(typeof(Func<T, R>), g, false);
                return (Func<T, R>)Delegate.CreateDelegate(typeof(Func<T, R>), g, false);
            }
            catch { return null; }
        }
        internal static Func<T, A, R> Method<T, A, R>(string name)
        {
            try
            {
                var m = typeof(T).GetMethod(name, BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(A) }, null);
                if (m == null || m.ReturnType != typeof(R)) return null;
                return (Func<T, A, R>)Delegate.CreateDelegate(typeof(Func<T, A, R>), m, false);
            }
            catch { return null; }
        }
        internal static Func<R> BindStatic<R>(string typeName, string prop)
        {
            try
            {
                var t = typeof(UnityEngine.Object).Assembly.GetType(typeName);
                var p = t?.GetProperty(prop, BindingFlags.Static | BindingFlags.Public);
                var g = p?.GetGetMethod();
                if (g == null || !typeof(R).IsAssignableFrom(p.PropertyType)) return null;
                return (Func<R>)Delegate.CreateDelegate(typeof(Func<R>), g, false);
            }
            catch { return null; }
        }

        static T Missing<T>(string what, T fallback) { Log.NotYet(what); return fallback; }

        public static Texture SpriteTexture(Sprite s) { Bind(); return s == null ? null : spriteTexture != null ? spriteTexture(s) : Missing<Texture>("UI needs Sprite.texture", null); }
        public static Rect SpriteRect(Sprite s) { Bind(); return s == null ? default : spriteRect != null ? spriteRect(s) : Missing("UI needs Sprite.rect", new Rect(0, 0, 1, 1)); }
        public static Rect SpriteTextureRect(Sprite s) { Bind(); return s == null ? default : spriteTextureRect != null ? spriteTextureRect(s) : SpriteRect(s); }
        public static Vector4 SpriteBorder(Sprite s) { Bind(); return s == null ? default : spriteBorder != null ? spriteBorder(s) : Missing("UI needs Sprite.border", Vector4.zero); }
        public static float SpritePixelsPerUnit(Sprite s) { Bind(); return s == null ? 100f : spritePpu != null ? spritePpu(s) : 100f; }
        public static Vector2 SpritePivot(Sprite s) { Bind(); return s == null ? default : spritePivot != null ? spritePivot(s) : SpriteRect(s).size * 0.5f; }
        public static int TextureWidth(Texture t) { Bind(); return t == null ? 0 : texWidth != null ? texWidth(t) : Missing("UI needs Texture.width", 1); }
        public static int TextureHeight(Texture t) { Bind(); return t == null ? 0 : texHeight != null ? texHeight(t) : Missing("UI needs Texture.height", 1); }

        public static Camera MainCamera() { Bind(); return camMain != null ? camMain() : null; }
        public static float CameraFov(Camera c) { Bind(); return camFov != null ? camFov(c) : 60f; }
        public static float CameraOrthoSize(Camera c) { Bind(); return camOrthoSize != null ? camOrthoSize(c) : 5f; }
        public static bool CameraOrthographic(Camera c) { Bind(); return camOrtho != null && camOrtho(c); }
        public static float CameraNear(Camera c) { Bind(); return camNear != null ? camNear(c) : 0.3f; }
        public static float CameraAspect(Camera c) { Bind(); return camAspect != null ? camAspect(c) : (float)UIScreen.Width / UIScreen.Height; }
        public static Rect CameraPixelRect(Camera c) { Bind(); return camPixelRect != null ? camPixelRect(c) : new Rect(0, 0, UIScreen.Width, UIScreen.Height); }

        /// <summary>Camera.ScreenPointToRay, or a pinhole approximation from the camera's transform and FOV.</summary>
        public static Ray ScreenPointToRay(Camera c, Vector2 screen)
        {
            Bind();
            if (camRay != null) return camRay(c, screen);
            var t = c.transform;
            var pr = CameraPixelRect(c);
            float nx = (screen.x - pr.x) / pr.width * 2f - 1f, ny = (screen.y - pr.y) / pr.height * 2f - 1f;
            if (CameraOrthographic(c))
            {
                float h = CameraOrthoSize(c), w = h * CameraAspect(c);
                return new Ray(t.position + t.right * (nx * w) + t.up * (ny * h), t.forward);
            }
            float tan = Mathf.Tan(CameraFov(c) * 0.5f * Mathf.Deg2Rad);
            var dir = t.forward + t.right * (nx * tan * CameraAspect(c)) + t.up * (ny * tan);
            return new Ray(t.position, dir.normalized);
        }

        /// <summary>Camera.WorldToScreenPoint, or a pinhole approximation.</summary>
        public static Vector3 WorldToScreenPoint(Camera c, Vector3 world)
        {
            Bind();
            if (camW2S != null) return camW2S(c, world);
            var t = c.transform;
            var local = t.InverseTransformPoint(world);
            var pr = CameraPixelRect(c);
            float nx, ny;
            if (CameraOrthographic(c))
            {
                float h = CameraOrthoSize(c), w = h * CameraAspect(c);
                nx = local.x / w; ny = local.y / h;
            }
            else
            {
                float tan = Mathf.Tan(CameraFov(c) * 0.5f * Mathf.Deg2Rad);
                float z = Mathf.Max(local.z, 1e-5f);
                nx = local.x / (z * tan * CameraAspect(c)); ny = local.y / (z * tan);
            }
            return new Vector3(pr.x + (nx * 0.5f + 0.5f) * pr.width, pr.y + (ny * 0.5f + 0.5f) * pr.height, local.z);
        }
    }
}
