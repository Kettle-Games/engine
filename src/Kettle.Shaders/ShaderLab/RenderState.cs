using System;
using System.Globalization;

namespace Kettle.Shaders
{
    /// <summary>One render-state value as written: a literal ("Back", "One", "4") or a property
    /// reference ("[_Cull]" → Property = "_Cull"), resolved against the material at draw time.</summary>
    public sealed class StateValue
    {
        public string Literal;
        public string Property;

        public static StateValue Lit(string text) => new StateValue { Literal = text };
        public static StateValue Prop(string name) => new StateValue { Property = name };
        public override string ToString() => Property != null ? "[" + Property + "]" : Literal;
    }

    /// <summary>Render state as written in the .shader (property references unresolved).
    /// Null fields were not written; <see cref="Over"/> layers a pass over its SubShader.</summary>
    public sealed class RenderState
    {
        public StateValue Cull, ZWrite, ZTest, ZClip, AlphaToMask, ColorMask, OffsetFactor, OffsetUnits;
        /// <summary>Blend: "Off" in SrcRgb alone, or the four factors (alpha ones copy rgb when not written).</summary>
        public StateValue BlendSrcRgb, BlendDstRgb, BlendSrcAlpha, BlendDstAlpha, BlendOpRgb, BlendOpAlpha;
        public StencilState Stencil;

        /// <summary>This state with <paramref name="pass"/>'s written values on top.</summary>
        public RenderState Over(RenderState pass)
        {
            var r = (RenderState)MemberwiseClone();
            if (pass.Cull != null) r.Cull = pass.Cull;
            if (pass.ZWrite != null) r.ZWrite = pass.ZWrite;
            if (pass.ZTest != null) r.ZTest = pass.ZTest;
            if (pass.ZClip != null) r.ZClip = pass.ZClip;
            if (pass.AlphaToMask != null) r.AlphaToMask = pass.AlphaToMask;
            if (pass.ColorMask != null) r.ColorMask = pass.ColorMask;
            if (pass.OffsetFactor != null) { r.OffsetFactor = pass.OffsetFactor; r.OffsetUnits = pass.OffsetUnits; }
            if (pass.BlendSrcRgb != null)
            {
                r.BlendSrcRgb = pass.BlendSrcRgb; r.BlendDstRgb = pass.BlendDstRgb;
                r.BlendSrcAlpha = pass.BlendSrcAlpha; r.BlendDstAlpha = pass.BlendDstAlpha;
            }
            if (pass.BlendOpRgb != null) { r.BlendOpRgb = pass.BlendOpRgb; r.BlendOpAlpha = pass.BlendOpAlpha; }
            if (pass.Stencil != null) r.Stencil = pass.Stencil;
            return r;
        }

        /// <summary>Resolve every value: literals by name, property references through
        /// <paramref name="getFloat"/> (material float, then global; null = unknown → Unity's default).</summary>
        public ResolvedRenderState Resolve(Func<string, float?> getFloat)
        {
            var s = new ResolvedRenderState();
            s.Cull = (CullMode)Num(Cull, getFloat, (int)CullMode.Back, ParseCull);
            s.ZWrite = Num(ZWrite, getFloat, 1, ParseOnOff) != 0;
            s.ZTest = (CompareFunction)Num(ZTest, getFloat, (int)CompareFunction.LessEqual, ParseCompare);
            s.ZClip = Num(ZClip, getFloat, 1, ParseOnOff) != 0;
            s.AlphaToMask = Num(AlphaToMask, getFloat, 0, ParseOnOff) != 0;
            s.ColorMask = (ColorWriteMask)Num(ColorMask, getFloat, 15, ParseColorMask);
            s.OffsetFactor = NumF(OffsetFactor, getFloat, 0);
            s.OffsetUnits = NumF(OffsetUnits, getFloat, 0);
            bool off = BlendSrcRgb == null || (BlendSrcRgb.Property == null && string.Equals(BlendSrcRgb.Literal, "Off", StringComparison.OrdinalIgnoreCase));
            s.BlendEnabled = !off;
            if (!off)
            {
                s.SrcRgb = (BlendMode)Num(BlendSrcRgb, getFloat, 1, ParseBlend);
                s.DstRgb = (BlendMode)Num(BlendDstRgb, getFloat, 0, ParseBlend);
                s.SrcAlpha = BlendSrcAlpha != null ? (BlendMode)Num(BlendSrcAlpha, getFloat, 1, ParseBlend) : s.SrcRgb;
                s.DstAlpha = BlendDstAlpha != null ? (BlendMode)Num(BlendDstAlpha, getFloat, 0, ParseBlend) : s.DstRgb;
                // Unity: One/Zero blend is the same as no blending.
                if (s.SrcRgb == BlendMode.One && s.DstRgb == BlendMode.Zero && s.SrcAlpha == BlendMode.One && s.DstAlpha == BlendMode.Zero
                    && BlendOpRgb == null) s.BlendEnabled = false;
            }
            s.OpRgb = (BlendOp)Num(BlendOpRgb, getFloat, 0, ParseBlendOp);
            s.OpAlpha = BlendOpAlpha != null ? (BlendOp)Num(BlendOpAlpha, getFloat, 0, ParseBlendOp) : s.OpRgb;
            if (Stencil != null)
            {
                var st = Stencil;
                s.StencilEnabled = true;
                s.StencilRef = Num(st.Ref, getFloat, 0, null);
                s.StencilReadMask = Num(st.ReadMask, getFloat, 255, null);
                s.StencilWriteMask = Num(st.WriteMask, getFloat, 255, null);
                s.StencilFront = Face(st.CompFront ?? st.Comp, st.PassFront ?? st.Pass, st.FailFront ?? st.Fail, st.ZFailFront ?? st.ZFail, getFloat);
                s.StencilBack = Face(st.CompBack ?? st.Comp, st.PassBack ?? st.Pass, st.FailBack ?? st.Fail, st.ZFailBack ?? st.ZFail, getFloat);
                // Comp Disabled (0) from a property turns the stencil test off (Unity UI does this).
                if (s.StencilFront.Comp == CompareFunction.Disabled && s.StencilBack.Comp == CompareFunction.Disabled) s.StencilEnabled = false;
            }
            return s;
        }

        static StencilFace Face(StateValue comp, StateValue pass, StateValue fail, StateValue zfail, Func<string, float?> getFloat) => new StencilFace
        {
            Comp = (CompareFunction)Num(comp, getFloat, (int)CompareFunction.Always, ParseCompare),
            Pass = (StencilOp)Num(pass, getFloat, 0, ParseStencilOp),
            Fail = (StencilOp)Num(fail, getFloat, 0, ParseStencilOp),
            ZFail = (StencilOp)Num(zfail, getFloat, 0, ParseStencilOp),
        };

        static int Num(StateValue v, Func<string, float?> getFloat, int fallback, Func<string, int?> parse)
        {
            if (v == null) return fallback;
            if (v.Property != null) { var f = getFloat?.Invoke(v.Property); return f.HasValue ? (int)f.Value : fallback; }
            if (parse != null) { var p = parse(v.Literal); if (p.HasValue) return p.Value; }
            return int.TryParse(v.Literal, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;
        }

        static float NumF(StateValue v, Func<string, float?> getFloat, float fallback)
        {
            if (v == null) return fallback;
            if (v.Property != null) return getFloat?.Invoke(v.Property) ?? fallback;
            return float.TryParse(v.Literal, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : fallback;
        }

        static int? ParseOnOff(string s) => s.ToLowerInvariant() switch { "on" => 1, "true" => 1, "off" => 0, "false" => 0, _ => null };
        static int? ParseCull(string s) => s.ToLowerInvariant() switch { "off" => 0, "front" => 1, "back" => 2, _ => null };
        static int? ParseCompare(string s) => s.ToLowerInvariant() switch
        {
            "disabled" => 0, "never" => 1, "less" => 2, "equal" => 3, "lequal" => 4, "lessequal" => 4, "greater" => 5,
            "notequal" => 6, "gequal" => 7, "greaterequal" => 7, "always" => 8, "off" => 8, _ => null
        };
        static int? ParseBlend(string s) => s.ToLowerInvariant() switch
        {
            "zero" => 0, "one" => 1, "dstcolor" => 2, "srccolor" => 3, "oneminusdstcolor" => 4, "srcalpha" => 5,
            "oneminussrccolor" => 6, "dstalpha" => 7, "oneminusdstalpha" => 8, "srcalphasaturate" => 9, "oneminussrcalpha" => 10, _ => null
        };
        static int? ParseBlendOp(string s) => s.ToLowerInvariant() switch
        {
            "add" => 0, "sub" => 1, "subtract" => 1, "revsub" => 2, "reversesubtract" => 2, "min" => 3, "max" => 4, _ => null
        };
        static int? ParseStencilOp(string s) => s.ToLowerInvariant() switch
        {
            "keep" => 0, "zero" => 1, "replace" => 2, "incrsat" => 3, "incrementsaturate" => 3, "decrsat" => 4, "decrementsaturate" => 4,
            "invert" => 5, "incrwrap" => 6, "incrementwrap" => 6, "decrwrap" => 7, "decrementwrap" => 7, _ => null
        };
        static int? ParseColorMask(string s)
        {
            if (s == "0") return 0;
            int m = 0;
            foreach (char c in s.ToUpperInvariant())
            {
                if (c == 'R') m |= 8; else if (c == 'G') m |= 4; else if (c == 'B') m |= 2; else if (c == 'A') m |= 1;
                else return null;
            }
            return m;
        }
    }

    public sealed class StencilState
    {
        public StateValue Ref, ReadMask, WriteMask, Comp, Pass, Fail, ZFail;
        public StateValue CompFront, PassFront, FailFront, ZFailFront, CompBack, PassBack, FailBack, ZFailBack;
    }

    // Enum values are Unity's (UnityEngine.Rendering), so a material float maps straight across.
    public enum CullMode { Off = 0, Front = 1, Back = 2 }
    public enum CompareFunction { Disabled = 0, Never = 1, Less = 2, Equal = 3, LessEqual = 4, Greater = 5, NotEqual = 6, GreaterEqual = 7, Always = 8 }
    public enum BlendMode { Zero = 0, One = 1, DstColor = 2, SrcColor = 3, OneMinusDstColor = 4, SrcAlpha = 5, OneMinusSrcColor = 6, DstAlpha = 7, OneMinusDstAlpha = 8, SrcAlphaSaturate = 9, OneMinusSrcAlpha = 10 }
    public enum BlendOp { Add = 0, Subtract = 1, ReverseSubtract = 2, Min = 3, Max = 4 }
    public enum StencilOp { Keep = 0, Zero = 1, Replace = 2, IncrementSaturate = 3, DecrementSaturate = 4, Invert = 5, IncrementWrap = 6, DecrementWrap = 7 }
    [Flags] public enum ColorWriteMask { None = 0, A = 1, B = 2, G = 4, R = 8, All = 15 }

    public struct StencilFace { public CompareFunction Comp; public StencilOp Pass, Fail, ZFail; }

    /// <summary>Render state with every value known. ZTest is as written (LessEqual etc.): with the
    /// reversed-Z depth the includes assume, the renderer swaps Less↔Greater / LessEqual↔GreaterEqual.</summary>
    public sealed class ResolvedRenderState
    {
        public CullMode Cull;
        public bool ZWrite, ZClip, AlphaToMask, BlendEnabled, StencilEnabled;
        public CompareFunction ZTest;
        public ColorWriteMask ColorMask;
        public float OffsetFactor, OffsetUnits;
        public BlendMode SrcRgb, DstRgb, SrcAlpha, DstAlpha;
        public BlendOp OpRgb, OpAlpha;
        public int StencilRef, StencilReadMask, StencilWriteMask;
        public StencilFace StencilFront, StencilBack;
    }
}
