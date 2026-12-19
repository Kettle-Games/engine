using System;
using System.Collections.Generic;
using Kettle.Render;
using Kettle.Shaders;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using N = System.Numerics;
using Camera = UnityEngine.Camera;
using Light = UnityEngine.Light;
using Material = UnityEngine.Material;
using Mesh = UnityEngine.Mesh;
using Debug = UnityEngine.Debug;
using ShadowCastingMode = UnityEngine.Rendering.ShadowCastingMode;

namespace Kettle.Compat
{
    /// <summary>Feeds the compat scene (RenderWorld: renderers, cameras, lights, terrains, immediate draws, volumes,
    /// RenderSettings, global shader state) into Kettle's SceneRenderer, one camera at a time, raising the URP
    /// camera callbacks around each. Runs at PlayerLoop.Render.</summary>
    public sealed partial class RenderBridge : IDisposable
    {
        public static RenderBridge Instance;

        readonly GpuDevice gpu;
        public readonly SceneRenderer Renderer;
        public readonly GpuResources Res;
        readonly ShaderCompiler compiler;

        // shadows: a new URP asset's defaults; the project's pipeline asset or quality settings override them (SetupLighting)
        public float ShadowDistance = 50; public int ShadowCascades = 4; public int ShadowResolution = 2048;
        public N.Vector3 CascadeSplits = new N.Vector3(0.067f, 0.2f, 0.467f);
        public float ShadowDepthBias = 1f, ShadowNormalBias = 1f; public bool SoftShadows = true;   // URP's defaults, for projects without a pipeline asset

        readonly List<Camera> cameras = new List<Camera>(8);
        readonly List<ViewSetup> oneView = new List<ViewSetup>(1);
        readonly Dictionary<Camera, ViewSetup> views = new Dictionary<Camera, ViewSetup>();
        readonly HashSet<UnityEngine.Renderer> lodHidden = new HashSet<UnityEngine.Renderer>();
        readonly HashSet<string> wantedKeywords = new HashSet<string>(StringComparer.Ordinal);
        int globalsVersion = int.MinValue;
        PostResult post;

        public RenderBridge(GpuDevice gpu, string projectRoot)
        {
            this.gpu = gpu;
            // --shader-cache dir: compiled variants there (a shipped build carries its own, made when it was built)
            string cache = Engine.Options != null && Engine.Options.Extra.TryGetValue("shader-cache", out var sc) && sc != "true" ? sc : null;
            compiler = new ShaderCompiler(new ShaderCompilerOptions { ProjectRoot = projectRoot, CacheDirectory = cache });
            Renderer = new SceneRenderer(gpu, compiler);
            Res = new GpuResources(gpu, Renderer.Uploads, Renderer.WhiteTexture);
            Mesh.DestroyHook += m => Res.Release(m);
            RenderTexture.ReleaseHook += rt => Res.Release(rt);
            Renderer.ColorStage = OnColorStage;
        }

        public void Dispose() { Renderer.Dispose(); compiler.Dispose(); }

        // ------------------------------------------------------------------ frame
        public void Frame()
        {
            FrameStats();
            RenderAllocBegin();
            try { FrameCore(); } finally { RenderAllocEnd(); }
        }

        void FrameCore()
        {
            ScreenState.Width = gpu.Width; ScreenState.Height = gpu.Height;
            long ap = AllocProfile.On ? AllocProfile.Now() : 0;
            Res.BeginFrame();
            Renderer.Time = UnityEngine.Time.timeSinceLevelLoad;
            Renderer.DeltaTime = Math.Max(1e-4f, UnityEngine.Time.deltaTime);
            SyncTerrains();
            DrainCommands();
            if (AllocProfile.On) { AllocProfile.Add("render: begin, terrains, commands", null, ap); ap = AllocProfile.Now(); }

            RenderWorld.SortedCameras(cameras);
            if (DebugPose != null && !HasBaseCamera()) EnsureDebugCamera();
            RenderCallbacks.RaiseBeginContextRendering(cameras);
            if (xrQualityApplied && !XrOn) XrQualityUpdate(false);
            bool backbuffer = false, posed = false;
            screenSeen = false;
            for (int i = 0; i < cameras.Count; i++)
            {
                var cam = cameras[i];
                if (!cam || !cam.isActiveAndEnabled) continue;
                var extra = cam.GetComponent<UniversalAdditionalCameraData>();
                if (extra != null && extra.renderType == CameraRenderType.Overlay) continue;   // drawn with its base camera (not yet)
                // the debug pose moves the camera itself while it renders, so the game's own per-camera culling (Bards'
                // grass chunks and scatter, frustum-tested in beginCameraRendering) sees the posed view
                bool movePose = !poseViewOnly && DebugPose != null && !posed && cam.targetTexture == null && (extra == null || extra.renderType == CameraRenderType.Base);
                Vector3 keptPos = default; Quaternion keptRot = default;
                if (movePose)
                {
                    keptPos = cam.transform.position; keptRot = cam.transform.rotation;
                    var p = DebugPose;
                    cam.transform.SetPositionAndRotation(new Vector3(p[0], p[1], p[2]), Quaternion.Euler(p.Length > 4 ? p[4] : 0, p.Length > 3 ? p[3] : 0, 0));
                }
                RenderCallbacks.RaiseBeginCameraRendering(cam);
                XrBeforeCamera(cam);
                DrainCommands();
                try
                {
                    var v = SetupView(cam, extra);
                    if (v != null && DebugPose != null && !posed && v.Target == null) { ApplyDebugPose(cam, v); posed = true; }
                    else if (v != null && v.Target == null && !screenSeen && (extra == null || extra.renderType == CameraRenderType.Base))
                    { ScreenWorldToCamera = cam.worldToCameraMatrix; ScreenProjection = cam.projectionMatrix; ScreenCameraPosition = cam.transform.position; ScreenCamera = cam; }
                    if (v != null && v.Target == null) screenSeen = true;
                    if (v != null)
                    {
                        if (AllocProfile.On) { AllocProfile.Add("render: camera setup", null, ap); ap = AllocProfile.Now(); }
                        SetupLighting(cam, extra);
                        SyncGlobals();
                        if (AllocProfile.On) { AllocProfile.Add("render: lighting, globals", null, ap); ap = AllocProfile.Now(); }
                        // instanced stereo draws both eyes from one instance list with each instance in it twice
                        instancesPerEye = v.Target == null && XrOn && XrInstancedStereo;
                        CollectDraws(cam, v);
                        instancesPerEye = false;
                        if (AllocProfile.On) { AllocProfile.Add("render: collect draws", null, ap); ap = AllocProfile.Now(); }
                        oneView.Clear(); oneView.Add(v);
                        int collected = Renderer.Draws.Count;
                        if (extra == null || extra.renderType == CameraRenderType.Base) BeginFeatures(cam); else featureCamera = null;
                        if (v.Target == null && XrOn) RenderXr(cam, v);
                        else if (v.Target == null && StereoOn) RenderStereo(cam, v);
                        else Renderer.Render(oneView, clearUnusedBackbuffer: false);
                        featureCamera = null;
                        if (AllocProfile.On) { AllocProfile.Add("render: scene renderer + features", null, ap); ap = AllocProfile.Now(); }
                        if ((gpu.FrameIndex % 300) == 60)
                            Log.Info($"render: camera '{cam.name}' at {v.Position} fwd {v.Forward} far {v.Far}: {collected} items (renderers {RenderWorld.Renderers.Count}, terrains {RenderWorld.Terrains.Count}, lights {RenderWorld.Lights.Count}), {Renderer.DrawCallsLastFrame} draws{(Renderer.StereoDrawsLastFrame > 0 ? $" ({Renderer.StereoDrawsLastFrame} for both eyes at once, {Renderer.PerEyeItemsLastFrame} items once per eye)" : "")}, {Renderer.ShadowDrawsLastFrame} shadow draws, sun {Renderer.Lighting.HasMainLight}, fog {Renderer.Lighting.FogOn} {Renderer.Lighting.FogStart}-{Renderer.Lighting.FogEnd}");
                        if (v.Target == null) backbuffer = true;
                        if (extra != null && extra.cameraStack.Count > 0) RenderStack(extra, v);
                    }
                }
                catch (Exception e) { Log.Exception(e, "render camera " + cam.name); Renderer.Draws.Clear(); }
                RenderCallbacks.RaiseEndCameraRendering(cam);
                if (movePose) cam.transform.SetPositionAndRotation(keptPos, keptRot);
            }
            RenderCallbacks.RaiseEndContextRendering(cameras);
            if (!backbuffer) { oneView.Clear(); Renderer.Render(oneView, clearUnusedBackbuffer: true); }
            if (AllocProfile.On) { AllocProfile.Add("render: cameras (rest)", null, ap); ap = AllocProfile.Now(); }
            try { RenderUI(); } catch (Exception e) { if (!uiFailed) { uiFailed = true; Log.Exception(e, "UI overlay"); } }
            if (AllocProfile.On) AllocProfile.Add("render: UI", null, ap);
            RenderWorld.EndFrame();
        }

        // ------------------------------------------------------------------ --camera x,y,z,yaw,pitch
        /// <summary>When set (from --camera), the first camera drawing to the screen renders from this pose instead
        /// (the game's own camera keeps its transform; only the view changes). A camera is made if the scene has none.</summary>
        public float[] DebugPose;
        static readonly bool poseViewOnly = Environment.GetEnvironmentVariable("KETTLE_POSE_VIEW_ONLY") == "1";   // debugging: the old view-matrix-only --camera
        /// <summary>--msaa N: 1 turns MSAA off, 4 forces it (0 = the URP asset decides).</summary>
        public int MsaaOverride;
        /// <summary>--min-pixels N: cull objects smaller than N pixels on screen (default: off, 3 with XR).</summary>
        public float MinPixelsOverride = -1;
        /// <summary>The first camera drawn to the screen this frame (after any --camera / editor pose): the editor's gizmos use it.</summary>
        public Matrix4x4 ScreenWorldToCamera = Matrix4x4.identity, ScreenProjection = Matrix4x4.identity;
        public Vector3 ScreenCameraPosition;
        public Camera ScreenCamera;
        bool screenSeen;
        public float DebugFar = 3000f;

        bool HasBaseCamera()
        {
            foreach (var c in cameras) if (c && c.isActiveAndEnabled && c.targetTexture == null) return true;
            return false;
        }

        void EnsureDebugCamera()
        {
            var go = new GameObject("Kettle Debug Camera");
            var c = go.AddComponent<Camera>();
            c.farClipPlane = DebugFar;
            go.AddComponent<UniversalAdditionalCameraData>();
            RenderWorld.SortedCameras(cameras);
        }

        void ApplyDebugPose(Camera cam, ViewSetup v)
        {
            var p = DebugPose;
            var pos = new Vector3(p[0], p[1], p[2]);
            var rot = Quaternion.Euler(p.Length > 4 ? p[4] : 0, p.Length > 3 ? p[3] : 0, 0);
            ScreenWorldToCamera = CameraMath.ViewMatrix(pos, rot);
            v.View = GpuResources.M(ScreenWorldToCamera);
            float far = Math.Max(cam.farClipPlane, DebugFar);
            v.Far = far;
            ScreenProjection = CameraMath.Projection(false, cam.fieldOfView, cam.orthographicSize, (float)v.Width / Math.Max(1, v.Height), cam.nearClipPlane, far);
            v.Projection = GpuResources.M(ScreenProjection);
            ScreenCameraPosition = pos; ScreenCamera = cam;
            v.Orthographic = false;
            v.Position = GpuResources.V3(pos);
            v.Forward = GpuResources.V3(rot * Vector3.forward);
        }

        // ------------------------------------------------------------------ cameras
        ViewSetup SetupView(Camera cam, UniversalAdditionalCameraData extra)
        {
            if (!views.TryGetValue(cam, out var v)) views[cam] = v = new ViewSetup { Tag = cam };
            var rt = cam.targetTexture;
            v.Target = rt != null ? Res.RenderTarget(rt) : null;
            if (rt != null && v.Target == null) return null;
            v.Width = v.Target?.Width ?? gpu.Width; v.Height = v.Target?.Height ?? gpu.Height;
            v.View = GpuResources.M(cam.worldToCameraMatrix);
            v.Projection = GpuResources.M(cam.projectionMatrix);
            var t = cam.transform;
            v.Position = GpuResources.V3(t.position);
            v.Forward = GpuResources.V3(t.forward);
            v.Near = cam.nearClipPlane; v.Far = cam.farClipPlane; v.FieldOfView = cam.fieldOfView; v.Orthographic = cam.orthographic;
            v.CullingMask = cam.cullingMask;
            v.Overlay = false;
            switch (cam.clearFlags)
            {
                case CameraClearFlags.Skybox:
                    var sky = RenderSettings.skybox;
                    v.Skybox = sky ? Res.Material(sky) : null;
                    v.Clear = v.Skybox != null ? ClearMode.Skybox : ClearMode.Color;
                    break;
                case CameraClearFlags.Depth: v.Clear = ClearMode.DepthOnly; break;
                case CameraClearFlags.Nothing: v.Clear = ClearMode.Nothing; break;
                default: v.Clear = ClearMode.Color; break;
            }
            v.ClearColor = GpuResources.Lin(cam.backgroundColor);
            v.PostProcessing = extra != null && extra.renderPostProcessing;
            if (v.PostProcessing) { Kettle.Compat.VolumeStack.Evaluate(cam, ref post); v.Post = ToPost(post); }
            return v;
        }

        static N.Vector3 C3(Color c) { var l = c.linear; return new N.Vector3(l.r, l.g, l.b); }
        static N.Vector3 G3(Color c) => new N.Vector3(c.r, c.g, c.b);
        static readonly float[] satCurve = new float[16];

        static PostSettings ToPost(in PostResult r)
        {
            var p = PostSettings.Default;
            p.BloomOn = r.BloomOn; p.BloomThreshold = r.BloomThreshold; p.BloomIntensity = r.BloomIntensity; p.BloomScatter = r.BloomScatter; p.BloomTint = C3(r.BloomTint);
            p.TonemapNeutral = r.TonemapNeutral; p.TonemapAces = r.TonemapAces;
            p.PostExposure = r.PostExposure; p.Contrast = r.Contrast; p.Saturation = r.Saturation; p.HueShift = r.HueShift; p.ColorFilter = C3(r.ColorFilter);
            p.Vibrance = r.Vibrance;
            if (r.SatVsSat != null)
            {
                for (int k = 0; k < 16; k++) satCurve[k] = r.SatVsSat.Evaluate(k / 15f);
                p.SatCurve = satCurve;
            }
            if (r.WhiteBalanceOn) { p.WhiteBalanceTemp = r.WhiteBalanceTemp; p.WhiteBalanceTint = r.WhiteBalanceTint; }
            // split toning blends in gamma space: its colours go in as authored (URP hands them over unconverted)
            p.SplitToningOn = r.SplitToningOn; p.SplitShadows = G3(r.SplitShadows); p.SplitHighlights = G3(r.SplitHighlights); p.SplitBalance = r.SplitBalance;
            p.VignetteOn = r.VignetteOn; p.VignetteIntensity = r.VignetteIntensity; p.VignetteSmoothness = r.VignetteSmoothness;
            p.VignetteColor = C3(r.VignetteColor); p.VignetteCenter = new N.Vector2(r.VignetteCenter.x, r.VignetteCenter.y);
            p.DofOn = r.DofOn && r.DofGaussian; p.DofStart = r.DofGaussianStart; p.DofEnd = r.DofGaussianEnd; p.DofMaxRadius = r.DofGaussianMaxRadius;
            return p;
        }

        // ------------------------------------------------------------------ lighting
        void SetupLighting(Camera cam, UniversalAdditionalCameraData extra)
        {
            var L = Renderer.Lighting;
            L.AdditionalLights.Clear();
            Light sun = RenderSettings.sun;
            if (sun != null && (!sun.isActiveAndEnabled || sun.type != LightType.Directional)) sun = null;
            var lights = RenderWorld.Lights;
            for (int i = 0; i < lights.Count; i++)
            {
                var l = lights[i];
                if (!l || !l.isActiveAndEnabled || l.intensity <= 0) continue;
                if (l.type == LightType.Directional)
                {
                    if (sun == null || (sun != RenderSettings.sun && l.intensity > sun.intensity)) sun = l;
                    continue;
                }
                if (l.type != LightType.Point && l.type != LightType.Spot) continue;
                var lt = l.transform;
                var c = l.color.linear * l.intensity;
                L.AdditionalLights.Add(new PunctualLight
                {
                    Position = GpuResources.V3(lt.position), Forward = GpuResources.V3(lt.forward),
                    Color = new N.Vector4(c.r, c.g, c.b, 1), Range = l.range, Spot = l.type == LightType.Spot,
                    SpotAngle = l.spotAngle, InnerSpotAngle = l.innerSpotAngle,
                });
            }
            L.HasMainLight = sun != null;
            if (sun != null)
            {
                L.MainLightDirection = N.Vector3.Normalize(GpuResources.V3(sun.transform.forward));
                var c = sun.color.linear * sun.intensity;
                L.MainLightColor = new N.Vector4(c.r, c.g, c.b, 1);
                L.MainLightShadows = sun.shadows != LightShadows.None && (extra == null || extra.renderShadows);
                L.ShadowStrength = sun.shadowStrength;
            }
            var urp = UniversalRenderPipeline.asset;
            if (urp != null)
            {
                ShadowDistance = urp.shadowDistance; ShadowCascades = Math.Clamp(urp.shadowCascadeCount, 1, 4); ShadowResolution = urp.mainLightShadowmapResolution;
                CascadeSplits = new N.Vector3(urp.cascade4Split.x, urp.cascade4Split.y, urp.cascade4Split.z);
                ShadowDepthBias = urp.shadowDepthBias; ShadowNormalBias = urp.shadowNormalBias; SoftShadows = urp.supportsSoftShadows;
            }
            // MSAA: the asset's sample count (Bards asks for 4) for cameras that allow it; --msaa 1|4 overrides
            int samples = MsaaOverride > 0 ? MsaaOverride : urp != null && cam.allowMSAA ? urp.msaaSampleCount : 1;
            Renderer.Msaa = samples >= 4 ? 4 : 1;
            Renderer.MinPixels = MinPixelsOverride >= 0 ? MinPixelsOverride : gpu.Xr != null ? 3f : 0f;   // XR preset
            L.ShadowDistance = ShadowDistance; L.ShadowCascades = ShadowCascades; L.ShadowResolution = ShadowResolution;
            L.CascadeSplits = CascadeSplits; L.ShadowBias = ShadowDepthBias; L.ShadowNormalBias = ShadowNormalBias;

            L.FogOn = RenderSettings.fog;
            L.FogMode = (int)RenderSettings.fogMode;
            L.FogColor = GpuResources.Lin(RenderSettings.fogColor);
            L.FogDensity = RenderSettings.fogDensity; L.FogStart = RenderSettings.fogStartDistance; L.FogEnd = RenderSettings.fogEndDistance;
            if (RenderSettings.ambientMode == AmbientMode.Flat)
                L.AmbientSky = L.AmbientEquator = L.AmbientGround = GpuResources.Lin(RenderSettings.ambientLight);
            else
            {
                L.AmbientSky = GpuResources.Lin(RenderSettings.ambientSkyColor);
                L.AmbientEquator = GpuResources.Lin(RenderSettings.ambientEquatorColor);
                L.AmbientGround = GpuResources.Lin(RenderSettings.ambientGroundColor);
            }
            L.AmbientIntensity = RenderSettings.ambientIntensity;
        }

        // Global properties and keywords: Shader.SetGlobal* + the keywords URP would set for this frame's lighting.
        void SyncGlobals()
        {
            var L = Renderer.Lighting;
            wantedKeywords.Clear();
            foreach (var k in GlobalShaderState.Keywords) wantedKeywords.Add(k);
            if (L.HasMainLight && L.MainLightShadows)
            {
                wantedKeywords.Add(L.ShadowCascades > 1 ? "_MAIN_LIGHT_SHADOWS_CASCADE" : "_MAIN_LIGHT_SHADOWS");
                if (SoftShadows) wantedKeywords.Add("_SHADOWS_SOFT");
            }
            wantedKeywords.Add("_ADDITIONAL_LIGHTS");
            if (L.FogOn) wantedKeywords.Add(L.FogMode == 1 ? "FOG_LINEAR" : L.FogMode == 2 ? "FOG_EXP" : "FOG_EXP2");
            if (!wantedKeywords.SetEquals(Renderer.GlobalKeywords))
            {
                Renderer.GlobalKeywords.Clear();
                foreach (var k in wantedKeywords) Renderer.GlobalKeywords.Add(k);
                Renderer.GlobalKeywordsChanged();
            }
            int gv = GlobalShaderState.Properties.version;
            if (gv != globalsVersion) { globalsVersion = gv; Res.Convert(GlobalShaderState.Properties, Renderer.Globals); }
        }

        // ------------------------------------------------------------------ draws
        void CollectDraws(Camera cam, ViewSetup v)
        {
            var draws = Renderer.Draws;
            int mask = cam.cullingMask;
            var camPos = new Vector3(v.Position.X, v.Position.Y, v.Position.Z);   // the view's pose (--camera may differ from the transform)
            var camFwd = new Vector3(v.Forward.X, v.Forward.Y, v.Forward.Z);
            N.Matrix4x4.Invert(v.View, out var camToWorld);
            var camUp = new Vector3(camToWorld.M21, camToWorld.M22, camToWorld.M23);
            float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);

            // LOD groups: renderers of levels not selected for this camera are skipped
            lodHidden.Clear();
            var groups = RenderWorld.LODGroups;
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (!g || !g.enabled || !g.gameObject.activeInHierarchy) continue;
                int sel = g.SelectLOD(camPos, cam.fieldOfView, cam.orthographic ? cam.orthographicSize : 0f);
                foreach (var kv in g.RendererLevels) if (kv.Value != sel) lodHidden.Add(kv.Key);
            }

            var list = RenderWorld.Renderers;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (!r || r.forceRenderingOff) continue;
                var go = r.gameObject;
                if (((1 << go.layer) & mask) == 0) continue;
                if (lodHidden.Count > 0 && lodHidden.Contains(r)) continue;
                try { AddRenderer(r, draws, camPos, camFwd, camUp, tanHalf); }
                catch (Exception e) { LogOnce(r, e); }
            }

            var terrains = RenderWorld.Terrains;
            for (int i = 0; i < terrains.Count; i++)
            {
                var t = terrains[i];
                if (!t || !t.isActiveAndEnabled || !t.drawHeightmap || t.terrainData == null) continue;
                if (((1 << t.gameObject.layer) & mask) == 0) continue;
                AddTerrain(t, draws, v);
            }

            AddImmediate(cam, draws);
            AddWorldUI(cam, draws);
        }

        bool uiFailed;
        readonly HashSet<int> loggedRenderers = new HashSet<int>();
        void LogOnce(UnityEngine.Renderer r, Exception e) { if (loggedRenderers.Add(r.GetInstanceID())) Log.Exception(e, "renderer " + r.name); }

        void AddRenderer(UnityEngine.Renderer r, List<DrawItem> draws, Vector3 camPos, Vector3 camFwd, Vector3 camUp, float tanHalf)
        {
            Mesh mesh; Matrix4x4 world; bool worldSpace = false;
            switch (r)
            {
                case MeshRenderer mr: mesh = mr.Mesh; break;
                case SkinnedMeshRenderer smr: mesh = smr.GetSkinnedMesh(); break;
                case SpriteRenderer sr:
                    mesh = OwnedMesh(r);
                    sr.BuildMesh(mesh);
                    break;
                case LineRenderer lr:
                    if (wheelSink && TryWheelLine(lr)) return;   // U6: drawn through Kettle.UI (WheelLines.cs)
                    mesh = OwnedMesh(r); lr.BuildMesh(mesh, camPos, camFwd); worldSpace = true; break;
                case TrailRenderer tr: mesh = OwnedMesh(r); tr.BuildMesh(mesh, camPos, camFwd); worldSpace = true; break;
                case ParticleSystemRenderer pr: mesh = OwnedMesh(r); pr.BuildMesh(mesh, camPos, camFwd, camUp, tanHalf); worldSpace = true; break;
                default: return;
            }
            if (mesh == null || mesh.vertexCount == 0) return;
            world = worldSpace ? Matrix4x4.identity : r.transform.localToWorldMatrix;
            var gm = Res.Mesh(mesh);
            if (gm == null || gm.SubMeshes.Length == 0) return;
            var b = worldSpace ? mesh.bounds : r.bounds;
            var mode = r.shadowCastingMode;
            var item = new DrawItem
            {
                Mesh = gm, World = GpuResources.M(world),
                BoundsMin = GpuResources.V3(b.min), BoundsMax = GpuResources.V3(b.max),
                CastShadows = mode != ShadowCastingMode.Off, ShadowsOnly = mode == ShadowCastingMode.ShadowsOnly,
                ReceiveShadows = r.receiveShadows, Layer = r.gameObject.layer, RenderingLayerMask = r.renderingLayerMask,
                SortingOrder = r.sortingOrder, LodFade = 1,
            };
            item.WorldInverse = worldSpace ? N.Matrix4x4.Identity : GpuResources.M(r.transform.worldToLocalMatrix);
            int mats = r.SharedMaterialCount, subs = gm.SubMeshes.Length;
            for (int m = 0; m < mats; m++)
            {
                var mat = r.GetSharedMaterial(m);
                if (!mat) continue;
                var md = Res.Material(mat);
                if (md?.Shader == null) continue;
                item.Material = md;
                item.SubMesh = Math.Min(m, subs - 1);
                item.Block = Res.Block(r.PropertyBlockFor(m));
                if (r is SpriteRenderer sr2 && sr2.sprite != null) item.Block = SpriteBlock(sr2, item.Block);
                draws.Add(item);
            }
        }

        // Meshes the bridge builds for sprite/line/trail/particle renderers (one per renderer, rebuilt in place).
        readonly Dictionary<UnityEngine.Renderer, Mesh> owned = new Dictionary<UnityEngine.Renderer, Mesh>();
        Mesh OwnedMesh(UnityEngine.Renderer r)
        {
            if (!owned.TryGetValue(r, out var m) || m == null) owned[r] = m = new Mesh { name = r.name + " (Kettle)", hideFlags = HideFlags.HideAndDontSave };
            return m;
        }

        readonly Dictionary<SpriteRenderer, Kettle.Render.PropertySheet> spriteBlocks = new Dictionary<SpriteRenderer, Kettle.Render.PropertySheet>();
        static readonly int MainTexId = PropertyIds.Get("_MainTex");
        /// <summary>The sprite's texture as _MainTex on top of the renderer's own block (Unity binds it the same way).</summary>
        Kettle.Render.PropertySheet SpriteBlock(SpriteRenderer sr, Kettle.Render.PropertySheet baseBlock)
        {
            if (!spriteBlocks.TryGetValue(sr, out var s)) spriteBlocks[sr] = s = new Kettle.Render.PropertySheet();
            s.Vectors.Clear(); s.Textures.Clear();
            if (baseBlock != null)
            {
                foreach (var kv in baseBlock.Vectors) s.Vectors[kv.Key] = kv.Value;
                foreach (var kv in baseBlock.Textures) s.Textures[kv.Key] = kv.Value;
            }
            var tex = Res.Texture(sr.sprite.texture);
            if (tex != null) s.Textures[MainTexId] = tex;
            s.Version++;
            return s;
        }

        // ------------------------------------------------------------------ terrain
        sealed class TerrainState
        {
            public TerrainMesher Mesher; public TerrainData Data; public int Version = int.MinValue;
            public Kettle.Render.PropertySheet Block = new Kettle.Render.PropertySheet(); public int BlockKey = int.MinValue;
            public ushort[] HeightTexels; public int HeightTexVersion = int.MinValue;
        }

        static readonly int[] SplatIds = { PropertyIds.Get("_Splat0"), PropertyIds.Get("_Splat1"), PropertyIds.Get("_Splat2"), PropertyIds.Get("_Splat3") };
        static readonly int[] SplatSTIds = { PropertyIds.Get("_Splat0_ST"), PropertyIds.Get("_Splat1_ST"), PropertyIds.Get("_Splat2_ST"), PropertyIds.Get("_Splat3_ST") };
        static readonly int[] NormalIds = { PropertyIds.Get("_Normal0"), PropertyIds.Get("_Normal1"), PropertyIds.Get("_Normal2"), PropertyIds.Get("_Normal3") };
        static readonly int ControlTexelId = PropertyIds.Get("_Control_TexelSize");
        static readonly int ControlId = PropertyIds.Get("_Control");
        static readonly int LayerCountId = PropertyIds.Get("_KettleTerrainLayers");
        static bool addPassWarned;

        /// <summary>What Unity's terrain binds per terrain: the layers' textures and tiling (_SplatN, _SplatN_ST, _NormalN)
        /// and the control map's texel size, then the terrain's own splat property block on top.</summary>
        Kettle.Render.PropertySheet TerrainBlock(Terrain t, TerrainState st)
        {
            var data = t.terrainData;
            var extra = Res.Block(t.SplatPropertyBlock);
            int key = data.version * 31 + t.version + (extra?.Version ?? 0) * 7;
            if (key == st.BlockKey) return st.Block;
            st.BlockKey = key;
            var b = st.Block;
            b.Clear();
            var layers = data.terrainLayers;
            var size = data.size;
            for (int i = 0; i < layers.Length && i < 4; i++)
            {
                var l = layers[i];
                if (l == null) continue;
                var tex = Res.Texture(l.diffuseTexture);
                if (tex != null) b.Textures[SplatIds[i]] = tex;
                var nrm = Res.Texture(l.normalMapTexture);
                if (nrm != null) b.Textures[NormalIds[i]] = nrm;
                var ts = l.tileSize; float tx = ts.x != 0 ? ts.x : 1, tz = ts.y != 0 ? ts.y : 1;
                b.Vectors[SplatSTIds[i]] = new N.Vector4(size.x / tx, size.z / tz, l.tileOffset.x / tx, l.tileOffset.y / tz);
            }
            var control = data.GetAlphamapTexture(0);
            var ctrl = control != null ? Res.Texture(control) : null;
            if (ctrl != null)
            {
                b.Textures[ControlId] = ctrl;
                float ar = data.alphamapResolution;
                b.Vectors[ControlTexelId] = new N.Vector4(1f / ar, 1f / ar, ar, ar);
            }
            else b.Vectors[ControlTexelId] = new N.Vector4(1, 1, 1, 1);
            b.Vectors[LayerCountId] = new N.Vector4(Math.Min(layers.Length, 4), 0, 0, 0);
            if (layers.Length > 4 && !addPassWarned) { addPassWarned = true; Log.NotYet($"terrain add pass: '{t.name}' has {layers.Length} layers, only the first 4 are drawn"); }
            if (extra != null)
            {
                foreach (var kv in extra.Vectors) b.Vectors[kv.Key] = kv.Value;
                foreach (var kv in extra.Textures) b.Textures[kv.Key] = kv.Value;
            }
            b.Version++;
            return b;
        }

        void SyncTerrains()
        {
            var terrains = RenderWorld.Terrains;
            for (int i = 0; i < terrains.Count; i++)
            {
                var t = terrains[i];
                var data = t ? t.terrainData : null;
                if (data == null) continue;
                var st = t.RendererData as TerrainState;
                if (st == null) t.RendererData = st = new TerrainState { Mesher = new TerrainMesher(gpu) };
                var m = st.Mesher;
                int res = data.heightmapResolution;
                bool whole = st.Data != data || m.Resolution != res || m.Heights == null;
                if (!whole && st.Version == data.version) continue;
                var size = data.size;
                var h = data.Heights;
                if (whole)
                {
                    st.Data = data;
                    m.Resolution = res; m.Size = new N.Vector3(size.x, size.y, size.z);
                    m.Heights = new float[res * res];
                    for (int k = 0; k < m.Heights.Length; k++) m.Heights[k] = h[k] * size.y;
                    CopyHoles(data, m);
                    m.Version++;
                }
                else
                {
                    var d = data.DirtyRegion;
                    if (d.width > 0 && d.height > 0)
                    {
                        for (int z = d.yMin; z < d.yMax; z++)
                            for (int x = d.xMin; x < d.xMax; x++) { int k = z * res + x; if ((uint)k < (uint)m.Heights.Length) m.Heights[k] = h[k] * size.y; }
                        m.MarkDirty(d.xMin, d.yMin, d.xMax - 1, d.yMax - 1);
                        TerrainHeightsChanged?.Invoke(data, d);
                    }
                    else { CopyHoles(data, m); m.Version++; }
                }
                data.DirtyRegion = default;
                st.Version = data.version;
            }
            for (int i = 0; i < terrains.Count; i++) SyncHeightmapTexture(terrains[i]);
        }

        /// <summary>TerrainData.heightmapTexture (R16, height × 0.5 like Unity's packing) for shaders that read the heightmap
        /// themselves (Bards/Flat Terrain's smooth normal, the grass). Re-uploaded whole when the heights change.</summary>
        void SyncHeightmapTexture(Terrain t)
        {
            var data = t ? t.terrainData : null;
            if (data == null || !(t.RendererData is TerrainState st) || st.HeightTexVersion == data.version) return;
            var rt = data.heightmapTexture;
            var tex = Res.RenderTarget(rt);
            if (tex == null) return;
            int res = data.heightmapResolution, n = res * res;
            var h = data.Heights;
            if (h == null || h.Length < n || tex.Width != res || tex.Format != SDL.SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16_UNORM) return;
            if (st.HeightTexels == null || st.HeightTexels.Length != n) st.HeightTexels = new ushort[n];
            var px = st.HeightTexels;
            for (int k = 0; k < n; k++) px[k] = (ushort)Math.Clamp((int)(h[k] * 0.5f * 65535f + 0.5f), 0, 65535);
            Renderer.Uploads.UploadTexture(tex, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<ushort>(px)));
            st.HeightTexVersion = data.version;
        }

        /// <summary>Raised with each consumed TerrainData.DirtyRegion (the physics terrain listens).</summary>
        public static Action<TerrainData, RectInt> TerrainHeightsChanged;

        static void CopyHoles(TerrainData data, TerrainMesher m)
        {
            var holes = data.HoleSurface;
            if (holes.IsEmpty) { m.Holes = null; return; }
            int q = m.Resolution - 1;
            if (m.Holes == null || m.Holes.Length != q * q) m.Holes = new byte[q * q];
            bool any = false;
            for (int k = 0; k < m.Holes.Length && k < holes.Length; k++) { m.Holes[k] = holes[k] ? (byte)1 : (byte)0; any |= !holes[k]; }
            if (!any) m.Holes = null;
        }

        static Material defaultTerrainMaterial;   // for terrains without a material: Kettle's terrain shader (layers, or grass and rock)
        static Material DefaultTerrainMaterial()
        {
            var shader = Shader.Find("Universal Render Pipeline/Terrain/Lit");
            if (shader != null) return new Material(shader) { name = "Default-Terrain" };
            return Kettle.Compat.Importers.BuiltinResources.Get(10303, typeof(Material)) as Material;
        }

        void AddTerrain(Terrain t, List<DrawItem> draws, ViewSetup v)
        {
            var st = t.RendererData as TerrainState;
            if (st?.Mesher?.Heights == null) return;
            var mat = t.materialTemplate;
            if (!mat) mat = defaultTerrainMaterial ??= DefaultTerrainMaterial();
            var md = mat ? Res.Material(mat) : null;
            if (md?.Shader == null) return;
            var mode = t.shadowCastingMode;
            var template = new DrawItem
            {
                Material = md, Block = TerrainBlock(t, st),
                CastShadows = mode != ShadowCastingMode.Off, ReceiveShadows = true, Layer = t.gameObject.layer,
                RenderingLayerMask = t.renderingLayerMask, LodFade = 1,
            };
            var p = t.GetPosition();
            st.Mesher.AddDraws(draws, template, N.Matrix4x4.CreateTranslation(p.x, p.y, p.z), v.Position);
        }

        // ------------------------------------------------------------------ Graphics.RenderMesh* / DrawMesh*
        GpuBuffer instanceBuffer;
        static readonly string skipMat = Environment.GetEnvironmentVariable("KETTLE_SKIP_MATERIAL");   // debugging: drop immediate draws by material name
        static readonly bool noInstancing = Environment.GetEnvironmentVariable("KETTLE_NO_INSTANCING") == "1";   // debugging: one draw per instance
        int instanceUsed;
        long instanceFrame = -1;
        bool instancesPerEye;   // this camera's instanced draws upload every instance twice (instanced stereo)

        void AddImmediate(Camera cam, List<DrawItem> draws)
        {
            var list = RenderWorld.Draws;
            if (instanceFrame != gpu.FrameIndex) { instanceFrame = gpu.FrameIndex; instanceUsed = 0; }
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                if (d.Camera != null && d.Camera != cam) continue;
                if (((1 << d.Layer) & cam.cullingMask) == 0) continue;
                if (skipMat != null && d.Material != null && d.Material.name.Contains(skipMat, StringComparison.OrdinalIgnoreCase)) continue;
                var gm = Res.Mesh(d.Mesh);
                var md = Res.Material(d.Material);
                if (gm == null || md?.Shader == null || gm.SubMeshes.Length == 0) continue;
                var item = new DrawItem
                {
                    Mesh = gm, SubMesh = Math.Clamp(d.SubMesh, 0, gm.SubMeshes.Length - 1), Material = md, Block = Res.Block(d.Properties),
                    CastShadows = d.ShadowCasting != ShadowCastingMode.Off, ShadowsOnly = d.ShadowCasting == ShadowCastingMode.ShadowsOnly,
                    ReceiveShadows = d.ReceiveShadows, Layer = d.Layer, RenderingLayerMask = d.RenderingLayerMask, LodFade = 1,
                };
                var mats = RenderWorld.DrawMatrices;
                if (d.Count > 1 && !noInstancing && SupportsInstancing(md.Shader))
                {
                    int bytes = d.Count * 64 * (instancesPerEye ? 2 : 1);
                    EnsureInstanceBuffer(instanceUsed + bytes);
                    var span = new ReadOnlySpan<Matrix4x4>(mats, d.MatrixStart, d.Count);
                    if (instancesPerEye) Renderer.Uploads.UploadTwice(instanceBuffer, span, instanceUsed);
                    else Renderer.Uploads.Upload(instanceBuffer, System.Runtime.InteropServices.MemoryMarshal.AsBytes(span), instanceUsed);
                    item.InstanceBuffer = instanceBuffer; item.InstanceOffset = instanceUsed; item.InstanceCount = d.Count; item.InstancesPerEye = instancesPerEye;
                    instanceUsed += bytes;
                    item.World = N.Matrix4x4.Identity; item.WorldInverse = N.Matrix4x4.Identity;
                    Bounds wb = d.HasBounds ? d.WorldBounds : InstancesBounds(d.Mesh.bounds, mats, d.MatrixStart, d.Count);
                    item.BoundsMin = GpuResources.V3(wb.min); item.BoundsMax = GpuResources.V3(wb.max);
                    draws.Add(item);
                    continue;
                }
                for (int k = 0; k < d.Count; k++)
                {
                    ref var m = ref mats[d.MatrixStart + k];
                    item.World = GpuResources.M(m);
                    item.WorldInverse = GpuResources.M(m.inverse);
                    var wb = UnityEngine.Renderer.TransformBounds(d.Mesh.bounds, m);
                    item.BoundsMin = GpuResources.V3(wb.min); item.BoundsMax = GpuResources.V3(wb.max);
                    draws.Add(item);
                }
            }
        }

        static Bounds InstancesBounds(Bounds local, Matrix4x4[] mats, int start, int count)
        {
            var b = UnityEngine.Renderer.TransformBounds(local, mats[start]);
            for (int k = 1; k < count; k++) b.Encapsulate(UnityEngine.Renderer.TransformBounds(local, mats[start + k]));
            return b;
        }

        void EnsureInstanceBuffer(int bytes)
        {
            if (retiredInstanceBuffer != null && retiredInstanceFrame != gpu.FrameIndex) { retiredInstanceBuffer.Dispose(); retiredInstanceBuffer = null; }
            if (instanceBuffer != null && instanceBuffer.Size >= bytes) return;
            // Growing mid-frame: this frame's earlier draws (and their queued uploads) still point at the old buffer, so it
            // lives until the next frame. Sized generously so that is rare.
            int size = Math.Max(bytes * 2, 4 << 20);
            if (instanceBuffer != null)
            {
                retiredInstanceBuffer?.Dispose();
                retiredInstanceBuffer = instanceBuffer; retiredInstanceFrame = gpu.FrameIndex;
            }
            instanceBuffer = new GpuBuffer(gpu, SDL.SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, size);
            instanceUsed = 0;
        }
        GpuBuffer retiredInstanceBuffer;
        long retiredInstanceFrame;

        readonly Dictionary<ShaderAsset, bool> instancing = new Dictionary<ShaderAsset, bool>();
        bool SupportsInstancing(ShaderAsset s)
        {
            if (instancing.TryGetValue(s, out var yes)) return yes;
            yes = false;
            foreach (var sub in s.SubShaders)
                foreach (var p in sub.Passes)
                    foreach (var g in p.KeywordGroups) if (g.Keywords.Contains("INSTANCING_ON")) yes = true;
            instancing[s] = yes;
            return yes;
        }

        // ------------------------------------------------------------------ Graphics.Blit & co
    }
}
