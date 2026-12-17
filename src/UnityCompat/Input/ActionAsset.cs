using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using UnityEngine.InputSystem.Utilities;

namespace UnityEngine.InputSystem
{
    /// <summary>A set of action maps, loaded from an .inputactions JSON file.
    ///
    /// Kettle asset loading: <see cref="LoadFromFile"/> returns one shared instance per file. Scenes and prefabs
    /// reference the asset's sub-assets as <c>{fileID: F, guid: G, type: 3}</c> where G is the .inputactions' GUID:
    /// resolve F with <see cref="FindSubAsset"/> — an InputActionReference per action (Unity's importer gives action
    /// with id A the fileID XxHash64("Type:MonoBehaviour->" + A + "0"), see <see cref="UnityFileId"/>), or the
    /// asset itself.</summary>
    public class InputActionAsset : ScriptableObject, IInputActionCollection2
    {
        public const string Extension = "inputactions";

        internal readonly List<InputActionMap> m_ActionMaps = new List<InputActionMap>();
        InputActionMap[] m_MapsArray;
        internal InputControlScheme[] m_ControlSchemes = Array.Empty<InputControlScheme>();
        Dictionary<string, InputActionReference> m_References;
        Dictionary<long, InputActionReference> m_ReferencesByFileId;
        internal string m_SourcePath;

        static readonly Dictionary<string, InputActionAsset> s_Loaded = new Dictionary<string, InputActionAsset>(StringComparer.OrdinalIgnoreCase);

        public ReadOnlyArray<InputActionMap> actionMaps => new ReadOnlyArray<InputActionMap>(m_MapsArray ??= m_ActionMaps.ToArray());
        public ReadOnlyArray<InputControlScheme> controlSchemes => new ReadOnlyArray<InputControlScheme>(m_ControlSchemes);
        public bool enabled { get { foreach (var m in m_ActionMaps) if (m.enabled) return true; return false; } }
        public InputBinding? bindingMask { get; set; }
        public ReadOnlyArray<InputDevice>? devices { get; set; }
        public IEnumerable<InputBinding> bindings
        {
            get { foreach (var m in m_ActionMaps) foreach (var a in m.m_Actions) foreach (var b in a.m_Bindings) yield return b; }
        }

        public InputAction this[string actionNameOrId]
        {
            get
            {
                var a = FindAction(actionNameOrId);
                if (a == null) throw new KeyNotFoundException($"Cannot find action '{actionNameOrId}' in '{this}'");
                return a;
            }
        }

        /// <summary>"Action", "Map/Action" or an action id ("{guid}" or bare).</summary>
        public InputAction FindAction(string actionNameOrId, bool throwIfNotFound = false)
        {
            if (string.IsNullOrEmpty(actionNameOrId)) { if (throwIfNotFound) throw new ArgumentNullException(nameof(actionNameOrId)); return null; }
            int slash = actionNameOrId.IndexOf('/');
            if (slash > 0)
            {
                var map = FindActionMap(actionNameOrId.Substring(0, slash));
                var a = map?.FindAction(actionNameOrId.Substring(slash + 1));
                if (a != null) return a;
            }
            else
            {
                foreach (var m in m_ActionMaps)
                {
                    var a = m.FindAction(actionNameOrId);
                    if (a != null) return a;
                }
            }
            if (throwIfNotFound) throw new ArgumentException($"No action '{actionNameOrId}' in '{name}'", nameof(actionNameOrId));
            return null;
        }

        public InputAction FindAction(Guid id)
        {
            foreach (var m in m_ActionMaps) { var a = m.FindAction(id); if (a != null) return a; }
            return null;
        }

        public InputActionMap FindActionMap(string nameOrId, bool throwIfNotFound = false)
        {
            string id = nameOrId?.Trim('{', '}');
            foreach (var m in m_ActionMaps)
                if (string.Equals(m.m_Name, nameOrId, StringComparison.OrdinalIgnoreCase) || string.Equals(m.m_Id, id, StringComparison.OrdinalIgnoreCase))
                    return m;
            if (throwIfNotFound) throw new ArgumentException($"No action map '{nameOrId}' in '{name}'", nameof(nameOrId));
            return null;
        }

        public InputActionMap FindActionMap(Guid id)
        {
            foreach (var m in m_ActionMaps) if (m.id == id) return m;
            return null;
        }

        public InputControlScheme? FindControlScheme(string name)
        {
            foreach (var s in m_ControlSchemes) if (string.Equals(s.name, name, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        public int FindBinding(InputBinding mask, out InputAction action)
        {
            foreach (var m in m_ActionMaps) { int i = m.FindBinding(mask, out action); if (i >= 0) return i; }
            action = null;
            return -1;
        }

        public bool Contains(InputAction action) => action?.actionMap?.asset == this;
        public void Enable() { foreach (var m in m_ActionMaps) m.Enable(); }
        public void Disable() { foreach (var m in m_ActionMaps) m.Disable(); }
        public IEnumerator<InputAction> GetEnumerator() { foreach (var m in m_ActionMaps) foreach (var a in m.m_Actions) yield return a; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        internal void AddMap(InputActionMap map)
        {
            map.m_Asset = this;
            m_ActionMaps.Add(map);
            m_MapsArray = null;
        }

        internal void RemoveMap(InputActionMap map)
        {
            if (m_ActionMaps.Remove(map)) { map.m_Asset = null; m_MapsArray = null; }
        }

        // ---------------------------------------------------------------- JSON

        public string ToJson() => InputActionJson.AssetToJson(this);

        public void LoadFromJson(string json)
        {
            Disable();
            foreach (var m in m_ActionMaps) m.m_Asset = null;
            m_ActionMaps.Clear(); m_MapsArray = null;
            InputActionJson.ParseAsset(json, this);
            m_References = null; m_ReferencesByFileId = null;
        }

        public static InputActionAsset FromJson(string json)
        {
            var asset = CreateInstance<InputActionAsset>();
            asset.LoadFromJson(json);
            return asset;
        }

        /// <summary>Kettle: the asset of an .inputactions file, loaded once per path (every reference to the same file
        /// shares the instance, as in Unity). Null (logged) if it can't be read.</summary>
        public static InputActionAsset LoadFromFile(string path)
        {
            string full = Path.GetFullPath(path);
            if (s_Loaded.TryGetValue(full, out var existing) && existing != null) return existing;
            try
            {
                var asset = CreateInstance<InputActionAsset>();
                asset.LoadFromJson(File.ReadAllText(full));
                if (string.IsNullOrEmpty(asset.name)) asset.name = Path.GetFileNameWithoutExtension(full);
                asset.m_SourcePath = full;
                s_Loaded[full] = asset;
                Kettle.Log.Info($"input: loaded {Path.GetFileName(full)} ({asset.m_ActionMaps.Count} maps)");
                return asset;
            }
            catch (Exception e)
            {
                Kettle.Log.Exception(e, "InputActionAsset.LoadFromFile " + path);
                return null;
            }
        }

        // ---------------------------------------------------------------- references (sub-assets)

        /// <summary>The InputActionReference sub-asset for an action of this asset (one instance per action).</summary>
        public InputActionReference GetReference(InputAction action)
        {
            if (action == null) return null;
            m_References ??= new Dictionary<string, InputActionReference>(StringComparer.OrdinalIgnoreCase);
            if (m_References.TryGetValue(action.idString, out var r)) return r;
            r = InputActionReference.Create(action);
            m_References[action.idString] = r;
            return r;
        }

        /// <summary>The InputActionReference of the action with this id (with or without braces), or null.</summary>
        public InputActionReference FindReferenceByActionId(string actionId)
        {
            var a = FindAction(actionId?.Trim('{', '}'));
            return a != null && a.actionMap?.asset == this ? GetReference(a) : null;
        }

        /// <summary>Kettle asset loader hook: the object a YAML reference {fileID: F, guid: this file's guid} points at —
        /// an action's InputActionReference, or this asset (its main object). Null if F names nothing here.</summary>
        public Object FindSubAsset(long fileId)
        {
            if (fileId == UnityFileId.Of("<root>") || fileId == 11400000) return this;
            if (m_ReferencesByFileId == null)
            {
                m_ReferencesByFileId = new Dictionary<long, InputActionReference>();
                foreach (var m in m_ActionMaps)
                    foreach (var a in m.m_Actions)
                        m_ReferencesByFileId[UnityFileId.Of(a.idString)] = GetReference(a);
            }
            if (m_ReferencesByFileId.TryGetValue(fileId, out var r)) return r;
            Kettle.Log.Warn($"input: no sub-asset with fileID {fileId} in '{name}'");
            return null;
        }

        public override string ToString() => name;
    }

    /// <summary>The local file id Unity's scripted importers give a sub-asset added under an identifier
    /// (AssetImportContext.AddObjectToAsset): XxHash64 of "Type:MonoBehaviour->" + identifier + "0", as a signed long.</summary>
    public static class UnityFileId
    {
        public static long Of(string identifier) => (long)Kettle.Input.XxHash64.Hash(Encoding.UTF8.GetBytes("Type:MonoBehaviour->" + identifier + "0"));
    }

    // ------------------------------------------------------------------ InputActionReference

    /// <summary>A reference to an action inside an InputActionAsset (what [SerializeField] InputActionReference fields hold).</summary>
    public class InputActionReference : ScriptableObject
    {
        [SerializeField] internal InputActionAsset m_Asset;
        [SerializeField] internal string m_ActionId;
        InputAction m_Action;

        public InputActionAsset asset => m_Asset;

        public InputAction action
        {
            get
            {
                if (m_Action == null && m_Asset != null && !string.IsNullOrEmpty(m_ActionId))
                {
                    m_Action = m_Asset.FindAction(m_ActionId);
                    if (m_Action == null) Kettle.Log.Warn($"input: action {m_ActionId} not found in '{m_Asset.name}'");
                }
                return m_Action;
            }
        }

        public void Set(InputAction action)
        {
            if (action == null) { m_Asset = null; m_ActionId = null; m_Action = null; return; }
            m_Asset = action.actionMap?.asset;
            m_ActionId = action.idString;
            m_Action = action;
            name = (action.actionMap != null ? action.actionMap.name + "/" : "") + action.name;
        }

        public void Set(InputActionAsset asset, string mapName, string actionName)
        {
            var map = asset?.FindActionMap(mapName, true);
            Set(map?.FindAction(actionName, true));
        }

        public static InputActionReference Create(InputAction action)
        {
            var r = CreateInstance<InputActionReference>();
            r.Set(action);
            return r;
        }

        public InputAction ToInputAction() => action;
        public static implicit operator InputAction(InputActionReference reference) => reference?.action;

        public override string ToString()
        {
            var a = action;
            return a == null ? base.ToString() : (m_Asset != null ? m_Asset.name + ":" : "") + (a.actionMap != null ? a.actionMap.name + "/" : "") + a.name;
        }
    }

    // ------------------------------------------------------------------ JSON reader / writer

    internal static class InputActionJson
    {
        static readonly JsonDocumentOptions Options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

        internal static void ParseAsset(string json, InputActionAsset asset)
        {
            using var doc = JsonDocument.Parse(json, Options);
            var root = doc.RootElement;
            string n = Str(root, "name");
            if (!string.IsNullOrEmpty(n)) asset.name = n;
            foreach (var map in ReadMaps(root)) asset.AddMap(map);
            if (root.TryGetProperty("controlSchemes", out var schemes) && schemes.ValueKind == JsonValueKind.Array)
            {
                var list = new List<InputControlScheme>();
                foreach (var s in schemes.EnumerateArray())
                {
                    var reqs = new List<InputControlScheme.DeviceRequirement>();
                    if (s.TryGetProperty("devices", out var devs) && devs.ValueKind == JsonValueKind.Array)
                        foreach (var d in devs.EnumerateArray())
                            reqs.Add(new InputControlScheme.DeviceRequirement
                            {
                                m_ControlPath = Str(d, "devicePath"),
                                m_Optional = Bool(d, "isOptional"),
                                m_OrWithPrevious = Bool(d, "isOR"),
                            });
                    list.Add(new InputControlScheme(Str(s, "name"), reqs, Str(s, "bindingGroup")));
                }
                asset.m_ControlSchemes = list.ToArray();
            }
        }

        internal static InputActionMap[] ParseMaps(string json, InputActionAsset asset)
        {
            using var doc = JsonDocument.Parse(json, Options);
            return ReadMaps(doc.RootElement).ToArray();
        }

        static List<InputActionMap> ReadMaps(JsonElement root)
        {
            var result = new List<InputActionMap>();
            if (!root.TryGetProperty("maps", out var maps) || maps.ValueKind != JsonValueKind.Array) return result;
            foreach (var m in maps.EnumerateArray())
            {
                var map = new InputActionMap(Str(m, "name"));
                string mid = Str(m, "id");
                if (!string.IsNullOrEmpty(mid)) map.m_Id = mid;
                if (m.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array)
                    foreach (var a in actions.EnumerateArray())
                    {
                        var type = Str(a, "type") switch { "Button" => InputActionType.Button, "PassThrough" => InputActionType.PassThrough, _ => InputActionType.Value };
                        var action = new InputAction(Str(a, "name"), type, null, Str(a, "interactions"), Str(a, "processors"), Str(a, "expectedControlType"));
                        string aid = Str(a, "id");
                        if (!string.IsNullOrEmpty(aid)) action.m_Id = aid;
                        if (a.TryGetProperty("initialStateCheck", out var isc)) action.m_InitialStateCheck = isc.ValueKind == JsonValueKind.True;
                        map.AddExisting(action);
                    }
                if (m.TryGetProperty("bindings", out var bindings) && bindings.ValueKind == JsonValueKind.Array)
                    foreach (var b in bindings.EnumerateArray())
                    {
                        string actionName = Str(b, "action");
                        var target = FindForBinding(map, actionName);
                        if (target == null)
                        {
                            if (!string.IsNullOrEmpty(actionName)) Kettle.Log.Warn($"input: binding for unknown action '{actionName}' in map '{map.name}'");
                            continue;
                        }
                        var binding = new InputBinding(Str(b, "path"), target.m_Name, Str(b, "groups"), Str(b, "processors"), Str(b, "interactions"), Str(b, "name"))
                        {
                            m_Id = Str(b, "id"),
                            m_IsComposite = Bool(b, "isComposite"),
                            m_IsPartOfComposite = Bool(b, "isPartOfComposite"),
                        };
                        target.AddBindingInternal(binding);
                    }
                result.Add(map);
            }
            return result;
        }

        static InputAction FindForBinding(InputActionMap map, string actionName)
        {
            if (string.IsNullOrEmpty(actionName)) return null;
            int slash = actionName.IndexOf('/');
            if (slash >= 0) actionName = actionName.Substring(slash + 1);
            return map.FindAction(actionName);
        }

        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        internal static string AssetToJson(InputActionAsset asset)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteNumber("version", 1);
                w.WriteString("name", asset.name);
                WriteMaps(w, asset.m_ActionMaps);
                w.WriteStartArray("controlSchemes");
                foreach (var s in asset.m_ControlSchemes)
                {
                    w.WriteStartObject();
                    w.WriteString("name", s.name);
                    w.WriteString("bindingGroup", s.bindingGroup);
                    w.WriteStartArray("devices");
                    foreach (var d in s.deviceRequirements)
                    {
                        w.WriteStartObject();
                        w.WriteString("devicePath", d.controlPath);
                        w.WriteBoolean("isOptional", d.isOptional);
                        w.WriteBoolean("isOR", d.isOR);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        internal static string MapsToJson(IEnumerable<InputActionMap> maps)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                WriteMaps(w, maps);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        static void WriteMaps(Utf8JsonWriter w, IEnumerable<InputActionMap> maps)
        {
            w.WriteStartArray("maps");
            foreach (var m in maps)
            {
                w.WriteStartObject();
                w.WriteString("name", m.name);
                w.WriteString("id", m.m_Id);
                w.WriteStartArray("actions");
                foreach (var a in m.m_Actions)
                {
                    w.WriteStartObject();
                    w.WriteString("name", a.name);
                    w.WriteString("type", a.type.ToString());
                    w.WriteString("id", a.idString);
                    w.WriteString("expectedControlType", a.expectedControlType ?? "");
                    w.WriteString("processors", a.processors ?? "");
                    w.WriteString("interactions", a.interactions ?? "");
                    w.WriteBoolean("initialStateCheck", a.m_InitialStateCheck);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("bindings");
                foreach (var a in m.m_Actions)
                    foreach (var b in a.m_Bindings)
                    {
                        w.WriteStartObject();
                        w.WriteString("name", b.name ?? "");
                        w.WriteString("id", b.m_Id ?? "");
                        w.WriteString("path", b.path ?? "");
                        w.WriteString("interactions", b.interactions ?? "");
                        w.WriteString("processors", b.processors ?? "");
                        w.WriteString("groups", b.groups ?? "");
                        w.WriteString("action", a.name);
                        w.WriteBoolean("isComposite", b.isComposite);
                        w.WriteBoolean("isPartOfComposite", b.isPartOfComposite);
                        w.WriteEndObject();
                    }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
    }
}
