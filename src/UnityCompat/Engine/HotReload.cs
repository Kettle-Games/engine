using System;
using System.Collections.Generic;
using System.Reflection.Metadata;
using UnityEngine;

[assembly: MetadataUpdateHandler(typeof(Kettle.Compat.HotReload))]

namespace Kettle.Compat
{
    /// <summary>
    /// .NET hot reload (PLAN.md decision 6): run the game with <c>projects/bards/tools/watch.ps1</c> (<c>dotnet watch</c>) and an edit to
    /// a method body in Bards' scripts or the engine applies to the running game. The runtime calls this after each
    /// update: reflection caches are dropped, scripts that gained an Update start running, and the editor is told.
    /// A change .NET can't apply in place ("rude edit": a new class field layout, a changed signature) restarts the
    /// game; <see cref="SessionSnapshot"/> puts you back in the same scene and spot.
    /// </summary>
    public static class HotReload
    {
        /// <summary>Raised on the main thread after an update (the types that changed; null = unknown, all).</summary>
        public static event Action<Type[]> Applied;
        static volatile Type[] pending;
        static volatile bool any;
        public static int Count { get; private set; }

        // called by the runtime, on the thread that applied the update
        internal static void ClearCache(Type[] types)
        {
            ScriptMessages.ClearCache();
            SerializedFields.ClearCache();
            UnityEngine.Rendering.VolumeComponent.ClearFieldCache();
            Unity.Netcode.NetworkBehaviour.ClearFieldCache();
        }

        internal static void UpdateApplication(Type[] types)
        {
            pending = types;
            any = true;
        }

        /// <summary>Main thread, once a frame: finishes an update the runtime applied.</summary>
        internal static void Tick()
        {
            if (!any) return;
            any = false;
            var types = pending;
            Count++;
            var changed = types == null ? null : new HashSet<Type>(types);
            int scripts = 0;
            foreach (var mb in PlayerLoop.AllScripts)
            {
                if ((object)mb == null) continue;
                var t = mb.GetType();
                if (changed != null && !changed.Contains(t)) continue;
                PlayerLoop.Refresh(mb, ScriptMessages.For(t));
                scripts++;
            }
            string names = types == null ? "(all)" : types.Length <= 6 ? string.Join(", ", Array.ConvertAll(types, x => x.Name)) : $"{types.Length} types";
            Log.Info($"hot reload #{Count}: {names} updated ({scripts} live script{(scripts == 1 ? "" : "s")} refreshed)");
            try { Applied?.Invoke(types); } catch (Exception e) { Log.Exception(e, "hot reload"); }
        }
    }
}
