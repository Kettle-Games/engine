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
}
