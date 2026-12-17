using System;
using System.Collections.Generic;
using System.IO;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Importers
{
    /// <summary>PNG / JPG / TGA / BMP files with their <c>.meta</c> TextureImporter settings → <see cref="Texture2D"/> (fileID
    /// 2800000) and, for Sprite textures (textureType 8), their <see cref="Sprite"/>s: a single sprite (fileID 21300000) or
    /// the sprite sheet's rects, each registered under its own fileID.</summary>
    public static class TextureImporter
    {
        public const long TextureFileId = 2800000;
        public const long SpriteFileId = 21300000;

        internal static void Register()
        {
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".tga", ".bmp" }) AssetLoader.Importers[ext] = Import;
            AssetLoader.Importers[".psd"] = r => { Log.NotYet($"PSD texture {r.AssetPath}"); return null; };
            AssetLoader.NativeAssetFactories[28] = (doc, r) => ReadTextureDocument(doc);
        }

        /// <summary>A Texture2D document (class 28) stored in YAML, e.g. a TMP font atlas: raw pixels in <c>_typelessdata</c>
        /// (bottom row first, first mip level used). Alpha8 / R8 / RGB24 / RGBA32 / ARGB32.</summary>
        public static Texture2D ReadTextureDocument(UnityYamlDocument doc)
        {
            var b = doc.Root;
            int w = b.GetInt("m_Width", 0), h = b.GetInt("m_Height", 0), fmt = b.GetInt("m_TextureFormat", 4);
            if (w <= 0 || h <= 0) return null;
            var stream = b["m_StreamData"];
            if (stream != null && !string.IsNullOrEmpty(stream.GetString("path", null))) { Log.NotYet($"streamed texture data {b.GetString("m_Name", "")}"); return null; }
            int bpp = fmt switch { 1 => 1, 63 => 1, 3 => 3, 4 => 4, 5 => 4, _ => 0 };
            if (bpp == 0) { Log.NotYet($"Texture2D YAML format {fmt}"); return null; }
            bool linear = b.GetInt("m_ColorSpace", 1) == 0;
            var tex = new Texture2D(w, h, fmt == 1 ? TextureFormat.Alpha8 : fmt == 63 ? TextureFormat.R8 : TextureFormat.RGBA32, b.GetInt("m_MipCount", 1) > 1, linear)
            {
                name = b.GetString("m_Name", ""),
            };
            var data = b["_typelessdata"];
            byte[] px = data != null && data.IsScalar && !data.IsEmpty ? data.HexToBytes() : Array.Empty<byte>();
            var dst = tex.Pixels32;
            int n = Math.Min(w * h, px.Length / bpp);
            for (int i = 0; i < n; i++)
            {
                int s = i * bpp;
                dst[i] = fmt switch
                {
                    1 => new Color32(255, 255, 255, px[s]),     // Alpha8: TMP samples .a
                    63 => new Color32(px[s], 0, 0, 255),
                    3 => new Color32(px[s], px[s + 1], px[s + 2], 255),
                    5 => new Color32(px[s + 1], px[s + 2], px[s + 3], px[s]),
                    _ => new Color32(px[s], px[s + 1], px[s + 2], px[s + 3]),
                };
            }
            var ts = b["m_TextureSettings"];
            if (ts != null)
            {
                tex.filterMode = (FilterMode)Math.Max(0, ts.GetInt("m_FilterMode", 1));
                tex.anisoLevel = Math.Max(0, ts.GetInt("m_Aniso", 1));
                tex.wrapModeU = (TextureWrapMode)Math.Max(0, ts.GetInt("m_WrapU", 0));
                tex.wrapModeV = (TextureWrapMode)Math.Max(0, ts.GetInt("m_WrapV", 0));
            }
            tex.Apply(false, b.GetInt("m_IsReadable", 1) == 0);
            return tex;
        }

        static Object Import(AssetLoader.AssetRequest r)
        {
            if (!AssetLoader.TryGetCached(r.Guid, TextureFileId, out var o) || !(o is Texture2D tex))
            {
                tex = Load(r.Guid, r.AssetPath, r.FullPath, r.Importer);
                if (tex == null) return null;
                AssetLoader.Register(r.Guid, TextureFileId, tex);
            }
            if (r.FileId == TextureFileId || r.FileId == 0) return r.Expected == typeof(Sprite) ? FindSprite(r.Guid, SpriteFileId) ?? (Object)tex : tex;
            return (Object)FindSprite(r.Guid, r.FileId) ?? (r.Expected == typeof(Sprite) ? null : tex);
        }

        static Sprite FindSprite(string guid, long fileId) => AssetLoader.TryGetCached(guid, fileId, out var o) ? o as Sprite : null;

        /// <summary>Decodes an image with its importer settings and registers its sprites (if any) under <paramref name="guid"/>.</summary>
        public static Texture2D Load(string guid, string assetPath, string fullPath, YamlNode imp)
        {
            bool mips = Int(imp?["mipmaps"], "enableMipMap", 1) != 0;
            bool srgb = Int(imp?["mipmaps"], "sRGBTexture", 1) != 0;
            int type = Int(imp, "textureType", 0);
            if (type == 1) srgb = false;   // normal maps are linear
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mips, !srgb);
            byte[] bytes;
            try { bytes = File.ReadAllBytes(fullPath); }
            catch (IOException e) { Log.Warn($"texture {assetPath}: {e.Message}"); return null; }
            if (!tex.LoadImage(bytes)) { Log.Warn($"texture {assetPath}: could not decode"); return null; }
            tex.name = Path.GetFileNameWithoutExtension(assetPath);

            // size limit: Standalone override, else the default maxTextureSize
            int max = Int(imp, "maxTextureSize", 2048);
            var plats = imp?["platformSettings"];
            if (plats != null && plats.IsSequence)
                for (int i = 0; i < plats.Count; i++)
                    if (plats[i].GetString("buildTarget", "") == "Standalone" && plats[i].GetInt("overridden", 0) != 0) max = plats[i].GetInt("maxTextureSize", max);
            int origW = tex.width, origH = tex.height;
            while (max > 0 && (tex.width > max || tex.height > max)) Halve(tex);
            float scale = (float)tex.width / origW;

            var ts = imp?["textureSettings"];
            bool sprite = type == 8;
            int filter = Int(ts, "filterMode", -1), aniso = Int(ts, "aniso", -1), wrapU = Int(ts, "wrapU", -1), wrapV = Int(ts, "wrapV", -1);
            var defWrap = sprite ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
            tex.filterMode = filter < 0 ? FilterMode.Bilinear : (FilterMode)filter;
            tex.anisoLevel = aniso < 0 ? 1 : aniso;
            tex.wrapModeU = wrapU < 0 ? defWrap : (TextureWrapMode)wrapU;
            tex.wrapModeV = wrapV < 0 ? defWrap : (TextureWrapMode)wrapV;
            tex.mipMapBias = ts?.GetFloat("mipBias", 0) ?? 0;
            tex.alphaIsTransparency = Int(imp, "alphaIsTransparency", 0) != 0;
            bool readable = Int(imp, "isReadable", 0) != 0;
            if (!readable) tex.Apply(false, true);   // keeps the CPU copy for upload; isReadable false like Unity

            if (sprite && guid != null) ImportSprites(guid, tex, imp, scale);
            return tex;
        }

        static void ImportSprites(string guid, Texture2D tex, YamlNode imp, float scale)
        {
            int mode = Int(imp, "spriteMode", 1);
            float ppu = (imp?.GetFloat("spritePixelsToUnits", 100) ?? 100) * scale;
            if (mode == 1)
            {
                var rect = new Rect(0, 0, tex.width, tex.height);
                var pivot = Pivot(Int(imp, "alignment", 0), imp?["spritePivot"]);
                var s = Sprite.CreateFromAsset(tex, rect, new Vector2(pivot.x * rect.width, pivot.y * rect.height), ppu, Border(imp?["spriteBorder"], scale), tex.name);
                AssetLoader.Register(guid, SpriteFileId, s);
                return;
            }
            if (mode != 2) return;
            var sprites = imp?["spriteSheet"]?["sprites"];
            if (sprites == null || !sprites.IsSequence) return;
            var idByName = SpriteIdsByName(imp);
            for (int i = 0; i < sprites.Count; i++)
            {
                var e = sprites[i];
                string name = e.GetString("name", tex.name + "_" + i);
                var rn = e["rect"];
                var rect = new Rect(rn.GetFloat("x") * scale, rn.GetFloat("y") * scale, rn.GetFloat("width") * scale, rn.GetFloat("height") * scale);
                var pivot = Pivot(e.GetInt("alignment", 0), e["pivot"]);
                var s = Sprite.CreateFromAsset(tex, rect, new Vector2(pivot.x * rect.width, pivot.y * rect.height), ppu, Border(e["border"], scale), name);
                long id = e.GetLong("internalID", 0);
                if (id == 0 && !idByName.TryGetValue(name, out id)) id = SpriteFileId + 2L * i;   // legacy numbering
                AssetLoader.Register(guid, id, s);
                if (i == 0 && !AssetLoader.TryGetCached(guid, SpriteFileId, out _)) AssetLoader.Register(guid, SpriteFileId, s);
            }
        }

        /// <summary>Sprite name → fileID from <c>internalIDToNameTable</c> (2019.3+) or <c>fileIDToRecycleName</c> (older).</summary>
        static Dictionary<string, long> SpriteIdsByName(YamlNode imp)
        {
            var d = new Dictionary<string, long>(StringComparer.Ordinal);
            var table = imp?["internalIDToNameTable"];
            if (table != null && table.IsSequence)
                for (int i = 0; i < table.Count; i++)
                {
                    var first = table[i]["first"];
                    string name = table[i].GetString("second", null);
                    if (first == null || name == null || !first.IsMapping || first.Count == 0) continue;
                    if (first.KeyAt(0) == "213") d[name] = first[0].ToLong(0);
                }
            var recycle = imp?["fileIDToRecycleName"];
            if (recycle != null && recycle.IsMapping)
                for (int i = 0; i < recycle.Count; i++)
                    if (long.TryParse(recycle.KeyAt(i), out long id) && id / 100000 == 213 && recycle[i].Value is string n) d[n] = id;
            return d;
        }

        /// <summary>Unity's SpriteAlignment: 0 centre, 1 top-left, 2 top, 3 top-right, 4 left, 5 right, 6 bottom-left,
        /// 7 bottom, 8 bottom-right, 9 custom (the pivot field).</summary>
        static Vector2 Pivot(int alignment, YamlNode custom) => alignment switch
        {
            1 => new Vector2(0, 1), 2 => new Vector2(0.5f, 1), 3 => new Vector2(1, 1),
            4 => new Vector2(0, 0.5f), 5 => new Vector2(1, 0.5f),
            6 => new Vector2(0, 0), 7 => new Vector2(0.5f, 0), 8 => new Vector2(1, 0),
            9 => new Vector2(custom?.GetFloat("x", 0.5f) ?? 0.5f, custom?.GetFloat("y", 0.5f) ?? 0.5f),
            _ => new Vector2(0.5f, 0.5f),
        };

        static Vector4 Border(YamlNode n, float scale) =>
            n == null ? Vector4.zero : new Vector4(n.GetFloat("x"), n.GetFloat("y"), n.GetFloat("z"), n.GetFloat("w")) * scale;

        static int Int(YamlNode n, string key, int fallback) => n != null ? n.GetInt(key, fallback) : fallback;

        /// <summary>Box-filters the texture to half size (the importer's max size).</summary>
        static void Halve(Texture2D tex)
        {
            int w = tex.width, h = tex.height, nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var src = tex.Pixels32;
            var dst = new Color32[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1), y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
                    Color32 a = src[y0 * w + x0], b = src[y0 * w + x1], c = src[y1 * w + x0], d = src[y1 * w + x1];
                    dst[y * nw + x] = new Color32((byte)((a.r + b.r + c.r + d.r + 2) / 4), (byte)((a.g + b.g + c.g + d.g + 2) / 4),
                                                  (byte)((a.b + b.b + c.b + d.b + 2) / 4), (byte)((a.a + b.a + c.a + d.a + 2) / 4));
                }
            tex.Reinitialize(nw, nh);
            tex.SetPixels32(dst);
            tex.Apply(false);
        }
    }
}
