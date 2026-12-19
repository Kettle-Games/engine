# Bards: the Unity APIs its scripts use

404 scripts (94,360 lines) read; 45 editor scripts left aside. Of the 1,197 Unity names they use, Kettle has 825 under the same name (69%), covering 88% of the 33,083 uses.

Read from the syntax alone (no Unity assemblies): a name counts as Unity's (or a package's) when the scripts don't declare it and .NET doesn't have it; members read off a value are matched by name. ✓ = Kettle has the name (types: or .NET's, where Kettle's API uses System.Numerics); a name after it is Kettle's counterpart.

## Namespaces

| using | Files |
|---|---|
| `UnityEngine` | 350 |
| `System.Collections.Generic` | 207 |
| `System` | 136 |
| `Unity.Netcode` | 41 |
| `UnityEngine.UI` | 34 |
| `UnityEngine.InputSystem` | 30 |
| `TMPro` | 29 |
| `Unity.Collections` | 21 |
| `System.Globalization` | 20 |
| `System.Text` | 16 |
| `UnityEngine.Rendering` | 15 |
| `System.IO` | 6 |
| `UnityEngine.Rendering.Universal` | 6 |
| `UnityEngine.SceneManagement` | 6 |
| `Newtonsoft.Json` | 4 |
| `Newtonsoft.Json.Linq` | 4 |
| `UnityEngine.EventSystems` | 4 |
| `MeltySynth` | 3 |
| `System.Threading.Tasks` | 3 |
| `System.Collections` | 2 |
| `System.Linq` | 2 |
| `UnityEngine.InputSystem.Controls` | 2 |
| `UnityEngine.InputSystem.UI` | 2 |
| `Kettle` | 1 |
| `Newtonsoft.Json.Converters` | 1 |
| `System.Collections.Concurrent` | 1 |
| `System.IO.Compression` | 1 |
| `System.Runtime.InteropServices` | 1 |
| `Unity.Netcode.Components` | 1 |
| `Unity.Profiling` | 1 |
| `Unity.Services.Authentication` | 1 |
| `Unity.Services.Core` | 1 |
| `Unity.Services.Multiplayer` | 1 |
| `UnityEngine.Experimental.Rendering` | 1 |
| `UnityEngine.InputSystem.LowLevel` | 1 |
| `UnityEngine.Rendering.RenderGraphModule` | 1 |
| `UnityEngine.Serialization` | 1 |

## Base classes

| Name | Uses | Kettle |
|---|---|---|
| `MonoBehaviour` | 165 | ✓ `Behaviour` |
| `NetworkBehaviour` | 31 | ✓ |
| `ScriptableObject` | 27 | ✓ |
| `IComparer<>` | 3 |  |

6 more used fewer than 3 times.

## Messages (methods Unity calls)

| Name | Uses | Kettle |
|---|---|---|
| `OnEnable` | 117 | ✓ |
| `OnDisable` | 115 | ✓ |
| `Awake` | 100 | ✓ |
| `Update` | 78 | ✓ |
| `OnValidate` | 75 | ✓ |
| `LateUpdate` | 53 | ✓ |
| `Start` | 33 | ✓ |
| `OnNetworkSpawn` | 30 |  |
| `OnNetworkDespawn` | 29 |  |
| `OnDestroy` | 27 | ✓ |
| `OnDrawGizmosSelected` | 13 |  |
| `OnDrawGizmos` | 6 |  |
| `FixedUpdate` | 4 | ✓ |
| `OnAudioFilterRead` | 3 |  |

5 more used fewer than 3 times.

## Types

| Name | Uses | Kettle |
|---|---|---|
| `Vector3` | 5457 | ✓ (System.Numerics) |
| `Mathf` | 3724 | ✓ |
| `Vector2` | 1842 | ✓ (System.Numerics) |
| `Quaternion` | 668 | ✓ (System.Numerics) |
| `Transform` | 384 | ✓ |
| `Time` | 316 | ✓ |
| `Shader` | 256 | ✓ |
| `GameObject` | 243 | ✓ `Entity` |
| `RectTransform` | 206 | ✓ |
| `Vector4` | 188 | ✓ (System.Numerics) |
| `GUILayout` | 182 |  |
| `MonoBehaviour` | 165 | ✓ `Behaviour` |
| `Application` | 147 | ✓ |
| `ProfilerMarker` | 104 | ✓ |
| `TextMeshProUGUI` | 100 | ✓ |
| `HideFlags` | 99 | ✓ |
| `Mesh` | 98 | ✓ |
| `RaycastHit` | 86 | ✓ |
| `Matrix4x4` | 72 | ✓ (System.Numerics) |
| `TextAlignmentOptions` | 68 | ✓ |
| `Gizmos` | 67 | ✓ |
| `PlayerPrefs` | 67 | ✓ |
| `Sprite` | 67 | ✓ |
| `NetworkVariable<>` | 64 | ✓ |
| `InputAction` | 61 | ✓ |
| `GUI` | 59 |  |
| `FontStyles` | 58 | ✓ |
| `Physics` | 58 | ✓ |
| `CanvasScaler` | 52 | ✓ |
| `Collider` | 52 | ✓ |
| `Texture2D` | 50 | ✓ |
| `Canvas` | 48 | ✓ |
| `FixedString128Bytes` | 45 | ✓ |
| `Renderer` | 45 | ✓ |
| `CanvasGroup` | 42 | ✓ |
| `Camera` | 41 | ✓ |
| `Bounds` | 40 | ✓ |
| `MaterialPropertyBlock` | 39 | ✓ |
| `InputActionType` | 36 | ✓ |
| `ScriptableObject` | 36 | ✓ |
| `NetworkBehaviour` | 35 | ✓ |
| `NetworkVariableReadPermission` | 35 | ✓ |
| `NetworkVariableWritePermission` | 35 | ✓ |
| `Random` | 35 |  |
| `Color32` | 34 | ✓ |
| `Terrain` | 34 | ✓ |
| `AudioClip` | 33 | ✓ |
| `QueryTriggerInteraction` | 33 | ✓ |
| `LineRenderer` | 32 | ✓ |
| `TextWrappingModes` | 29 | ✓ |
| `AudioSource` | 28 | ✓ |
| `FixedString512Bytes` | 27 | ✓ |
| `AudioSettings` | 26 | ✓ |
| `InputActionReference` | 26 | ✓ |
| `MeshFilter` | 24 | ✓ |
| `Navigation` | 24 | ✓ |
| `Keyframe` | 23 | ✓ |
| `RenderMode` | 23 | ✓ |
| `Rigidbody` | 23 | ✓ |
| `FixedString4096Bytes` | 22 | ✓ |
| `MeshRenderer` | 22 | ✓ |
| `Object` | 22 | ✓ |
| `NetworkManager` | 20 |  |
| `TextureWrapMode` | 19 | ✓ |
| `TextMeshPro` | 18 | ✓ |
| `Vector2Int` | 18 | ✓ |
| `Resources` | 17 | ✓ |
| `RenderPipelineManager` | 16 |  |
| `RenderSettings` | 16 | ✓ |
| `Selectable` | 16 | ✓ |
| `TextureFormat` | 16 | ✓ |
| `FixedString64Bytes` | 15 | ✓ |
| `ParticleSystem` | 15 | ✓ |
| `GradientAlphaKey` | 13 | ✓ |
| `SceneManager` | 13 | ✓ |
| `Component` | 12 | ✓ `Behaviour` |
| `EventSystem` | 12 | ✓ |
| `InputGlyphs` | 12 |  |
| `Light` | 12 | ✓ |
| `TextOverflowModes` | 12 | ✓ |
| `CameraType` | 11 | ✓ |
| `FilterMode` | 11 | ✓ |
| `InputFamily` | 11 |  |
| `ContentSizeFitter` | 10 | ✓ |
| `RawImage` | 10 | ✓ |
| `ShadowCastingMode` | 10 | ✓ |
| `TMP_Settings` | 10 | ✓ |
| `FixedString32Bytes` | 9 | ✓ |
| `GradientColorKey` | 9 | ✓ |
| `HorizontalLayoutGroup` | 9 | ✓ |
| `ScriptableRenderContext` | 9 |  |
| `SpriteRenderer` | 9 |  |
| `Texture` | 9 | ✓ |
| `LayerMask` | 8 | ✓ |
| `ParticleSystemRenderer` | 8 | ✓ |
| `ParticleSystemSimulationSpace` | 8 | ✓ |
| `RenderTexture` | 8 |  |
| `SoundFont` | 8 |  |
| `TextAnchor` | 8 | ✓ |
| `TextureCurve` | 8 |  |
| `GUIContent` | 7 |  |
| `GUIStyle` | 7 |  |
| `GeometryUtility` | 7 | ✓ |
| `Graphic` | 7 | ✓ |
| `InputSystem` | 7 | ✓ |
| `LayoutElement` | 7 | ✓ |
| `RuntimeInitializeLoadType` | 7 | ✓ |
| `AnimationCurve` | 6 | ✓ |
| `CombineInstance` | 6 | ✓ |
| `Event` | 6 |  |
| `GUIUtility` | 6 | ✓ |
| `Graphics` | 6 |  |
| `InputDevice` | 6 | ✓ |
| `InputFamilies` | 6 |  |
| `LineAlignment` | 6 | ✓ |
| `NetworkList<>` | 6 |  |
| `NetworkObject` | 6 | ✓ |
| `Parallel` | 6 |  |
| `ParticleSystemStopBehavior` | 6 | ✓ |
| `SpriteMeshType` | 6 | ✓ |
| `AudioRolloffMode` | 5 | ✓ |
| `BoneWeight` | 5 |  |
| `BoxCollider` | 5 | ✓ |
| `EventType` | 5 |  |
| `JArray` | 5 |  |
| `JTokenType` | 5 |  |
| `JsonConvert` | 5 |  |
| `JsonSerializerSettings` | 5 |  |
| `LightShadows` | 5 |  |
| `LightType` | 5 |  |
| `Plane` | 5 |  |
| `QualitySettings` | 5 | ✓ |
| `RectMask2D` | 5 | ✓ |
| `RenderParams` | 5 |  |
| `RigidbodyInterpolation` | 5 | ✓ |
| `TextureHandle` | 5 |  |
| `AdditionalCanvasShaderChannels` | 4 | ✓ |
| `AudioListener` | 4 | ✓ |
| `FullScreenMode` | 4 | ✓ |
| `GraphicRaycaster` | 4 | ✓ |
| `JToken` | 4 |  |
| `LightProbeUsage` | 4 | ✓ |
| `LoadSceneMode` | 4 | ✓ |
| `ParticleSystemRenderMode` | 4 | ✓ |
| `ParticleSystemScalingMode` | 4 | ✓ |
| `RequireComponent` | 4 |  |
| `RpcDelivery` | 4 |  |
| `SendTo` | 4 |  |
| `SkinnedMeshRenderer` | 4 |  |
| `SphereCollider` | 4 | ✓ |
| `TMP_InputField` | 4 | ✓ |
| `TerrainCollider` | 4 | ✓ |
| `TerrainData` | 4 | ✓ |
| `AudioLowPassFilter` | 3 | ✓ |
| `CameraRenderType` | 3 |  |
| `CapsuleCollider` | 3 | ✓ |
| `CollisionDetectionMode` | 3 | ✓ |
| `Coroutine` | 3 | ✓ |
| `Gamepad` | 3 | ✓ |
| `InputSystemUIInputModule` | 3 | ✓ |
| `Keyboard` | 3 | ✓ |
| `LineTextureMode` | 3 | ✓ |
| `MeshCollider` | 3 | ✓ |
| `MissingMemberHandling` | 3 |  |
| `NetworkListEvent<>` | 3 |  |
| `ObjectCreationHandling` | 3 |  |
| `RectOffset` | 3 | ✓ |
| `RectTransformUtility` | 3 | ✓ |
| `RenderTextureFormat` | 3 |  |
| `Scene` | 3 |  |
| `ScrollRect` | 3 | ✓ |
| `Scrollbar` | 3 | ✓ |
| `Synthesizer` | 3 |  |
| `UniversalRenderPipelineAsset` | 3 |  |
| `VerticalLayoutGroup` | 3 | ✓ |
| `WaitForSeconds` | 3 | ✓ |

101 more used fewer than 3 times.

## Static members

| Name | Uses | Kettle |
|---|---|---|
| `Mathf.Max` | 842 | ✓ |
| `Vector3.up` | 532 |  |
| `Mathf.Lerp` | 345 | ✓ |
| `Mathf.Sin` | 267 | ✓ |
| `Mathf.Min` | 257 | ✓ |
| `Mathf.Clamp01` | 236 | ✓ |
| `Mathf.Abs` | 233 | ✓ |
| `Mathf.PI` | 228 | ✓ |
| `Vector3.zero` | 219 |  |
| `Mathf.Cos` | 192 | ✓ |
| `Mathf.Clamp` | 189 | ✓ |
| `Quaternion.identity` | 184 |  |
| `Vector3.forward` | 166 |  |
| `Shader.PropertyToID` | 157 | ✓ |
| `Vector2.zero` | 147 |  |
| `Quaternion.Euler` | 146 |  |
| `Application.isPlaying` | 125 | ✓ |
| `Vector3.Dot` | 123 | ✓ |
| `Vector3.Lerp` | 122 | ✓ |
| `Time.time` | 121 | ✓ |
| `Vector3.Cross` | 118 | ✓ |
| `Vector3.right` | 103 |  |
| `Mathf.Exp` | 91 | ✓ |
| `Mathf.Pow` | 91 | ✓ |
| `Mathf.Sqrt` | 90 | ✓ |
| `Vector3.down` | 82 |  |
| `Mathf.RoundToInt` | 78 | ✓ |
| `Time.deltaTime` | 78 | ✓ |
| `Mathf.Deg2Rad` | 77 | ✓ |
| `Mathf.InverseLerp` | 73 | ✓ |
| `Vector3.one` | 69 |  |
| `Vector2.one` | 64 |  |
| `Mathf.FloorToInt` | 58 | ✓ |
| `HideFlags.DontSave` | 52 | ✓ |
| `Mathf.SmoothStep` | 50 | ✓ |
| `Quaternion.LookRotation` | 50 |  |
| `Shader.SetGlobalVector` | 50 | ✓ |
| `Time.unscaledTime` | 50 | ✓ |
| `Quaternion.AngleAxis` | 49 |  |
| `Vector3.back` | 46 |  |
| `HideFlags.HideAndDontSave` | 45 | ✓ |
| `Mathf.Repeat` | 44 | ✓ |
| `Vector3.Distance` | 43 | ✓ |
| `Mathf.MoveTowards` | 41 | ✓ |
| `Random.Range` | 40 |  |
| `NetworkVariableReadPermission.Everyone` | 35 | ✓ |
| `Quaternion.Slerp` | 34 | ✓ |
| `Vector4.zero` | 34 |  |
| `TextAlignmentOptions.Center` | 33 | ✓ |
| `GUILayout.Label` | 32 |  |
| `QueryTriggerInteraction.Ignore` | 32 | ✓ |
| `Shader.Find` | 31 | ✓ |
| `Vector3.ProjectOnPlane` | 31 |  |
| `FontStyles.Bold` | 29 | ✓ |
| `Mathf.CeilToInt` | 29 | ✓ |
| `Mathf.Approximately` | 28 | ✓ |
| `Mathf.Rad2Deg` | 28 | ✓ |
| `Gizmos.color` | 26 | ✓ |
| `Mathf.Atan2` | 26 | ✓ |
| `Mathf.Sign` | 26 | ✓ |
| `Quaternion.Inverse` | 26 | ✓ |
| `GUILayout.Button` | 25 |  |
| `NetworkVariableWritePermission.Owner` | 25 | ✓ |
| `TextWrappingModes.NoWrap` | 25 | ✓ |
| `InputActionType.Button` | 24 | ✓ |
| `CanvasScaler.ScaleMode` | 23 | ✓ |
| `RenderMode.ScreenSpaceOverlay` | 23 | ✓ |
| `Vector3.Angle` | 22 |  |
| `GUILayout.Width` | 21 |  |
| `Physics.DefaultRaycastLayers` | 20 | ✓ |
| `PlayerPrefs.Save` | 19 | ✓ |
| `Quaternion.FromToRotation` | 19 |  |
| `AudioSettings.outputSampleRate` | 18 | ✓ |
| `Mathf.Round` | 18 | ✓ |
| `Mathf.Tan` | 18 | ✓ |
| `Time.frameCount` | 18 | ✓ |
| `Random.value` | 17 |  |
| `Time.timeAsDouble` | 17 |  |
| `NetworkManager.Singleton` | 16 |  |
| `ShadowCastingMode.Off` | 16 | ✓ |
| `TextureFormat.RGBA32` | 16 | ✓ |
| `TextureWrapMode.Clamp` | 16 | ✓ |
| `Vector3.Scale` | 16 |  |
| `GUILayout.BeginHorizontal` | 15 |  |
| `GUILayout.EndHorizontal` | 15 |  |
| `Gizmos.DrawLine` | 15 | ✓ |
| `GUI.skin` | 14 |  |
| `Mathf.DeltaAngle` | 14 | ✓ |
| `Mathf.PerlinNoise` | 14 | ✓ |
| `PlayerPrefs.GetInt` | 14 | ✓ |
| `PlayerPrefs.SetInt` | 14 | ✓ |
| `Vector2.Distance` | 14 | ✓ |
| `Time.fixedDeltaTime` | 13 | ✓ |
| `Vector3.Slerp` | 13 |  |
| `Matrix4x4.TRS` | 12 |  |
| `Navigation.Mode` | 12 | ✓ |
| `Physics.RaycastNonAlloc` | 12 | ✓ |
| `GUI.color` | 11 |  |
| `Time.unscaledDeltaTime` | 11 | ✓ |
| `Vector2.Dot` | 11 | ✓ |
| `FontStyles.Normal` | 10 | ✓ |
| `GUI.backgroundColor` | 10 |  |
| `Gizmos.DrawWireSphere` | 10 | ✓ |
| `InputActionType.Value` | 10 | ✓ |
| `NetworkVariableWritePermission.Server` | 10 | ✓ |
| `RenderPipelineManager.beginCameraRendering` | 10 |  |
| `Rendering.ShadowCastingMode` | 10 |  |
| `Resources.GetBuiltinResource` | 10 | ✓ |
| `Selectable.Transition` | 10 | ✓ |
| `Sprite.Create` | 10 | ✓ |
| `TMP_Settings.defaultFontAsset` | 10 | ✓ |
| `Camera.main` | 9 | ✓ |
| `EventSystem.current` | 9 | ✓ |
| `FilterMode.Bilinear` | 9 | ✓ |
| `GUILayout.BeginVertical` | 9 |  |
| `GUILayout.EndVertical` | 9 |  |
| `GUILayout.Toggle` | 9 |  |
| `Mathf.Acos` | 9 | ✓ |
| `GUILayout.Height` | 8 |  |
| `InputGlyphs.Sprite` | 8 |  |
| `Rendering.BlendMode` | 8 |  |
| `ScriptableObject.CreateInstance` | 8 | ✓ |
| `Texture2D.whiteTexture` | 8 | ✓ |
| `Vector2.ClampMagnitude` | 8 |  |
| `GUI.Box` | 7 |  |
| `GUI.DrawTexture` | 7 |  |
| `GUIContent.none` | 7 |  |
| `Gizmos.matrix` | 7 | ✓ |
| `Matrix4x4.identity` | 7 |  |
| `Object.Destroy` | 7 | ✓ |
| `Physics.SphereCastNonAlloc` | 7 | ✓ |
| `PlayerPrefs.HasKey` | 7 | ✓ |
| `Resources.Load` | 7 | ✓ |
| `TextAlignmentOptions.MidlineLeft` | 7 | ✓ |
| `TextOverflowModes.Ellipsis` | 7 | ✓ |
| `Application.streamingAssetsPath` | 6 | ✓ |
| `Application.targetFrameRate` | 6 | ✓ |
| `AudioClip.Create` | 6 | ✓ |
| `ContentSizeFitter.FitMode` | 6 | ✓ |
| `Event.current` | 6 |  |
| `FontStyles.Italic` | 6 | ✓ |
| `GUI.enabled` | 6 |  |
| `GUILayout.EndArea` | 6 |  |
| `Gizmos.DrawWireCube` | 6 | ✓ |
| `Mathf.Ceil` | 6 | ✓ |
| `Parallel.For` | 6 |  |
| `RenderPipelineManager.beginContextRendering` | 6 |  |
| `SpriteMeshType.FullRect` | 6 | ✓ |
| `Terrain.activeTerrain` | 6 | ✓ |
| `TextAlignmentOptions.MidlineRight` | 6 | ✓ |
| `TextOverflowModes.Overflow` | 6 | ✓ |
| `FontStyles.UpperCase` | 5 | ✓ |
| `GUILayout.BeginArea` | 5 |  |
| `GUILayout.HorizontalSlider` | 5 |  |
| `LightProbeUsage.Off` | 5 | ✓ |
| `Mathf.Asin` | 5 | ✓ |
| `Mathf.LerpUnclamped` | 5 | ✓ |
| `ParticleSystemSimulationSpace.World` | 5 | ✓ |
| `ParticleSystemStopBehavior.StopEmittingAndClear` | 5 | ✓ |
| `Physics.OverlapBoxNonAlloc` | 5 | ✓ |
| `PlayerPrefs.GetFloat` | 5 | ✓ |
| `PlayerPrefs.SetFloat` | 5 | ✓ |
| `SceneManager.GetActiveScene` | 5 | ✓ |
| `Shader.SetGlobalFloat` | 5 | ✓ |
| `TextAlignmentOptions.TopLeft` | 5 | ✓ |
| `TextWrappingModes.Normal` | 5 | ✓ |
| `Vector2.Lerp` | 5 | ✓ |
| `Vector3.ClampMagnitude` | 5 |  |
| `Vector3.left` | 5 |  |
| `AdditionalCanvasShaderChannels.TexCoord1` | 4 | ✓ |
| `AudioRolloffMode.Linear` | 4 | ✓ |
| `AudioSettings.dspTime` | 4 | ✓ |
| `BlendMode.OneMinusSrcAlpha` | 4 |  |
| `BlendMode.SrcAlpha` | 4 |  |
| `CameraType.Game` | 4 | ✓ |
| `GUILayout.BeginScrollView` | 4 |  |
| `GUILayout.EndScrollView` | 4 |  |
| `GUILayout.FlexibleSpace` | 4 |  |
| `GeometryUtility.TestPlanesAABB` | 4 | ✓ |
| `Graphics.RenderMeshInstanced` | 4 |  |
| `InputFamily.Keyboard` | 4 |  |
| `InputFamily.Mouse` | 4 |  |
| `JsonConvert.DeserializeObject` | 4 |  |
| `Mathf.LerpAngle` | 4 | ✓ |
| `ParticleSystemRenderMode.Billboard` | 4 | ✓ |
| `Physics.BoxCastNonAlloc` | 4 | ✓ |
| `Quaternion.RotateTowards` | 4 |  |
| `RenderQueue.Transparent` | 4 |  |
| `RenderSettings.sun` | 4 | ✓ |
| `Rendering.RenderQueue` | 4 |  |
| `RuntimeInitializeLoadType.SubsystemRegistration` | 4 | ✓ |
| `SceneManager.sceneLoaded` | 4 | ✓ |
| `SendTo.NotMe` | 4 |  |
| `ShadowCastingMode.On` | 4 | ✓ |
| `Terrain.activeTerrains` | 4 | ✓ |
| `TextAlignmentOptions.Bottom` | 4 | ✓ |
| `TextAlignmentOptions.BottomLeft` | 4 | ✓ |
| `TextAnchor.MiddleCenter` | 4 | ✓ |
| `Texture2D.blackTexture` | 4 | ✓ |
| `CameraType.Preview` | 3 | ✓ |
| `CameraType.Reflection` | 3 | ✓ |
| `EventType.MouseDown` | 3 |  |
| `FixedString4096Bytes.UTF8MaxLengthInBytes` | 3 | ✓ |
| `FixedString512Bytes.UTF8MaxLengthInBytes` | 3 | ✓ |
| `GUILayout.Space` | 3 |  |
| `GUIUtility.keyboardControl` | 3 |  |
| `GUIUtility.systemCopyBuffer` | 3 | ✓ |
| `GeometryUtility.CalculateFrustumPlanes` | 3 | ✓ |
| `InputGlyphs.Text` | 3 |  |
| `InputSystem.ListEnabledActions` | 3 | ✓ |
| `LightShadows.None` | 3 |  |
| `LightType.Directional` | 3 |  |
| `LineAlignment.TransformZ` | 3 | ✓ |
| `LineAlignment.View` | 3 | ✓ |
| `LineTextureMode.Stretch` | 3 | ✓ |
| `Mathf.Floor` | 3 | ✓ |
| `MissingMemberHandling.Ignore` | 3 |  |
| `Netcode.NetworkManager` | 3 |  |
| `NetworkManager.SpawnManager` | 3 |  |
| `Object.DestroyImmediate` | 3 | ✓ |
| `ObjectCreationHandling.Replace` | 3 |  |
| `ParticleSystemScalingMode.Hierarchy` | 3 | ✓ |
| `ParticleSystemSimulationSpace.Local` | 3 | ✓ |
| `Physics.Raycast` | 3 | ✓ |
| `QualitySettings.vSyncCount` | 3 | ✓ |
| `Random.insideUnitCircle` | 3 |  |
| `RigidbodyInterpolation.None` | 3 | ✓ |
| `RpcDelivery.Reliable` | 3 |  |
| `RuntimeInitializeLoadType.BeforeSceneLoad` | 3 | ✓ |
| `SceneManager.LoadScene` | 3 | ✓ |
| `Shader.SetGlobalColor` | 3 | ✓ |
| `Shader.SetGlobalVectorArray` | 3 | ✓ |
| `TextAlignmentOptions.Top` | 3 | ✓ |
| `Time.realtimeSinceStartupAsDouble` | 3 | ✓ |
| `Vector3.SignedAngle` | 3 |  |

194 more used fewer than 3 times.

## Inherited members used bare

`transform`, `GetComponent<>()` and the like, from MonoBehaviour and its bases.

| Name | Uses | Kettle |
|---|---|---|
| `transform` | 470 | ✓ |
| `GetComponent<>` | 233 | ✓ |
| `GetComponentInParent<>` | 124 | ✓ |
| `gameObject` | 99 |  |
| `hideFlags` | 74 | ✓ |
| `IsOwner` | 65 | ✓ |
| `GetComponentInChildren<>` | 47 | ✓ |
| `IsSpawned` | 32 | ✓ |
| `DestroyImmediate` | 30 | ✓ |
| `IsServer` | 23 | ✓ |
| `wrapMode` | 17 | ✓ |
| `isActiveAndEnabled` | 15 | ✓ |
| `filterMode` | 10 | ✓ |
| `GetComponentsInChildren<>` | 8 | ✓ |
| `FindFirstObjectByType<>` | 6 | ✓ |
| `Instantiate` | 6 | ✓ |
| `StartCoroutine` | 5 | ✓ |
| `NetworkManager` | 4 |  |
| `camera` | 4 |  |
| `receiveShadows` | 4 | ✓ |
| `shadowCastingMode` | 4 | ✓ |
| `GetComponentsInChildren` | 3 | ✓ |
| `MissingMemberHandling` | 3 |  |
| `ObjectCreationHandling` | 3 |  |
| `StopCoroutine` | 3 | ✓ |
| `startLifetime` | 3 | ✓ |
| `startSize` | 3 | ✓ |
| `wordWrap` | 3 |  |
| `worldBounds` | 3 |  |

28 more used fewer than 3 times.

## Members read off values

Matched by name only: Kettle having `position` somewhere counts.

| Name | Uses | Kettle |
|---|---|---|
| `transform` | 596 | ✓ |
| `gameObject` | 349 |  |
| `AddComponent` | 274 | ✓ |
| `AddComponent<>` | 274 | ✓ |
| `rectTransform` | 208 | ✓ |
| `sqrMagnitude` | 196 | ✓ |
| `magnitude` | 157 | ✓ |
| `GetComponent<>` | 155 | ✓ |
| `GetComponent` | 154 | ✓ |
| `anchorMax` | 136 | ✓ |
| `anchorMin` | 136 | ✓ |
| `sizeDelta` | 115 | ✓ |
| `anchoredPosition` | 106 | ✓ |
| `GetComponentInChildren` | 74 | ✓ |
| `GetComponentInChildren<>` | 74 | ✓ |
| `TransformPoint` | 73 | ✓ |
| `raycastTarget` | 71 | ✓ |
| `alignment` | 70 | ✓ |
| `OnValueChanged` | 62 | ✓ |
| `SetFloat` | 59 | ✓ |
| `offsetMax` | 52 | ✓ |
| `offsetMin` | 52 | ✓ |
| `LogWarning` | 51 |  |
| `activeSelf` | 48 | ✓ |
| `isActiveAndEnabled` | 44 | ✓ |
| `SetVector` | 41 | ✓ |
| `linearVelocity` | 38 | ✓ |
| `WasPressedThisFrame` | 36 | ✓ |
| `GetComponentInParent` | 30 | ✓ |
| `GetComponentInParent<>` | 30 | ✓ |
| `Override` | 30 | ✓ |
| `lossyScale` | 30 | ✓ |
| `ReadValue` | 29 | ✓ |
| `sharedMesh` | 29 | ✓ |
| `textWrappingMode` | 29 | ✓ |
| `renderMode` | 27 | ✓ |
| `sharedMaterial` | 26 | ✓ |
| `InverseTransformPoint` | 25 | ✓ |
| `IsChildOf` | 25 | ✓ |
| `ReadValue<>` | 25 | ✓ |
| `GetComponentsInChildren` | 23 | ✓ |
| `GetComponentsInChildren<>` | 23 | ✓ |
| `ScaleWithScreenSize` | 23 | ✓ |
| `hideFlags` | 23 | ✓ |
| `matchWidthOrHeight` | 23 | ✓ |
| `referenceResolution` | 23 | ✓ |
| `uiScaleMode` | 23 | ✓ |
| `SetPropertyBlock` | 22 | ✓ |
| `terrainData` | 19 | ✓ |
| `AddListener` | 18 | ✓ |
| `GetPreferredValues` | 17 | ✓ |
| `HasProperty` | 17 | ✓ |
| `actionMap` | 17 | ✓ |
| `SetPixels32` | 16 | ✓ |
| `SetPositionAndRotation` | 16 | ✓ |
| `With` | 16 | ✓ |
| `shadowCastingMode` | 16 | ✓ |
| `IsPressed` | 15 | ✓ |
| `IsSpawned` | 15 | ✓ |
| `MultiplyPoint3x4` | 15 | ✓ |
| `extents` | 14 | ✓ |
| `localToWorldMatrix` | 14 | ✓ |
| `startColor` | 14 | ✓ |
| `RecalculateBounds` | 13 | ✓ |
| `SetTexture` | 13 | ✓ |
| `blocksRaycasts` | 13 | ✓ |
| `overflowMode` | 13 | ✓ |
| `playOnAwake` | 13 | ✓ |
| `positionCount` | 13 | ✓ |
| `SetInt` | 12 | ✓ |
| `eulerAngles` | 12 | ✓ |
| `navigation` | 12 | ✓ |
| `spatialBlend` | 12 | ✓ |
| `SetTriangles` | 11 | ✓ |
| `activeControl` | 11 | ✓ |
| `activeInHierarchy` | 11 | ✓ |
| `cameraType` | 11 | ✓ |
| `childCount` | 11 | ✓ |
| `sharedMaterials` | 11 | ✓ |
| `targetGraphic` | 11 | ✓ |
| `GetBuiltinResource<>` | 10 | ✓ |
| `GetChild` | 10 | ✓ |
| `IsServer` | 10 | ✓ |
| `SetAsLastSibling` | 10 | ✓ |
| `childControlHeight` | 10 | ✓ |
| `childControlWidth` | 10 | ✓ |
| `childForceExpandHeight` | 10 | ✓ |
| `childForceExpandWidth` | 10 | ✓ |
| `receiveShadows` | 10 | ✓ |
| `transition` | 10 | ✓ |
| `wasPressedThisFrame` | 10 | ✓ |
| `farClipPlane` | 9 |  |
| `isKinematic` | 9 | ✓ |
| `scaleFactor` | 9 | ✓ |
| `worldToLocalMatrix` | 9 | ✓ |
| `CreateInstance<>` | 8 | ✓ |
| `GetPropertyBlock` | 8 | ✓ |
| `SampleHeight` | 8 | ✓ |
| `SetVertices` | 8 | ✓ |
| `isTrigger` | 8 | ✓ |
| `widthMultiplier` | 8 | ✓ |
| `RecalculateNormals` | 7 | ✓ |
| `SetSelectedGameObject` | 7 | ✓ |
| `childAlignment` | 7 | ✓ |
| `rigidbody` | 7 | ✓ |
| `useWorldSpace` | 7 | ✓ |
| `AddBinding` | 6 | ✓ |
| `InverseTransformVector` | 6 | ✓ |
| `MarkDynamic` | 6 | ✓ |
| `PreferredSize` | 6 | ✓ |
| `SetPosition` | 6 | ✓ |
| `cullingMask` | 6 | ✓ |
| `heightmapTexture` | 6 | ✓ |
| `minDistance` | 6 | ✓ |
| `performed` | 6 | ✓ |
| `GetPosition` | 5 | ✓ |
| `InverseTransformDirection` | 5 | ✓ |
| `PatchNumber` | 5 |  |
| `lightProbeUsage` | 5 | ✓ |
| `materialTemplate` | 5 | ✓ |
| `mousePosition` | 5 |  |
| `numCapVertices` | 5 | ✓ |
| `preserveAspect` | 5 | ✓ |
| `rolloffMode` | 5 | ✓ |
| `simulationSpace` | 5 | ✓ |
| `AddCompositeBinding` | 4 | ✓ |
| `AddKey` | 4 | ✓ |
| `AddVert` | 4 | ✓ |
| `DeserializeObject<>` | 4 |  |
| `EnableKeyword` | 4 | ✓ |
| `GetColumn` | 4 | ✓ |
| `GetInstanceID` | 4 | ✓ |
| `PlayScheduled` | 4 | ✓ |
| `SerializeValue` | 4 |  |
| `SetKeys` | 4 | ✓ |
| `SetMatrix` | 4 | ✓ |
| `SetOverrideTag` | 4 | ✓ |
| `SetPositions` | 4 | ✓ |
| `Sliced` | 4 | ✓ |
| `TryGetComponent` | 4 | ✓ |
| `TryGetComponent<>` | 4 | ✓ |
| `WasReleasedThisFrame` | 4 | ✓ |
| `additionalShaderChannels` | 4 | ✓ |
| `colorOverLifetime` | 4 | ✓ |
| `detectCollisions` | 4 | ✓ |
| `devices` | 4 | ✓ |
| `drawInstanced` | 4 | ✓ |
| `enableAutoSizing` | 4 | ✓ |
| `leftButton` | 4 | ✓ |
| `nearClipPlane` | 4 |  |
| `onValueChanged` | 4 | ✓ |
| `renderQueue` | 4 | ✓ |
| `richText` | 4 | ✓ |
| `scalingMode` | 4 | ✓ |
| `sizeOverLifetime` | 4 | ✓ |
| `startSpeed` | 4 | ✓ |
| `subMeshCount` | 4 | ✓ |
| `verticalFit` | 4 | ✓ |
| `BankNumber` | 3 |  |
| `CopyFromTruncated` | 3 | ✓ |
| `GetColor` | 3 | ✓ |
| `GetFloat` | 3 | ✓ |
| `MoveRotation` | 3 | ✓ |
| `NetworkObjectId` | 3 | ✓ |
| `Presets` | 3 |  |
| `RemovedFromSession` | 3 |  |
| `SetAsFirstSibling` | 3 | ✓ |
| `SetLocalPositionAndRotation` | 3 | ✓ |
| `SetValueWithoutNotify` | 3 | ✓ |
| `SpawnedObjects` | 3 |  |
| `SqrDistance` | 3 | ✓ |
| `TransformDirection` | 3 | ✓ |
| `WorldToScreenPoint` | 3 | ✓ |
| `collisionDetectionMode` | 3 | ✓ |
| `currentSelectedGameObject` | 3 | ✓ |
| `dopplerLevel` | 3 | ✓ |
| `endWidth` | 3 | ✓ |
| `fullScreenMode` | 3 | ✓ |
| `green` | 3 | ✓ |
| `handleRect` | 3 | ✓ |
| `heightmapResolution` | 3 | ✓ |
| `isPressed` | 3 | ✓ |
| `isReadable` | 3 | ✓ |
| `msaaSampleCount` | 3 |  |
| `numCornerVertices` | 3 | ✓ |
| `pixelsPerUnitMultiplier` | 3 | ✓ |
| `preferredWidth` | 3 | ✓ |
| `red` | 3 | ✓ |
| `renderType` | 3 |  |
| `startWidth` | 3 | ✓ |
| `textureMode` | 3 | ✓ |
| `useGravity` | 3 | ✓ |

223 more used fewer than 3 times.

## Attributes

| Name | Uses | Kettle |
|---|---|---|
| `Tooltip` | 2595 |  |
| `Min` | 1192 |  |
| `Header` | 525 |  |
| `SerializeField` | 388 |  |
| `CreateAssetMenu` | 69 |  |
| `HideInInspector` | 61 |  |
| `RequireComponent` | 53 |  |
| `DefaultExecutionOrder` | 40 |  |
| `ExecuteAlways` | 37 |  |
| `DisallowMultipleComponent` | 35 |  |
| `TextArea` | 12 |  |
| `RuntimeInitializeOnLoadMethod` | 7 |  |
| `Rpc` | 4 |  |

4 more used fewer than 3 times.


## Rewritten for Kettle

The port plan: 2 dropped, 1 replaced, 3 added by the port plan.

7,495 rewrites by 86 rules. Compiled against Kettle afterwards: 358 of 405 scripts compile clean; 270 errors are left by hand.

| Rule | Rewrites |
|---|---|
| `.y on Vector2/Vector3/Vector4/Quaternion` | 956 |
| `.x on Vector2/Vector3/Vector4/Quaternion` | 793 |
| `message` | 589 |
| `Vector3.up` | 532 |
| `.z on Vector3/Vector4/Quaternion` | 469 |
| `using UnityEngine` | 347 |
| `.gameObject on Behaviour` | 347 |
| `.normalized on Vector3` | 309 |
| `GameObject → Entity` | 242 |
| `Vector3.zero` | 219 |
| `.sqrMagnitude on Vector2/Vector3/Vector4` | 196 |
| `Quaternion.identity` | 184 |
| `Vector3.forward` | 166 |
| `MonoBehaviour → Behaviour` | 163 |
| `.magnitude on Vector2/Vector3/Vector4` | 157 |
| `Vector2.zero` | 147 |
| `Vector3.Lerp(3)` | 122 |
| `Time.time` | 121 |
| `using Unity.Profiling` | 103 |
| `Vector3.right` | 103 |
| `gameObject` | 99 |
| `new Entity(1)` | 83 |
| `Vector3.down` | 82 |
| `Vector3.one` | 69 |
| `Vector2.one` | 64 |
| `new Entity(2)` | 50 |
| `using Unity.Netcode` | 46 |
| `Vector3.back` | 46 |
| `Time.unscaledTime` | 46 |
| `using UnityEngine.Rendering` | 41 |
| `Debug.LogWarning(2)` | 41 |
| `DefaultExecutionOrder → Order` | 40 |
| `Random.Range(2)` | 39 |
| `using UnityEngine.UI` | 35 |
| `using UnityEngine.InputSystem` | 34 |
| `Quaternion.Slerp(3)` | 34 |
| `Vector4.zero` | 34 |
| `UnityEngine.` | 34 |
| `using TMPro` | 29 |
| `using Unity.Collections` | 21 |
| `Time.frameCount` | 18 |
| `Matrix4x4 * swapped` | 18 |
| `new Entity(3)` | 18 |
| `.Normalize(0) on Vector3` | 17 |
| `Random.value` | 16 |
| `Debug.Log(2)` | 13 |
| `Time.timeAsDouble` | 12 |
| `Component → Behaviour` | 12 |
| `.farClipPlane on Camera` | 9 |
| `Debug.LogWarning(1)` | 9 |
| `.normalized on Vector2` | 8 |
| `using UnityEngine.SceneManagement` | 7 |
| `Matrix4x4.identity` | 7 |
| `.inverse on Matrix4x4` | 6 |
| `using UnityEngine.Rendering.Universal` | 5 |
| `Vector2.Lerp(3)` | 5 |
| `.fieldOfView on Camera` | 5 |
| `.w on Vector4/Quaternion` | 5 |
| `Vector3 → Vector2` | 5 |
| `TMPro.` | 5 |
| `Vector3.left` | 5 |
| `using UnityEngine.EventSystems` | 4 |
| `Vector3 → Vector4` | 4 |
| `new Vector3(2)` | 4 |
| `new Vector4(2)` | 4 |
| `.nearClipPlane on Camera` | 4 |
| `new Entity(4)` | 4 |
| `using UnityEngine.InputSystem.Controls` | 3 |
| `Vector4 → Vector3` | 3 |
| `Vector2 → Vector3` | 3 |
| `Scene → LiveScene` | 3 |
| `Random.insideUnitCircle` | 3 |
| `using UnityEngine.InputSystem.UI` | 2 |
| `using UnityEngine.Serialization` | 2 |
| `using UnityEngine.Events` | 2 |
| `Matrix4x4[Int32]` | 2 |
| `.Normalize(0) on Vector2` | 2 |
| `using UnityEngine.InputSystem.LowLevel` | 1 |
| `Vector4.one` | 1 |
| `.backgroundColor on Camera` | 1 |
| `Debug.LogError(2)` | 1 |
| `Debug.Log(1)` | 1 |
| `Debug.LogError(1)` | 1 |
| `Debug.LogException(1)` | 1 |
| `.transpose on Matrix4x4` | 1 |
| `Random.insideUnitSphere` | 1 |

### Left by hand (compiler errors, grouped)

| Error | Count |
|---|---|
| `CS0103 NetworkManager` | 20 |
| `CS0103 RenderPipelineManager` | 16 |
| `CS0246 SpriteRenderer` | 9 |
| `CS0246 ScriptableRenderContext` | 8 |
| `CS0246 TextureCurve` | 8 |
| `CS0246 RenderTexture` | 8 |
| `CS0234 BlendMode` | 8 |
| `CS0246 NetworkList<>` | 6 |
| `CS0103 Graphics` | 6 |
| `CS0246 RenderParams` | 5 |
| `CS0246 TextureHandle` | 5 |
| `CS0246 BoneWeight` | 5 |
| `CS1061 Light.type` | 5 |
| `CS0103 LightType` | 5 |
| `CS0103 LightShadows` | 5 |
| `CS0246 Unity` | 4 |
| `CS0246 Rpc` | 4 |
| `CS0103 SendTo` | 4 |
| `CS0103 RpcDelivery` | 4 |
| `CS0246 SkinnedMeshRenderer` | 4 |
| `CS0234 RenderQueue` | 4 |
| `CS0246 NetworkManager` | 4 |
| `CS1061 MaterialPropertyBlock.SetMatrix` | 4 |
| `CS0246 NetworkListEvent<>` | 3 |
| `CS0103 CameraRenderType` | 3 |
| `CS0103 RenderTextureFormat` | 3 |
| `CS0234 NetworkManager` | 3 |
| `CS1061 NetworkObject.NetworkObjectId` | 3 |
| `CS0246 VolumeProfile` | 2 |
| `CS0246 UnityEngine` | 2 |
| `CS0246 RasterGraphContext` | 2 |
| `CS0246 ISession` | 2 |
| `CS0246 UniversalAdditionalCameraData` | 2 |
| `CS1061 Material.SetVectorArray` | 2 |
| `CS1061 Shader.isSupported` | 2 |
| `CS0103 CoreUtils` | 2 |
| `CS1061 Camera.targetTexture` | 2 |
| `CS0311 ClientNetworkTransform, T` | 2 |
| `CS1061 ClientNetworkTransform.transform` | 2 |
| `CS0103 SceneEventType` | 2 |
| `CS0103 MultiplayerService` | 2 |
| `CS0103 UnityServices` | 2 |
| `CS0103 AuthenticationService` | 2 |
| `CS1061 Camera.GetUniversalAdditionalCameraData` | 2 |
| `CS1061 LineRenderer.lightProbeUsage` | 2 |
| `CS0234 RenderPipelineManager` | 2 |
| `CS1061 MeshRenderer.lightProbeUsage` | 2 |
| `CS1061 MeshRenderer.sortingOrder` | 2 |
| `CS0246 VolumeComponent` | 1 |
| `CS0246 ScriptableRendererFeature` | 1 |
| `CS0246 ScriptableRenderer` | 1 |
| `CS0246 RenderingData` | 1 |
| `CS0246 ScriptableRenderPass` | 1 |
| `CS0246 BaseRenderFunc<,>` | 1 |
| `CS0246 RTHandle` | 1 |
| `CS0246 ContextContainer` | 1 |
| `CS0246 NetworkTransform` | 1 |
| `CS0115 OnGainedOwnership()` | 1 |
| `CS0115 OnLostOwnership()` | 1 |
| `CS0246 SceneEvent` | 1 |
| `CS0234 ScriptableRenderContext` | 1 |
| `CS0246 INetworkSerializable` | 1 |
| `CS0246 BufferSerializer<>` | 1 |
| `CS0246 IReaderWriter` | 1 |
| `CS0311 Tonemapping, T` | 1 |
| `CS0311 ColorAdjustments, T` | 1 |
| `CS0311 WhiteBalance, T` | 1 |
| `CS0311 SplitToning, T` | 1 |
| `CS0246 ColorCurves` | 1 |
| `CS0311 DepthOfField, T` | 1 |
| `CS1061 DepthOfField.highQualitySampling` | 1 |
| `CS0311 Bloom, T` | 1 |
| `CS0311 Vignette, T` | 1 |
| `CS1061 Volume.sharedProfile` | 1 |
| `CS1061 T.active` | 1 |
| `CS0117 SystemInfo.SupportsRenderTextureFormat` | 1 |
| `CS0103 RenderTextureReadWrite` | 1 |
| `CS0103 MeshTopology` | 1 |
| `CS1061 Mesh.SetIndices` | 1 |
| `CS1061 MaterialPropertyBlock.HasColor` | 1 |

32 more kinds, 32 errors.

| Error code | Count |
|---|---|
| CS0246 | 104 |
| CS0103 | 86 |
| CS1061 | 47 |
| CS0234 | 18 |
| CS0311 | 9 |
| CS0115 | 2 |
| CS0117 | 2 |
| CS0266 | 1 |
| CS1503 | 1 |
