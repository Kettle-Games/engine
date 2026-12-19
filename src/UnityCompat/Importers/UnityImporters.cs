using System;
using Kettle.Compat.Loading;

namespace Kettle.Compat.Importers
{
    /// <summary>The Unity-format asset importers: <c>.shader</c>, <c>.mat</c>, PNG/JPG/TGA textures and sprites, Mesh documents
    /// (in <c>.asset</c> files and embedded in scenes/prefabs), binary TerrainData, TerrainLayer, Unity's built-in resources
    /// and a scene's RenderSettings. They turn Unity's files into the in-memory model the engine consumes
    /// (<see cref="UnityEngine.Shader"/>, <see cref="UnityEngine.Material"/>, <see cref="UnityEngine.Texture2D"/>,
    /// <see cref="UnityEngine.Mesh"/>, <see cref="UnityEngine.TerrainData"/> ...). A separate layer (PLAN M11): the engine never
    /// reads Unity formats except through here.</summary>
    public static class UnityImporters
    {
        static bool done;

        /// <summary>Registers every importer with <see cref="AssetLoader"/> (call after <see cref="AssetLoader.Init"/>).</summary>
        public static void Init()
        {
            if (AssetLoader.Db == null) throw new InvalidOperationException("UnityImporters.Init: call AssetLoader.Init first");
            if (done) return;
            done = true;
            ShaderImporter.Register();
            MaterialImporter.Register();
            TextureImporter.Register();
            MeshImporter.Register();
            TerrainImporter.Register();
            TerrainAssets.Register();
            BuiltinResources.Register();
            SceneSettingsImporter.Register();
        }
    }
}
