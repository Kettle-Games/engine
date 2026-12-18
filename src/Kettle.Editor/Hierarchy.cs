using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using UnityEngine;
using Object = UnityEngine.Object;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    public static partial class EditorApp
    {
        static string hierarchyFilter = "";
        static int hierarchyTab;
        static readonly List<GameObject> filterHits = new List<GameObject>();
        static readonly List<ScriptableObject> assetList = new List<ScriptableObject>();
        static string assetFilter = "";
        static int assetListFrame = -1000;
        static readonly HashSet<Transform> revealPath = new HashSet<Transform>();

        static readonly Vector4 Dim = new Vector4(0.55f, 0.57f, 0.62f, 1f);
        static readonly Vector4 PrefabBlue = new Vector4(0.55f, 0.75f, 1f, 1f);
        static readonly Vector4 Edited = new Vector4(1f, 0.8f, 0.35f, 1f);

        static void HierarchyWindow()
        {
            // on demand: pinned (H, or a click on the left edge) or peeking while the mouse is at the edge; slides in
            hierT = PanelT("Hierarchy");
            hierHovered = false;
            if (hierT <= 0) return;
            var io = ImGui.GetIO();
            float w = 300 * Scale;
            bool open = true;
            bool vis = BeginDockPanel("Hierarchy", ref open, showHierarchy ? null : "peek · click the edge to keep");
            if (!open) { showHierarchy = false; hierPeek = false; }
            hierHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            if (!vis) { ImGui.End(); return; }
            if (ImGui.BeginTabBar("htabs"))
            {
                if (ImGui.BeginTabItem("Scene")) { hierarchyTab = 0; SceneTree(); ImGui.EndTabItem(); }
                if (ImGui.BeginTabItem("Assets")) { hierarchyTab = 1; AssetsTab(); ImGui.EndTabItem(); }
                ImGui.EndTabBar();
            }
            ImGui.End();
        }

        static void SceneTree()
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##filter", "Search by name", ref hierarchyFilter, 128);
            ImGui.BeginChild("tree");
            if (revealSelection && Selected != null)
            {
                revealPath.Clear();
                for (var t = Selected.transform.parent; t != null; t = t.parent) revealPath.Add(t);
            }
            if (hierarchyFilter.Length > 0) FilteredList();
            else
                for (int si = 0; si <= SceneRegistry.Loaded.Count; si++)
                {
                    // the open scenes first, what's kept between scenes last
                    var scene = si < SceneRegistry.Loaded.Count ? SceneRegistry.Loaded[si] : SceneRegistry.DontDestroy;
                    if (scene == null || (si < SceneRegistry.Loaded.Count && scene == SceneRegistry.DontDestroy)) continue;
                    // the scene is the root: its objects under it (and their behaviours are the inspector's cards)
                    int shown = 0; foreach (var r in scene.Roots) if (r != null && (r.hideFlags & HideFlags.HideInHierarchy) == 0) shown++;
                    bool kept = scene == SceneRegistry.DontDestroy;
                    if (kept && shown == 0) continue;
                    ImGui.PushID(scene.Handle);
                    var flags = ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnArrow;
                    float right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
                    ImGui.PushFont(ImGuiBackend.BoldFont);
                    if (kept) ImGui.PushStyleColor(ImGuiCol.Text, Theme.Current.TextDim);
                    bool open = ImGui.TreeNodeEx(kept ? "Kept between scenes" : scene.Name, flags);
                    if (kept) ImGui.PopStyleColor();
                    ImGui.PopFont();
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(kept ? "Objects the game keeps when a scene changes (DontDestroyOnLoad)" : $"Scene {scene.Path}" + (scene == SceneRegistry.Active ? " (active)" : ""));
                    ImGui.SameLine(right - ImGui.CalcTextSize(SceneCount(scene, shown)).X);
                    ImGui.TextDisabled(SceneCount(scene, shown));
                    if (ImGui.BeginPopupContextItem("scene"))
                    {
                        if (!kept && ImGui.MenuItem("Create empty")) CreateEmpty(null);
                        if (ImGui.BeginMenu("Open scene"))
                        {
                            foreach (var s in ProjectScenes())
                                if (ImGui.MenuItem(s.Name, s.BuildIndex >= 0 ? s.BuildIndex.ToString() : null, SceneRegistry.Active?.Path == s.Path) && SceneRegistry.Active?.Path != s.Path)
                                    Notify(OpenScene(s.Path));
                            ImGui.EndMenu();
                        }
                        if (ImGui.MenuItem("New scene…")) { SetCommandText("new scene "); commandFocus = true; commandOpen = true; }
                        ImGui.EndPopup();
                    }
                    if (open)
                    {
                        for (int i = 0; i < scene.Roots.Count; i++) Node(scene.Roots[i]);
                        ImGui.TreePop();
                    }
                    ImGui.PopID();
                }
            revealSelection = false;
            ImGui.EndChild();
        }

        static readonly Dictionary<int, (int n, string s)> sceneCounts = new Dictionary<int, (int, string)>();
        static string SceneCount(SceneRegistry.SceneData scene, int n)
        {
            if (sceneCounts.TryGetValue(scene.Handle, out var c) && c.n == n) return c.s;
            var s = n == 1 ? "1 object" : n + " objects";
            sceneCounts[scene.Handle] = (n, s);
            return s;
        }

        static void Node(GameObject go)
        {
            if (go == null || (go.hideFlags & HideFlags.HideInHierarchy) != 0) return;
            var t = go.transform;
            int n = t.childCount;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (n == 0) flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
            if (go == Selected) flags |= ImGuiTreeNodeFlags.Selected;
            if (revealSelection && revealPath.Contains(t)) ImGui.SetNextItemOpen(true);
            ImGui.PushID(go.GetInstanceID());
            bool inactive = !go.activeInHierarchy;
            bool prefab = SceneSources.TryGet(go, out var src) && src.InPrefabInstance;
            if (inactive) ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            else if (EditCommands.IsDirty(go) || EditCommands.IsDirty(t)) ImGui.PushStyleColor(ImGuiCol.Text, Edited);
            else if (prefab) ImGui.PushStyleColor(ImGuiCol.Text, PrefabBlue);
            else ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
            bool open = ImGui.TreeNodeEx(go.name.Length > 0 ? go.name : "(no name)", flags);
            ImGui.PopStyleColor();
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) Select(go);
            DragSource(go);
            if (go == Selected && revealSelection) ImGui.SetScrollHereY(0.4f);
            if (ImGui.BeginPopupContextItem())
            {
                if (ImGui.MenuItem(go.activeSelf ? "Deactivate" : "Activate")) EditCommands.Set(go, "m_IsActive", !go.activeSelf);
                if (ImGui.MenuItem("Frame")) { Select(go); FrameSelected(); }
                ImGui.Separator();
                if (ImGui.MenuItem("Create empty child")) CreateEmpty(go.transform);
                if (ImGui.MenuItem("Duplicate", "Ctrl+D")) { Select(go); DuplicateSelected(); }
                if (ImGui.MenuItem("Delete", "Del")) { Select(go); DeleteSelected(); }
                ImGui.EndPopup();
            }
            if (open && n > 0)
            {
                for (int i = 0; i < t.childCount; i++) Node(t.GetChild(i).gameObject);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }

        static void FilteredList()
        {
            filterHits.Clear();
            foreach (var scene in SceneRegistry.Loaded)
                foreach (var r in scene.Roots) Collect(r.transform, hierarchyFilter, filterHits);
            ImGui.TextDisabled($"{filterHits.Count} match{(filterHits.Count == 1 ? "" : "es")}");
            int shown = Math.Min(filterHits.Count, 500);
            for (int i = 0; i < shown; i++)
            {
                var go = filterHits[i];
                ImGui.PushID(go.GetInstanceID());
                if (ImGui.Selectable(go.name, go == Selected)) Select(go);
                DragSource(go);
                if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted(PathOf(go.transform)); ImGui.EndTooltip(); }
                ImGui.PopID();
            }
        }

        static void Collect(Transform t, string filter, List<GameObject> dst)
        {
            if (t.name.Contains(filter, StringComparison.OrdinalIgnoreCase)) dst.Add(t.gameObject);
            for (int i = 0; i < t.childCount; i++) Collect(t.GetChild(i), filter, dst);
        }

        public static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        static void AssetsTab()
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##afilter", "Search loaded assets", ref assetFilter, 128);
            if (Time.frameCount - assetListFrame > 60)
            {
                assetListFrame = Time.frameCount;
                assetList.Clear();
                AssetLoader.LoadedAssets(assetList);
                assetList.Sort((a, b) => string.Compare(a.GetType().Name + a.name, b.GetType().Name + b.name, StringComparison.OrdinalIgnoreCase));
            }
            ImGui.BeginChild("assets");
            string lastType = null;
            bool open = true;
            foreach (var a in assetList)
            {
                if (!a) continue;
                if (assetFilter.Length > 0 && !a.name.Contains(assetFilter, StringComparison.OrdinalIgnoreCase) && !a.GetType().Name.Contains(assetFilter, StringComparison.OrdinalIgnoreCase)) continue;
                string type = a.GetType().Name;
                if (type != lastType)
                {
                    if (lastType != null && open) ImGui.TreePop();
                    lastType = type;
                    open = ImGui.TreeNodeEx(type, assetFilter.Length > 0 ? ImGuiTreeNodeFlags.DefaultOpen : 0);
                }
                if (!open) continue;
                ImGui.PushID(a.GetInstanceID());
                if (EditCommands.IsDirty(a)) ImGui.PushStyleColor(ImGuiCol.Text, Edited);
                if (ImGui.Selectable(a.name, a == SelectedAsset)) Inspect(a);
                DragSource(a);
                if (EditCommands.IsDirty(a)) ImGui.PopStyleColor();
                if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted(EditCommands.SaveTarget(a) ?? "made at run time"); ImGui.EndTooltip(); }
                ImGui.PopID();
            }
            if (lastType != null && open) ImGui.TreePop();
            ImGui.EndChild();
        }
    
        // ------------------------------------------------------------------ adding and removing objects

        static void CreateEmpty(Transform parent)
        {
            var go = Structure.CreateEmpty(parent);
            if (go) { Select(go); Status($"Created {go.name}"); }
        }

        static void DuplicateSelected()
        {
            var go = Structure.Duplicate(Selected);
            if (go) { Select(go); Status($"Duplicated as {go.name}"); }
            else Status(Structure.Refusal(Selected, false) ?? "Can't duplicate that");
        }

        static void DeleteSelected()
        {
            var go = Selected;
            if (Structure.Delete(go)) { Select(null); Status($"Deleted {go.name} (Ctrl+Z brings it back)"); }
            else Status(Structure.Refusal(go, false) ?? "Can't delete that");
        }
    }

}
