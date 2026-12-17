using System;
using System.Collections.Generic;
using System.Text;

namespace UnityEngine.InputSystem
{
    /// <summary>Building actions in code (AddBinding, AddCompositeBinding().With(...), AddAction, AddActionMap).</summary>
    public static class InputActionSetupExtensions
    {
        public static InputActionMap AddActionMap(this InputActionAsset asset, string name)
        {
            var map = new InputActionMap(name);
            asset.AddMap(map);
            return map;
        }

        public static void AddActionMap(this InputActionAsset asset, InputActionMap map) => asset.AddMap(map);
        public static void RemoveActionMap(this InputActionAsset asset, InputActionMap map) => asset.RemoveMap(map);

        public static InputAction AddAction(this InputActionMap map, string name, InputActionType type = default, string binding = null,
            string interactions = null, string processors = null, string groups = null, string expectedControlType = null)
        {
            var action = new InputAction(name, type, null, interactions, processors, expectedControlType);
            map.AddExisting(action);
            if (!string.IsNullOrEmpty(binding)) action.AddBindingInternal(new InputBinding(binding, name, groups));
            return action;
        }

        public static BindingSyntax AddBinding(this InputAction action, string path, string interactions = null, string processors = null, string groups = null)
            => new BindingSyntax(action, action.AddBindingInternal(new InputBinding(path, action.name, groups, processors, interactions)));

        public static BindingSyntax AddBinding(this InputAction action, InputBinding binding)
            => new BindingSyntax(action, action.AddBindingInternal(binding));

        public static BindingSyntax AddBinding(this InputAction action, InputControl control) => AddBinding(action, control.path);

        public static BindingSyntax AddBinding(this InputActionMap map, string path, InputAction action, string interactions = null, string processors = null, string groups = null)
            => AddBinding(action, path, interactions, processors, groups);

        public static CompositeSyntax AddCompositeBinding(this InputAction action, string composite, string interactions = null, string processors = null)
        {
            var b = new InputBinding(composite, action.name, null, processors, interactions, composite) { m_IsComposite = true };
            int index = action.AddBindingInternal(b);
            return new CompositeSyntax(action, index);
        }

        public static BindingSyntax ChangeBinding(this InputAction action, int index) => new BindingSyntax(action, index);

        public static BindingSyntax ChangeBinding(this InputAction action, InputBinding match)
        {
            var b = action.m_Bindings;
            for (int i = 0; i < b.Count; i++) if (match.Matches(b[i])) return new BindingSyntax(action, i);
            return new BindingSyntax(action, -1);
        }

        public static BindingSyntax ChangeBindingWithPath(this InputAction action, string path) => ChangeBinding(action, new InputBinding { m_Path = path });

        public struct BindingSyntax
        {
            readonly InputAction action;
            readonly int index;
            internal BindingSyntax(InputAction action, int index) { this.action = action; this.index = index; }

            public bool valid => action != null && index >= 0 && index < action.m_Bindings.Count;
            public int bindingIndex => index;
            public InputBinding binding => valid ? action.m_Bindings[index] : default;

            BindingSyntax Modify(Func<InputBinding, InputBinding> f)
            {
                if (!valid) return this;
                action.m_Bindings[index] = f(action.m_Bindings[index]);
                action.BindingsChanged();
                return this;
            }

            public BindingSyntax WithName(string name) => Modify(b => { b.m_Name = name; return b; });
            public BindingSyntax WithPath(string path) => Modify(b => { b.m_Path = path; return b; });
            public BindingSyntax WithGroup(string group) => Modify(b => { b.m_Groups = string.IsNullOrEmpty(b.m_Groups) ? group : b.m_Groups + InputBinding.Separator + group; return b; });
            public BindingSyntax WithGroups(string groups) => Modify(b => { b.m_Groups = groups; return b; });
            public BindingSyntax WithProcessor(string processor) => Modify(b => { b.m_Processors = string.IsNullOrEmpty(b.m_Processors) ? processor : b.m_Processors + "," + processor; return b; });
            public BindingSyntax WithProcessors(string processors) => Modify(b => { b.m_Processors = processors; return b; });
            public BindingSyntax WithInteraction(string interaction) => Modify(b => { b.m_Interactions = string.IsNullOrEmpty(b.m_Interactions) ? interaction : b.m_Interactions + "," + interaction; return b; });
            public BindingSyntax WithInteractions(string interactions) => Modify(b => { b.m_Interactions = interactions; return b; });
            public BindingSyntax To(InputBinding binding) => Modify(_ => binding);
            public void Erase()
            {
                if (!valid) return;
                action.m_Bindings.RemoveAt(index);
                action.BindingsChanged();
            }
        }

        public struct CompositeSyntax
        {
            readonly InputAction action;
            readonly int index;
            internal CompositeSyntax(InputAction action, int compositeIndex) { this.action = action; index = compositeIndex; }

            public int bindingIndex => index;

            public CompositeSyntax With(string name, string binding, string groups = null, string processors = null)
            {
                var part = new InputBinding(binding, action.name, groups, processors, null, name) { m_IsPartOfComposite = true };
                // parts follow their composite (and its earlier parts)
                int at = index + 1;
                var list = action.m_Bindings;
                while (at < list.Count && list[at].m_IsPartOfComposite) at++;
                if (string.IsNullOrEmpty(part.m_Id)) part.m_Id = Guid.NewGuid().ToString();
                list.Insert(at, part);
                action.BindingsChanged();
                return this;
            }
        }
    }

    /// <summary>Binding queries and overrides. Interactive rebinding isn't implemented yet.</summary>
    public static class InputActionRebindingExtensions
    {
        /// <summary>The index in action.bindings of the binding that resolved to <paramref name="control"/> (a composite part's own index), or -1.</summary>
        public static int GetBindingIndexForControl(this InputAction action, InputControl control)
            => action == null ? -1 : action.BindingIndexOf(control);

        public static int GetBindingIndex(this InputAction action, InputBinding bindingMask)
        {
            var b = action.m_Bindings;
            for (int i = 0; i < b.Count; i++) if (bindingMask.Matches(b[i])) return i;
            return -1;
        }

        public static int GetBindingIndex(this InputAction action, string group = null, string path = null)
            => GetBindingIndex(action, new InputBinding { m_Groups = group, m_Path = path });

        public static string GetBindingDisplayString(this InputAction action, InputBinding.DisplayStringOptions options = default, string group = null)
        {
            if (action == null) return string.Empty;
            var sb = new StringBuilder();
            var b = action.m_Bindings;
            for (int i = 0; i < b.Count; i++)
            {
                if (b[i].m_IsPartOfComposite) continue;
                if (group != null && !new InputBinding { m_Groups = group }.Matches(b[i])) continue;
                string s = GetBindingDisplayString(action, i, options);
                if (string.IsNullOrEmpty(s)) continue;
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append(s);
            }
            return sb.ToString();
        }

        public static string GetBindingDisplayString(this InputAction action, int bindingIndex, InputBinding.DisplayStringOptions options = default)
            => GetBindingDisplayString(action, bindingIndex, out _, out _, options);

        public static string GetBindingDisplayString(this InputAction action, int bindingIndex, out string deviceLayoutName, out string controlPath, InputBinding.DisplayStringOptions options = default)
        {
            deviceLayoutName = null; controlPath = null;
            if (action == null || bindingIndex < 0 || bindingIndex >= action.m_Bindings.Count) return string.Empty;
            var b = action.m_Bindings[bindingIndex];
            if (!b.m_IsComposite) return b.ToDisplayString(out deviceLayoutName, out controlPath, options);
            var sb = new StringBuilder();
            for (int i = bindingIndex + 1; i < action.m_Bindings.Count && action.m_Bindings[i].m_IsPartOfComposite; i++)
            {
                if (sb.Length > 0) sb.Append('/');
                sb.Append(action.m_Bindings[i].ToDisplayString(options));
            }
            return sb.ToString();
        }

        public static void ApplyBindingOverride(this InputAction action, string newPath, string group = null, string path = null)
            => ApplyBindingOverride(action, new InputBinding { m_OverridePath = newPath, m_Groups = group, m_Path = path });

        public static void ApplyBindingOverride(this InputAction action, InputBinding bindingOverride)
        {
            var mask = bindingOverride; mask.m_OverridePath = null; mask.m_OverrideInteractions = null; mask.m_OverrideProcessors = null;
            var b = action.m_Bindings;
            for (int i = 0; i < b.Count; i++)
                if (mask.Matches(b[i])) { ApplyAt(action, i, bindingOverride); return; }
        }

        public static void ApplyBindingOverride(this InputAction action, int bindingIndex, string path)
            => ApplyAt(action, bindingIndex, new InputBinding { m_OverridePath = path });

        public static void ApplyBindingOverride(this InputAction action, int bindingIndex, InputBinding bindingOverride)
            => ApplyAt(action, bindingIndex, bindingOverride);

        static void ApplyAt(InputAction action, int i, InputBinding o)
        {
            if (i < 0 || i >= action.m_Bindings.Count) return;
            var b = action.m_Bindings[i];
            b.m_OverridePath = o.m_OverridePath;
            b.m_OverrideInteractions = o.m_OverrideInteractions;
            b.m_OverrideProcessors = o.m_OverrideProcessors;
            action.m_Bindings[i] = b;
            action.BindingsChanged();
        }

        public static void RemoveBindingOverride(this InputAction action, int bindingIndex)
            => ApplyAt(action, bindingIndex, default);

        public static void RemoveAllBindingOverrides(this InputAction action)
        {
            for (int i = 0; i < action.m_Bindings.Count; i++)
                if (action.m_Bindings[i].hasOverrides) ApplyAt(action, i, default);
        }

        public static void RemoveAllBindingOverrides(this IInputActionCollection2 actions)
        {
            foreach (var a in actions) RemoveAllBindingOverrides(a);
        }

        public static string SaveBindingOverridesAsJson(this IInputActionCollection2 actions)
        {
            var sb = new StringBuilder("{\"bindings\":[");
            bool first = true;
            foreach (var a in actions)
                foreach (var b in a.m_Bindings)
                {
                    if (!b.hasOverrides) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"action\":\"").Append(Escape((a.actionMap != null ? a.actionMap.name + "/" : "") + a.name))
                      .Append("\",\"id\":\"").Append(b.m_Id).Append("\",\"path\":\"").Append(Escape(b.m_OverridePath ?? ""))
                      .Append("\",\"interactions\":\"").Append(Escape(b.m_OverrideInteractions ?? ""))
                      .Append("\",\"processors\":\"").Append(Escape(b.m_OverrideProcessors ?? "")).Append("\"}");
                }
            return sb.Append("]}").ToString();
        }

        public static string SaveBindingOverridesAsJson(this InputAction action)
            => SaveBindingOverridesAsJson(new SingleActionCollection(action));

        sealed class SingleActionCollection : IInputActionCollection2
        {
            readonly InputAction action;
            public SingleActionCollection(InputAction action) { this.action = action; }
            public InputBinding? bindingMask { get; set; }
            public Utilities.ReadOnlyArray<InputDevice>? devices { get; set; }
            public Utilities.ReadOnlyArray<InputControlScheme> controlSchemes => default;
            public IEnumerable<InputBinding> bindings => action.m_Bindings;
            public bool Contains(InputAction a) => a == action;
            public void Enable() => action.Enable();
            public void Disable() => action.Disable();
            public InputAction FindAction(string nameOrId, bool throwIfNotFound = false) => string.Equals(action.name, nameOrId, StringComparison.OrdinalIgnoreCase) ? action : null;
            public int FindBinding(InputBinding mask, out InputAction a) { a = action; return action.GetBindingIndex(mask); }
            public IEnumerator<InputAction> GetEnumerator() { yield return action; }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        public static void LoadBindingOverridesFromJson(this IInputActionCollection2 actions, string json, bool removeExisting = true)
        {
            if (removeExisting) RemoveAllBindingOverrides(actions);
            if (string.IsNullOrEmpty(json)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("bindings", out var list)) return;
            foreach (var e in list.EnumerateArray())
            {
                string id = e.TryGetProperty("id", out var v) ? v.GetString() : null;
                foreach (var a in actions)
                    for (int i = 0; i < a.m_Bindings.Count; i++)
                        if (string.Equals(a.m_Bindings[i].m_Id, id, StringComparison.OrdinalIgnoreCase))
                        {
                            string Get(string k) { var s = e.TryGetProperty(k, out var x) ? x.GetString() : null; return string.IsNullOrEmpty(s) ? null : s; }
                            ApplyAt(a, i, new InputBinding { m_OverridePath = Get("path"), m_OverrideInteractions = Get("interactions"), m_OverrideProcessors = Get("processors") });
                        }
            }
        }

        static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        public static RebindingOperation PerformInteractiveRebinding(this InputAction action, int bindingIndex = -1)
        {
            Kettle.Log.NotYet("InputAction.PerformInteractiveRebinding");
            return new RebindingOperation();
        }

        public sealed class RebindingOperation : IDisposable
        {
            public InputAction action => null;
            public InputControl selectedControl => null;
            public bool completed => false;
            public bool canceled => true;
            public RebindingOperation WithControlsExcluding(string path) => this;
            public RebindingOperation WithControlsHavingToMatchPath(string path) => this;
            public RebindingOperation WithCancelingThrough(string binding) => this;
            public RebindingOperation WithTargetBinding(int bindingIndex) => this;
            public RebindingOperation WithBindingGroup(string group) => this;
            public RebindingOperation WithExpectedControlType(string layoutName) => this;
            public RebindingOperation OnMatchWaitForAnother(float seconds) => this;
            public RebindingOperation OnComplete(Action<RebindingOperation> callback) => this;
            public RebindingOperation OnCancel(Action<RebindingOperation> callback) => this;
            public RebindingOperation Start() { Kettle.Log.NotYet("RebindingOperation.Start"); return this; }
            public void Cancel() { }
            public void Dispose() { }
        }
    }
}
