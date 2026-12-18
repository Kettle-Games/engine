using Kettle.Editor;

namespace Bards.Host
{
    /// <summary>
    /// What Bards adds to the engine's editor: its workspaces (docs/EditorLook.md: Tune, World, UI, Audio, Perf, this
    /// project's choice) and its own value drawings. A workspace decides which panels and tools are offered; the user's
    /// pins and panel places are kept per project in the edit layer.
    /// </summary>
    static class BardsEditor
    {
        public static void Install()
        {
            string[] objectTools = { "select", "move", "rotate", "scale" };
            // World first: Bards is mostly built in its world (sculpting, the plan, placing)
            EditorApp.DefineWorkspace("World", panels: new[] { "Inspector", "Hierarchy", "Activity", "Jobs", "Terrain", "World plan" });
            EditorApp.DefineWorkspace("Tune", panels: new[] { "Inspector", "Hierarchy", "Activity", "Jobs" }, tools: objectTools);
            EditorApp.DefineWorkspace("UI", panels: new[] { "UI inspector", "Inspector", "Hierarchy", "Activity" }, tools: new[] { "select" }, pinned: new[] { "UI inspector" });
            EditorApp.DefineWorkspace("Audio", panels: new[] { "Inspector", "Hierarchy", "Activity" }, tools: new[] { "select", "move" });
            EditorApp.DefineWorkspace("Perf", panels: new[] { "Frame", "Inspector", "Hierarchy", "Jobs" }, tools: new[] { "select" }, pinned: new[] { "Frame" });
            FootfallPreview.Install();
        }
    }
}
