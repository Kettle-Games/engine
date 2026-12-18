using System;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Process-wide state the compat layer needs from the host.</summary>
    public static class Engine
    {
        public static EngineOptions Options;
        public static string ProjectRoot = ".";
        public static bool QuitRequested;
        public static void RequestQuit() { if (Application.RaiseWantsToQuit()) QuitRequested = true; }
    }

    /// <summary>Who the running game is (Application.productName, companyName, version, identifier, and the save folder
    /// under persistentDataPath): from a Unity project's ProjectSettings, else from kettle.project.json.</summary>
    public static class Product
    {
        public static string Name = "Kettle Game", Company = "Kettle", Version = "0.1.0", Identifier;
        /// <summary>True once a Unity ProjectSettings section named the product; the Kettle project file then fills only the gaps.</summary>
        public static bool FromUnitySettings;
        public static string Id => Identifier ?? ("com." + Slug(Company) + "." + Slug(Name));

        static string Slug(string s)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in s ?? "") if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.Length > 0 ? sb.ToString() : "game";
        }
    }

    /// <summary>Builds primitives (GameObject.CreatePrimitive). Set by the rendering/physics compat once Mesh and colliders exist.</summary>
    public static class Primitives
    {
        public static Func<PrimitiveType, GameObject> Builder;
        public static GameObject Create(PrimitiveType type)
        {
            if (Builder != null) return Builder(type);
            Log.NotYet("GameObject.CreatePrimitive");
            return new GameObject(type.ToString());
        }
    }
}
