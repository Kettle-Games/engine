using System.Runtime.CompilerServices;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>Where a scene object came from, so the editor can write its changes back: its own document in the
    /// scene file, or an object inside a prefab instance (changes become that instance's m_Modifications).</summary>
    public sealed class SceneSource
    {
        public string ScenePath;        // Assets/....unity
        public long FileId;             // own document id; 0 inside a prefab instance
        public long InstanceDoc;        // the PrefabInstance document (inside an instance)
        public long SourceFileId;       // the object's id in the source prefab file (inside an instance)
        public string SourceGuid;       // that prefab's guid
        public bool InPrefabInstance => InstanceDoc != 0;
        public override string ToString() => InPrefabInstance ? $"{ScenePath} (prefab instance {InstanceDoc}, {SourceGuid}#{SourceFileId})" : $"{ScenePath}#{FileId}";
    }

    public static class SceneSources
    {
        static readonly ConditionalWeakTable<Object, SceneSource> table = new ConditionalWeakTable<Object, SceneSource>();

        public static void Own(Object o, string scenePath, long fileId) => table.AddOrUpdate(o, new SceneSource { ScenePath = scenePath, FileId = fileId });
        public static void InInstance(Object o, string scenePath, long instanceDoc, string sourceGuid, long sourceFileId)
        {
            if (table.TryGetValue(o, out _)) return;   // a stripped/added document already named it
            table.Add(o, new SceneSource { ScenePath = scenePath, InstanceDoc = instanceDoc, SourceGuid = sourceGuid, SourceFileId = sourceFileId });
        }
        public static void Forget(Object o) { if (o is not null) table.Remove(o); }
        public static bool TryGet(Object o, out SceneSource s) { s = null; return o is not null && table.TryGetValue(o, out s); }
    }
}
