using System;
using System.Collections.Generic;

namespace Kettle.Compat
{
    /// <summary>
    /// Script GUIDs (from the packages' .meta files: identifiers only) of the uGUI / EventSystems / TMP
    /// MonoBehaviours and ScriptableObjects, so a scene/prefab/asset loader can map
    /// <c>m_Script: {fileID: 11500000, guid: …}</c> to the compat type. Fields carry Unity's serialized names.
    /// </summary>
    public static class UIScriptGuids
    {
        public static readonly IReadOnlyDictionary<string, Type> Map = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
        {
            ["fe87c0e1cc204ed48ad3b37840f39efc"] = typeof(UnityEngine.UI.Image),
            ["1344c3c82d62a2a41a3576d8abb8e3ea"] = typeof(UnityEngine.UI.RawImage),
            ["4e29b1a8efbd4b44bb3f3716e73f07ff"] = typeof(UnityEngine.UI.Button),
            ["9085046f02f69544eb97fd06b6048fe2"] = typeof(UnityEngine.UI.Toggle),
            ["2fafe2cfe61f6974895a912c3755e8f1"] = typeof(UnityEngine.UI.ToggleGroup),
            ["67db9e8f0e2ae9c40bc1e2b64352a6b4"] = typeof(UnityEngine.UI.Slider),
            ["2a4db7a114972834c8e4117be1d82ba3"] = typeof(UnityEngine.UI.Scrollbar),
            ["1aa08ab6e0800fa44ae55d278d1423e3"] = typeof(UnityEngine.UI.ScrollRect),
            ["31a19414c41e5ae4aae2af33fee712f6"] = typeof(UnityEngine.UI.Mask),
            ["3312d7739989d2b4e91e6319e9a96d76"] = typeof(UnityEngine.UI.RectMask2D),
            ["0cd44c1031e13a943bb63640046fad76"] = typeof(UnityEngine.UI.CanvasScaler),
            ["dc42784cf147c0c48a680349fa168899"] = typeof(UnityEngine.UI.GraphicRaycaster),
            ["3245ec927659c4140ac4f8d17403cc18"] = typeof(UnityEngine.UI.ContentSizeFitter),
            ["86710e43de46f6f4bac7c8e50813a599"] = typeof(UnityEngine.UI.AspectRatioFitter),
            ["306cc8c2b49d7114eaa3623786fc2126"] = typeof(UnityEngine.UI.LayoutElement),
            ["59f8146938fff824cb5fd77236b75775"] = typeof(UnityEngine.UI.VerticalLayoutGroup),
            ["30649d3a9faa99c48a7b1166b86bf2a0"] = typeof(UnityEngine.UI.HorizontalLayoutGroup),
            ["8a8695521f0d02e499659fee002a26c2"] = typeof(UnityEngine.UI.GridLayoutGroup),
            ["76c392e42b5098c458856cdf6ecaaaa1"] = typeof(UnityEngine.EventSystems.EventSystem),
            ["f4688fdb7df04437aeb418b961361dc5"] = typeof(TMPro.TextMeshProUGUI),
            ["9541d86e2fd84c1d9990edf0852d74ab"] = typeof(TMPro.TextMeshPro),
            ["2da0c512f12947e489f739169773d7ca"] = typeof(TMPro.TMP_InputField),
            ["71c1514a6bd24e1e882cebbe1904ce04"] = typeof(TMPro.TMP_FontAsset),
            ["2705215ac5b84b70bacc50632be6e391"] = typeof(TMPro.TMP_Settings),
        };

        /// <summary>Known package scripts the compat layer does not implement (Outline/Shadow effects, legacy Text/InputField).</summary>
        public static readonly IReadOnlyDictionary<string, string> NotImplemented = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["e19747de3f5aca642ab2be37e372fb86"] = "UnityEngine.UI.Outline",
            ["cfabb0440166ab443bba8876756fdfa9"] = "UnityEngine.UI.Shadow",
            ["020ee4c1798a3d243a4b8cbfee6cac2d"] = "UnityEngine.UI.PositionAsUV1",
            ["d199490a83bb2b844b9695cbf13b01ef"] = "UnityEngine.UI.InputField",
            ["5f7201a12d95ffc409449d95f23cf332"] = "UnityEngine.UI.Text",
        };
    }

    /// <summary>Hooks for a scene/prefab/asset loader that fills serialized fields directly.</summary>
    public static class UISerialization
    {
        /// <summary>
        /// Call after writing an object's serialized fields and before its Awake/OnEnable: RectTransform re-derives
        /// localPosition from m_AnchorMin/Max, m_AnchoredPosition, m_SizeDelta, m_Pivot; a TMP_FontAsset rebuilds its lookups.
        /// </summary>
        public static void AfterLoad(UnityEngine.Object o)
        {
            switch (o)
            {
                case UnityEngine.RectTransform rt: rt.AfterLoad(); break;
                case TMPro.TMP_FontAsset fa: fa.ReadFontAssetDefinition(); break;
            }
        }
    }
}
