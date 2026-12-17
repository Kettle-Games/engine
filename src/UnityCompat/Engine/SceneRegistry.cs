using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Loaded scenes and their root objects.</summary>
    public static class SceneRegistry
    {
        public sealed class SceneData
        {
            public int Handle;
            public string Name, Path;
            public int BuildIndex = -1;
            public bool IsLoaded;
            public bool IsDirty;
            public readonly List<GameObject> Roots = new List<GameObject>();
            /// <summary>The parsed scene file (for the editor's Save), set by the loader.</summary>
            public object Source;
        }

        static int nextHandle = 1;
        public static readonly List<SceneData> Loaded = new List<SceneData>();
        public static SceneData Active;
        public static SceneData DontDestroy;

        static SceneRegistry() { EnsureDefault(); }

        static void EnsureDefault()
        {
            if (Active != null) return;
            Active = NewScene("Untitled", "");
        }

        public static SceneData NewScene(string name, string path)
        {
            var s = new SceneData { Handle = nextHandle++, Name = name, Path = path, IsLoaded = true };
            Loaded.Add(s);
            return s;
        }

        /// <summary>The scene new GameObjects go into (the active scene, or a scene being loaded).</summary>
        public static SceneData CreationScene => LoadingScene ?? Active;
        public static SceneData LoadingScene;

        public static void AddRoot(GameObject go, SceneData scene)
        {
            scene ??= CreationScene;
            SetSceneRecursive(go, scene);
            if (!scene.Roots.Contains(go)) scene.Roots.Add(go);
        }
        public static void RemoveRoot(GameObject go) => go.sceneData?.Roots.Remove(go);
        public static void Reparented(GameObject go, GameObject newParent)
        {
            if (newParent.sceneData != go.sceneData) SetSceneRecursive(go, newParent.sceneData);
        }
        static void SetSceneRecursive(GameObject go, SceneData s)
        {
            go.sceneData = s;
            foreach (var ch in go.transformRef.children) SetSceneRecursive(ch.go, s);
        }
        public static int RootIndex(GameObject go) => go.sceneData?.Roots.IndexOf(go) ?? 0;
        public static void SetRootIndex(GameObject go, int index)
        {
            var r = go.sceneData?.Roots; if (r == null) return;
            r.Remove(go); r.Insert(Math.Clamp(index, 0, r.Count), go);
        }
        public static void MoveToDontDestroy(GameObject root)
        {
            if (DontDestroy == null) { DontDestroy = new SceneData { Handle = nextHandle++, Name = "DontDestroyOnLoad", Path = "", IsLoaded = true }; Loaded.Add(DontDestroy); }
            if (root.transformRef.parentRef != null) return;
            RemoveRoot(root);
            AddRoot(root, DontDestroy);
        }
        public static void Move(GameObject root, SceneData target)
        {
            if (root.transformRef.parentRef != null) return;
            RemoveRoot(root);
            AddRoot(root, target);
        }
    }
}
