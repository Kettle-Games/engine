using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>The tool pill's camera (EditorSpec 4.9, board R10Cameras): look through one of the scene's cameras in the
/// Editor view, or fly the free camera.</summary>
public sealed partial class StudioShell
{
    /// <summary>The camera the Editor view looks through; none is the free camera.</summary>
    public ObjectId LookThrough { get; set; }

    readonly List<(ObjectId id, string name, string widgetId)> cameraRows = new();
    int cameraRowsSeen = -1;
    string cameraRowsScene;

    /// <summary>The scene's cameras, then the running game's own (its player's follow camera, spawned): read while the
    /// list is open, again on an edit or every quarter second of the game.</summary>
    void RefreshCameraRows()
    {
        int seen = k.History.Timeline.Count * 7919 + (int)((k.Live?.Runtime.Frame ?? 0) / 15);
        if (seen == cameraRowsSeen && cameraRowsScene == k.ActiveScene) return;
        cameraRowsSeen = seen; cameraRowsScene = k.ActiveScene;
        cameraRows.Clear();
        if (k.ActiveScene == null) return;
        foreach (var o in k.Scene.DepthFirst())
            if (o.GetComponent("Camera") != null) cameraRows.Add((o.Id, o.Name, "camera " + o.Name));
        if (k.Live?.Active is { } live)
            foreach (var e in live.Entities)
                if (!e.destroyed && !k.Scene.Contains(e.id) && e.GetComponent<Camera>() != null) cameraRows.Add((e.id, e.name, "camera " + e.name));
    }

    /// <summary>The list above the camera button: Free camera, a rule, then every camera in the open scene by name, a
    /// check on the current one. 200 wide, centred on the button, its bottom 62 above the screen's.</summary>
    void CameraMenu()
    {
        RefreshCameraRows();
        var c = ui.Canvas;
        var under = chrome.CameraButton;
        if (under.W <= 0) { Showing = Menu.None; return; }
        const float w = 200, pad = 6, rowH = 30;
        float h = pad + rowH + 4 + 1 + 4 + cameraRows.Count * (rowH + 2) + pad - 2;
        var panel = new Rect(MathF.Round(under.Center.X - w / 2), screenH - 62 - h, w, h);
        ui.Panel(panel, 14);
        float y = panel.Y + pad;
        if (CameraRow(new Rect(panel.X + pad, y, w - 2 * pad, rowH), "Free camera", "camera free", LookThrough.IsNone)) { LookThrough = ObjectId.None; Showing = Menu.None; }
        y += rowH + 4;
        c.Fill(new Rect(panel.X + pad + 4, y, w - 2 * pad - 8, 1), FocusChrome.Separator);
        y += 1 + 4;
        foreach (var (id, name, widgetId) in cameraRows)
        {
            if (CameraRow(new Rect(panel.X + pad, y, w - 2 * pad, rowH), name, widgetId, LookThrough == id)) { LookThrough = id; Showing = Menu.None; }
            y += rowH + 2;
        }
    }

    bool CameraRow(Rect row, string name, string id, bool current)
    {
        var c = ui.Canvas;
        ui.Place(id, row);
        bool over = row.Contains(ui.Input.Pointer);
        if (over) { ui.Over(row); c.RoundFill(row, 9, new Color(1, 1, 1, 0.08f)); }
        Icons.Draw(c, Icon.Camera, new Vector2(row.X + 10 + 7.5f, row.Center.Y), 15, Theme.Text);
        var clip = c.ClipWithin(new Rect(row.X + 34, row.Y, row.W - 34 - 26, row.H));
        c.Text(row.X + 34, ui.TextY(row), name, Theme.Text);
        c.Clip(clip);
        if (current) Icons.Draw(c, Icon.Check, new Vector2(row.Right - 10 - 6.5f, row.Center.Y), 13, Theme.Text);
        return ui.Clicked(row);
    }

    /// <summary>Looking through a scene camera: the running (or held) copy's place and lens, as the game would draw it.
    /// False when there's none to look through (the free camera then).</summary>
    bool LookThroughView(SceneRenderer renderer)
    {
        if (LookThrough.IsNone || renderer == null) return false;
        if (k.Live?.Active?.Find(LookThrough) is not { destroyed: false } e || e.GetComponent<Camera>() is not { } cam) { LookThrough = ObjectId.None; return false; }
        var world = cam.transform.localToWorldMatrix;
        if (!Matrix4x4.Decompose(world, out _, out var rot, out var eye)) return false;
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(eye), out var view);
        float aspect = screenH > 0 ? screenW / screenH : 16 / 9f;
        var proj = Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(cam.fov * MathF.PI / 180, aspect, cam.near, cam.far);
        renderer.SetView(view, proj, eye);
        return true;
    }
}
