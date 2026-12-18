using System;
using System.Collections.Generic;
using Kettle.Shaders;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Importers
{
    /// <summary>Unity's built-in resources (<c>guid: 0000000000000000e000000000000000</c> / <c>...f000...</c>) by fileID: the
    /// primitive meshes (Kettle's <see cref="PrimitiveMeshes"/>), the built-in materials and shaders (Kettle's stand-ins in
    /// <see cref="BuiltinShaderLibrary"/>). Created once each.</summary>
    public static class BuiltinResources
    {
        static readonly Dictionary<long, Object> cache = new Dictionary<long, Object>();

        internal static void Register()
        {
            var previous = Kettle.Compat.Loading.AssetLoader.BuiltinResolver;
            Kettle.Compat.Loading.AssetLoader.BuiltinResolver = (guid, fileId, type) => Get(fileId, type) ?? previous?.Invoke(guid, fileId, type);
            Primitives.Builder = CreatePrimitive;
            Kettle.Compat.Loading.AssetLoader.BuiltinReverse = Reverse;
        }

        // what a new object can reference without an asset file: the primitive meshes (in unity_builtin_extra's "e000"
        // resources) and Default-Material / Sprites-Default ("f000")
        static readonly long[] MeshIds = { 10202, 10206, 10207, 10208, 10209, 10210, 10200, 10205 };
        static readonly long[] MaterialIds = { 10303, 10754 };

        static (string, long)? Reverse(Object o)
        {
            if (o is Mesh) { foreach (var id in MeshIds) if (ReferenceEquals(Get(id, typeof(Mesh)), o)) return (Kettle.Assets.BuiltinGuids.ExtraResources, id); }
            else if (o is Material) { foreach (var id in MaterialIds) if (ReferenceEquals(Get(id, typeof(Material)), o)) return (Kettle.Assets.BuiltinGuids.DefaultResources, id); }
            return null;
        }

        /// <summary>GameObject.CreatePrimitive: the built-in mesh, Default-Material and the collider Unity gives each shape.</summary>
        static GameObject CreatePrimitive(PrimitiveType type)
        {
            var go = new GameObject(type.ToString());
            var mesh = PrimitiveMeshes.Get(type);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = Get(10303, typeof(Material)) as Material;
            switch (type)
            {
                case PrimitiveType.Sphere: go.AddComponent<SphereCollider>(); break;
                case PrimitiveType.Capsule: case PrimitiveType.Cylinder: go.AddComponent<CapsuleCollider>(); break;
                case PrimitiveType.Cube: go.AddComponent<BoxCollider>(); break;
                default: go.AddComponent<MeshCollider>().sharedMesh = mesh; break;
            }
            return go;
        }

        /// <summary>The built-in resource with this fileID, or null when Kettle has no stand-in for it.</summary>
        public static Object Get(long fileId, Type expected)
        {
            lock (cache)
            {
                if (cache.TryGetValue(fileId, out var o)) return o;
                o = Create(fileId, expected);
                if (o != null) cache[fileId] = o;
                return o;
            }
        }

        static Object Create(long fileId, Type expected)
        {
            switch (fileId)
            {
                // 10200 and 10205 are what Resources.GetBuiltinResource<Mesh>("Sphere.fbx" / "Capsule.fbx") returned when
                // CharacterRig built its parts in the editor (heads, eyes, bellies are spheres; the torso a capsule):
                // the FBX meshes, twice the primitives' size
                case 10200: return PrimitiveMeshes.FbxSphere;
                case 10205: return PrimitiveMeshes.FbxCapsule;
                case 10202: return PrimitiveMeshes.Get(PrimitiveType.Cube);
                case 10206: return PrimitiveMeshes.Get(PrimitiveType.Cylinder);
                case 10207: return PrimitiveMeshes.Get(PrimitiveType.Sphere);
                case 10208: return PrimitiveMeshes.Get(PrimitiveType.Capsule);
                case 10209: return PrimitiveMeshes.Get(PrimitiveType.Plane);
                case 10210: return PrimitiveMeshes.Get(PrimitiveType.Quad);
            }
            var matShader = BuiltinShaderLibrary.ForBuiltinMaterial(fileId);
            if (matShader != null)
            {
                string name = fileId switch { 10303 => "Default-Material", 10304 => "Default-Skybox", 10754 => "Sprites-Default", _ => matShader.Name };
                return MaterialImporter.Builtin(ShaderImporter.For(matShader), name);
            }
            var shader = BuiltinShaderLibrary.ForBuiltinShader(fileId);
            if (shader != null) return ShaderImporter.For(shader);
            return null;
        }
    }
}
