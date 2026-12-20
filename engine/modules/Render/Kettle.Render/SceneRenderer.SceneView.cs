using System.Numerics;

namespace Kettle.Render;

// The editor's view (SetView) as Unity's scene view: a camera of its own, cameraType SceneView, kept off-stage (in a
// scene that is never loaded or saved) and moved to the view each frame. The pipeline's camera callbacks fire for it
// instead of the game's cameras, so what Bards draws from them (its grass, scatter and ground detail fields, each
// culled by the camera it's given) shows in the editor; draws a script aims at that camera are drawn there.
public sealed partial class SceneRenderer
{
    Camera sceneView;
    LiveScene sceneViewStage;
    readonly List<Camera> sceneViewList = new(1);

    /// <summary>The editor view's camera while <see cref="SetView"/> is in use (null otherwise).</summary>
    public Camera SceneViewCamera => customView && !forTexture ? sceneView : null;

    /// <summary>The cameras whose pipeline callbacks fire this frame: the editor view's own, else those drawn.</summary>
    List<Camera> CallbackCameras(LiveScene scene)
    {
        if (!customView || forTexture) return drawnCameras;
        if (sceneView == null || sceneView.isDestroyed || !ReferenceEquals(sceneViewStage.runtime, scene.runtime))
        {
            sceneViewStage = scene.runtime.Offstage("Scene View");
            sceneView = sceneViewStage.Spawn("SceneCamera").AddComponent<Camera>();
            sceneView.cameraType = CameraType.SceneView;
            sceneViewList.Clear();
            sceneViewList.Add(sceneView);
        }
        // where the view is, and its lens, from the matrices it was given (left-handed, as Camera.Projection makes them)
        var t = sceneView.transform;
        if (Matrix4x4.Invert(viewOverride, out var world))
        {
            t.position = eyeOverride;
            t.rotation = Quaternion.CreateFromRotationMatrix(Normalized(world));
        }
        var p = projectionOverride;
        if (p.M44 > 0.5f)
        {
            // orthographic: M22 = 2 / height, M33 = 1 / (far - near), M43 = -near / (far - near)
            sceneView.orthographic = true;
            sceneView.orthographicSize = p.M22 != 0 ? 1 / p.M22 : 5;
            if (p.M33 != 0) { sceneView.near = -p.M43 / p.M33; sceneView.far = sceneView.near + 1 / p.M33; }
        }
        else
        {
            // perspective: M22 = 1 / tan(fov / 2), M33 = far / (far - near), M43 = -near · M33
            sceneView.orthographic = false;
            if (p.M22 > 0) sceneView.fov = 2 * MathF.Atan(1 / p.M22) * (180 / MathF.PI);
            if (p.M33 != 0 && p.M33 != 1)
            {
                sceneView.near = -p.M43 / p.M33;
                sceneView.far = p.M33 * sceneView.near / (p.M33 - 1);
            }
        }
        return sceneViewList;
    }
}
