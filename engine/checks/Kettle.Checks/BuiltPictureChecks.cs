using System.Numerics;
using Kettle.Render;
using Kettle.Render.Import;

namespace Kettle.Checks;

/// <summary>A built game's pictures are cooked into KTX2; the ones a script loads (a sprite, a Texture2D field) read
/// back as the same pixels when kept RGBA8, and a compressed one is refused with what it is.</summary>
static class BuiltPictureChecks
{
    [Check("built-pictures", Order = 48)]
    static void BuiltPictures()
    {
        byte[] png = File.ReadAllBytes(Paths.Of("docs/status/12b-gameui.png"));
        var plain = Texture2D.Decode(png, "shot");
        var cooked = Texture2D.Decode(Ktx2.Write(GltfImport.Image(png, "shot")), "shot");
        Expect.Equal((plain.width, plain.height), (cooked.width, cooked.height), "the cooked picture's size");
        var a = plain.GetPixels32(); var b = cooked.GetPixels32();
        int differ = 0;
        for (int i = 0; i < a.Length; i++) if (!a[i].Equals(b[i])) differ++;
        Expect.Equal(0, differ, "pixels that differ between the PNG and its RGBA8 KTX2 (rows the same way up)");
        var bc7 = Ktx2.Write(TextureCompression.Compress(GltfImport.Image(png, "shot"), "bc"));
        Expect.Throws<FormatException>(() => Texture2D.Decode(bc7, "shot"), "a BC7 picture is refused", "compressed");
        Note.Add($"{plain.width}×{plain.height} RGBA8 KTX2 reads back the same; BC7 refused");
    }

    public sealed class Glaze { public string from; }
    public sealed class Glazed : Behaviour { public Glaze glaze; public Quaternion turn; }

    [Check("module-asset-types", Order = 48)]
    static void ModuleAssetTypes()
    {
        // a module's own type, named by path in a saved field, loads through the module's loader (Material from a .mat)
        Runtime.AssetTypes.Add(typeof(Glaze));
        Runtime.AssetLoader loader = (_, path, type) => type == typeof(Glaze) && path.EndsWith(".mat") ? new Glaze { from = path } : null;
        Runtime.AssetLoaders.Insert(0, loader);
        try
        {
            var r = new Runtime { Deterministic = true };
            r.Types.Register<Glazed>();
            var scene = r.Load(SceneFormat.Read("""
                {"kettle": "scene", "version": 2, "name": "glazes", "objects": [
                  {"$id": "7163000000000001", "name": "Pot", "components": [
                    {"$type": "Transform", "$id": "7163000100000001"},
                    {"$type": "Glazed", "$id": "7163000100000002", "glaze": "Assets/Materials/Blue.mat", "turn": [0, 0.7071068, 0, 0.7071068]}
                  ]}
                ]}
                """, "glazes"), "glazes");
            var pot = scene.Find(ObjectId.Parse("7163000000000001")).GetComponent<Glazed>();
            Expect.Equal("Assets/Materials/Blue.mat", pot.glaze?.from, "the field's asset, through the module's loader");
            var fwd = pot.turn * Vector3.UnitZ;
            Expect.That(Vector3.Distance(fwd, Vector3.UnitX) < 1e-4f, $"a Quaternion field from Unity's four numbers (90° about Y): {fwd}");
        }
        finally { Runtime.AssetTypes.Remove(typeof(Glaze)); Runtime.AssetLoaders.Remove(loader); }
    }
}
