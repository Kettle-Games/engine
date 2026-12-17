using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Kettle.Shaders
{
    /// <summary>Parses ShaderLab (.shader) files: properties, subshaders, passes, render state,
    /// program blocks and their #pragmas. Program code itself is left as text.</summary>
    public static class ShaderLab
    {
        public static ShaderAsset ParseFile(string path)
        {
            path = Path.GetFullPath(path);
            return Parse(File.ReadAllText(path), path);
        }

        public static ShaderAsset Parse(string text, string path)
        {
            var p = new Parser(text, path);
            return p.ParseShader();
        }

        enum TokKind { Word, String, Punct, Block, End }

        struct Token
        {
            public TokKind Kind;
            public string Text;     // word, string contents, punct char; block keyword
            public string Content;  // program blocks: the code
            public int Line;        // 1-based line of the token (blocks: of the keyword)
            public override string ToString() => Kind + ":" + Text;
        }

        sealed class Parser
        {
            readonly List<Token> tokens = new();
            readonly string path;
            int pos;
            ShaderAsset shader;

            // Include blocks with their scope, resolved onto passes at the end.
            readonly List<(SubShader scope, ProgramKind kind, string code)> includeBlocks = new();
            readonly List<(SubShader scope, ShaderPass pass)> programPasses = new();

            public Parser(string text, string path)
            {
                this.path = path.Replace('\\', '/');
                Lex(text);
            }

            // ---- lexer ------------------------------------------------------------

            static readonly string[] BlockStarts = { "HLSLPROGRAM", "CGPROGRAM", "HLSLINCLUDE", "CGINCLUDE", "GLSLPROGRAM", "GLSLINCLUDE" };

            void Lex(string s)
            {
                int i = 0, line = 1;
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == '\n') { line++; i++; continue; }
                    if (char.IsWhiteSpace(c)) { i++; continue; }
                    if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                    if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                    {
                        i += 2;
                        while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/')) { if (s[i] == '\n') line++; i++; }
                        i += 2; continue;
                    }
                    if (c == '"')
                    {
                        int start = ++i;
                        while (i < s.Length && s[i] != '"') { if (s[i] == '\n') line++; i++; }
                        tokens.Add(new Token { Kind = TokKind.String, Text = s.Substring(start, i - start), Line = line });
                        i++; continue;
                    }
                    bool signedNumber = (c == '-' || c == '+') && i + 1 < s.Length && (char.IsDigit(s[i + 1]) || s[i + 1] == '.');
                    if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || signedNumber)
                    {
                        int start = i++;
                        while (i < s.Length)
                        {
                            char d = s[i];
                            if (char.IsLetterOrDigit(d) || d == '_' || d == '.') { i++; continue; }
                            // exponent sign in a number: 1e-5
                            if ((d == '-' || d == '+') && (s[i - 1] == 'e' || s[i - 1] == 'E') && (char.IsDigit(s[start]) || signedNumber)) { i++; continue; }
                            break;
                        }
                        string word = s.Substring(start, i - start);
                        if (Array.IndexOf(BlockStarts, word) >= 0)
                        {
                            string end = word.StartsWith("HLSL") ? "ENDHLSL" : word.StartsWith("CG") ? "ENDCG" : "ENDGLSL";
                            int endAt = FindWord(s, end, i);
                            if (endAt < 0) endAt = s.Length;
                            string content = s.Substring(i, endAt - i);
                            tokens.Add(new Token { Kind = TokKind.Block, Text = word, Content = content, Line = line });
                            foreach (char ch in content) if (ch == '\n') line++;
                            i = Math.Min(s.Length, endAt + end.Length);
                            continue;
                        }
                        tokens.Add(new Token { Kind = TokKind.Word, Text = word, Line = line });
                        continue;
                    }
                    tokens.Add(new Token { Kind = TokKind.Punct, Text = c.ToString(), Line = line });
                    i++;
                }
                tokens.Add(new Token { Kind = TokKind.End, Text = "", Line = line });
            }

            static int FindWord(string s, string word, int from)
            {
                while (true)
                {
                    int at = s.IndexOf(word, from, StringComparison.Ordinal);
                    if (at < 0) return -1;
                    bool startOk = at == 0 || !(char.IsLetterOrDigit(s[at - 1]) || s[at - 1] == '_');
                    int after = at + word.Length;
                    bool endOk = after >= s.Length || !(char.IsLetterOrDigit(s[after]) || s[after] == '_');
                    if (startOk && endOk) return at;
                    from = at + 1;
                }
            }

            // ---- token helpers ------------------------------------------------------

            Token Peek(int ahead = 0) => tokens[Math.Min(pos + ahead, tokens.Count - 1)];
            Token Next() => tokens[Math.Min(pos++, tokens.Count - 1)];
            bool IsPunct(Token t, string p) => t.Kind == TokKind.Punct && t.Text == p;
            bool IsWord(Token t, string w) => t.Kind == TokKind.Word && string.Equals(t.Text, w, StringComparison.OrdinalIgnoreCase);

            void Expect(string punct)
            {
                var t = Next();
                if (!IsPunct(t, punct)) throw Error(t, $"expected '{punct}', found '{t.Text}'");
            }

            Exception Error(Token t, string msg) => new FormatException($"{path}({t.Line}): {msg}");

            /// <summary>Skip a balanced { ... } starting at the current '{'.</summary>
            void SkipBlock()
            {
                if (!IsPunct(Peek(), "{")) return;
                int depth = 0;
                do
                {
                    var t = Next();
                    if (t.Kind == TokKind.End) return;
                    if (IsPunct(t, "{")) depth++;
                    else if (IsPunct(t, "}")) depth--;
                } while (depth > 0);
            }

            /// <summary>Skip an unknown command: its block if one follows, else the rest of its line.</summary>
            void SkipCommand(Token command)
            {
                while (true)
                {
                    var t = Peek();
                    if (t.Kind == TokKind.End || IsPunct(t, "}")) return;
                    if (IsPunct(t, "{")) { SkipBlock(); return; }
                    if (t.Line != command.Line) return;
                    Next();
                }
            }

            // ---- shader -------------------------------------------------------------

            public ShaderAsset ParseShader()
            {
                shader = new ShaderAsset { Path = path };
                var t = Next();
                if (!IsWord(t, "Shader")) throw Error(t, "expected 'Shader'");
                var name = Next();
                if (name.Kind != TokKind.String) throw Error(name, "expected the shader's name");
                shader.Name = name.Text;
                Expect("{");
                ParseShaderBody(new RenderState());
                ResolveIncludeBlocks();
                return shader;
            }

            void ParseShaderBody(RenderState categoryState)
            {
                while (true)
                {
                    var t = Next();
                    if (t.Kind == TokKind.End || IsPunct(t, "}")) return;
                    if (t.Kind == TokKind.Block) { AddIncludeBlock(null, t); continue; }
                    if (t.Kind != TokKind.Word) continue;
                    switch (t.Text.ToLowerInvariant())
                    {
                        case "properties": ParseProperties(); break;
                        case "subshader": ParseSubShader(categoryState); break;
                        case "category":
                        {
                            Expect("{");
                            var st = new RenderState();
                            ParseShaderBody(st);
                            break;
                        }
                        case "fallback":
                        {
                            var v = Next();
                            shader.Fallback = v.Text;
                            if (IsPunct(Peek(), ",")) { Next(); Next(); }
                            break;
                        }
                        case "customeditor": shader.CustomEditor = Next().Text; break;
                        case "customeditorforrenderpipeline": Next(); Next(); break;
                        case "dependency":
                        {
                            var k = Next(); Expect("="); var v = Next();
                            shader.Dependencies[k.Text] = v.Text;
                            break;
                        }
                        default:
                            if (!TryStateCommand(t, categoryState)) SkipCommand(t);
                            break;
                    }
                }
            }

            // ---- properties ---------------------------------------------------------

            void ParseProperties()
            {
                Expect("{");
                var attrs = new List<string>();
                while (true)
                {
                    var t = Peek();
                    if (t.Kind == TokKind.End) return;
                    if (IsPunct(t, "}")) { Next(); return; }
                    if (IsPunct(t, "["))
                    {
                        Next();
                        var sb = new StringBuilder();
                        int depth = 0;
                        while (true)
                        {
                            var a = Next();
                            if (a.Kind == TokKind.End) break;
                            if (IsPunct(a, "]") && depth == 0) break;
                            if (IsPunct(a, "(")) depth++;
                            if (IsPunct(a, ")")) depth--;
                            sb.Append(a.Kind == TokKind.String ? "\"" + a.Text + "\"" : a.Text);
                        }
                        attrs.Add(sb.ToString());
                        continue;
                    }
                    if (t.Kind != TokKind.Word) { Next(); continue; }
                    var prop = ParseProperty();
                    prop.Attributes.AddRange(attrs);
                    attrs.Clear();
                    shader.Properties.Add(prop);
                }
            }

            ShaderProperty ParseProperty()
            {
                var prop = new ShaderProperty { Name = Next().Text };
                Expect("(");
                prop.Label = Next().Text;
                Expect(",");
                var type = Next();
                switch (type.Text.ToLowerInvariant())
                {
                    case "float": prop.Type = ShaderPropertyType.Float; break;
                    case "int": case "integer": prop.Type = ShaderPropertyType.Int; break;
                    case "color": prop.Type = ShaderPropertyType.Color; break;
                    case "vector": prop.Type = ShaderPropertyType.Vector; break;
                    case "range":
                        prop.Type = ShaderPropertyType.Range;
                        Expect("("); prop.RangeMin = Float(Next()); Expect(","); prop.RangeMax = Float(Next()); Expect(")");
                        break;
                    case "2d": prop.Type = ShaderPropertyType.Texture; prop.Dimension = TextureDimension.Tex2D; break;
                    case "3d": prop.Type = ShaderPropertyType.Texture; prop.Dimension = TextureDimension.Tex3D; break;
                    case "cube": prop.Type = ShaderPropertyType.Texture; prop.Dimension = TextureDimension.Cube; break;
                    case "2darray": prop.Type = ShaderPropertyType.Texture; prop.Dimension = TextureDimension.Tex2DArray; break;
                    case "cubearray": prop.Type = ShaderPropertyType.Texture; prop.Dimension = TextureDimension.CubeArray; break;
                    case "any": prop.Type = ShaderPropertyType.Texture; prop.Dimension = TextureDimension.Any; break;
                    default: throw Error(type, $"unknown property type '{type.Text}'");
                }
                Expect(")");
                Expect("=");
                var v = Next();
                if (prop.Type == ShaderPropertyType.Texture)
                {
                    prop.DefaultTexture = v.Text;
                    if (IsPunct(Peek(), "{")) SkipBlock();
                }
                else if (IsPunct(v, "("))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        var n = Next();
                        if (IsPunct(n, ")")) break;
                        prop.DefaultVector[i] = Float(n);
                        if (IsPunct(Peek(), ",")) Next();
                        if (i == 3 && IsPunct(Peek(), ")")) Next();
                    }
                }
                else prop.DefaultVector[0] = Float(v);
                return prop;
            }

            float Float(Token t)
            {
                if (float.TryParse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) return f;
                throw Error(t, $"expected a number, found '{t.Text}'");
            }

            // ---- subshader / pass ------------------------------------------------------

            void ParseSubShader(RenderState outer)
            {
                var sub = new SubShader();
                sub.State = new RenderState().Over(outer);
                shader.SubShaders.Add(sub);
                Expect("{");
                while (true)
                {
                    var t = Next();
                    if (t.Kind == TokKind.End || IsPunct(t, "}")) return;
                    if (t.Kind == TokKind.Block)
                    {
                        if (t.Text.EndsWith("INCLUDE")) AddIncludeBlock(sub, t);
                        else
                        {
                            // A program outside any Pass is a surface shader (Unity generates its passes).
                            string why = t.Content.Contains("#pragma surface") ? "surface shader (#pragma surface)" : "program outside a Pass";
                            sub.Passes.Add(new ShaderPass { Name = "(surface)", Unsupported = why });
                            shader.Warnings.Add($"SubShader {shader.SubShaders.Count - 1}: {why} is not supported");
                        }
                        continue;
                    }
                    if (t.Kind != TokKind.Word) continue;
                    switch (t.Text.ToLowerInvariant())
                    {
                        case "tags": ParseTags(sub.Tags); break;
                        case "lod": sub.Lod = (int)Float(Next()); break;
                        case "pass": sub.Passes.Add(ParsePass(sub)); break;
                        case "usepass": sub.Passes.Add(new ShaderPass { UsePass = Next().Text }); break;
                        case "grabpass": SkipBlock(); sub.Passes.Add(new ShaderPass { IsGrabPass = true, Unsupported = "GrabPass" }); break;
                        default:
                            if (!TryStateCommand(t, sub.State)) SkipCommand(t);
                            break;
                    }
                }
            }

            ShaderPass ParsePass(SubShader sub)
            {
                var pass = new ShaderPass();
                var own = new RenderState();
                Expect("{");
                while (true)
                {
                    var t = Next();
                    if (t.Kind == TokKind.End || IsPunct(t, "}")) break;
                    if (t.Kind == TokKind.Block)
                    {
                        if (t.Text.EndsWith("INCLUDE")) { AddIncludeBlock(sub, t); continue; }
                        if (t.Text.StartsWith("GLSL")) { pass.Unsupported = "GLSLPROGRAM"; continue; }
                        pass.Kind = t.Text.StartsWith("CG") ? ProgramKind.Cg : ProgramKind.Hlsl;
                        pass.ProgramSource = LineDirective(t.Line) + t.Content;
                        programPasses.Add((sub, pass));
                        continue;
                    }
                    if (t.Kind != TokKind.Word) continue;
                    switch (t.Text.ToLowerInvariant())
                    {
                        case "name": pass.Name = Next().Text; break;
                        case "tags": ParseTags(pass.Tags); break;
                        default:
                            if (!TryStateCommand(t, own)) SkipCommand(t);
                            break;
                    }
                }
                pass.State = sub.State.Over(own);
                return pass;
            }

            string LineDirective(int line) => $"#line {line} \"{path}\"\n";

            void AddIncludeBlock(SubShader scope, Token t)
            {
                if (!t.Text.EndsWith("INCLUDE") || t.Text.StartsWith("GLSL")) return;
                var kind = t.Text.StartsWith("CG") ? ProgramKind.Cg : ProgramKind.Hlsl;
                includeBlocks.Add((scope, kind, LineDirective(t.Line) + t.Content));
            }

            void ResolveIncludeBlocks()
            {
                foreach (var (scope, pass) in programPasses)
                {
                    foreach (var b in includeBlocks)
                        if ((b.scope == null || b.scope == scope) && b.kind == pass.Kind) pass.IncludeBlocks.Add(b.code);
                    Pragmas.Read(pass, shader);
                }
            }

            void ParseTags(Dictionary<string, string> tags)
            {
                Expect("{");
                while (true)
                {
                    var t = Next();
                    if (t.Kind == TokKind.End || IsPunct(t, "}")) return;
                    if (t.Kind != TokKind.String) continue;
                    if (IsPunct(Peek(), "=")) { Next(); tags[t.Text] = Next().Text; }
                }
            }

            // ---- render state -----------------------------------------------------------

            StateValue Value()
            {
                var t = Next();
                if (IsPunct(t, "["))
                {
                    var name = Next();
                    Expect("]");
                    return StateValue.Prop(name.Text);
                }
                return StateValue.Lit(t.Text);
            }

            static bool IsNumber(string s) => s.Length > 0 && (char.IsDigit(s[0]) || s[0] == '-');

            bool TryStateCommand(Token t, RenderState s)
            {
                switch (t.Text.ToLowerInvariant())
                {
                    case "cull": s.Cull = Value(); return true;
                    case "zwrite": s.ZWrite = Value(); return true;
                    case "ztest": s.ZTest = Value(); return true;
                    case "zclip": s.ZClip = Value(); return true;
                    case "alphatomask": s.AlphaToMask = Value(); return true;
                    case "colormask":
                        s.ColorMask = Value();
                        if (Peek().Line == t.Line && Peek().Kind == TokKind.Word && IsNumber(Peek().Text)) Next(); // render target index
                        return true;
                    case "offset":
                        s.OffsetFactor = Value();
                        if (IsPunct(Peek(), ",")) Next();
                        s.OffsetUnits = Value();
                        return true;
                    case "blend":
                    {
                        var first = Value();
                        if (first.Property == null && string.Equals(first.Literal, "Off", StringComparison.OrdinalIgnoreCase))
                        {
                            s.BlendSrcRgb = first; s.BlendDstRgb = s.BlendSrcAlpha = s.BlendDstAlpha = null;
                            return true;
                        }
                        if (first.Property == null && IsNumber(first.Literal)) first = Value(); // render target index
                        if (first.Property == null && string.Equals(first.Literal, "Off", StringComparison.OrdinalIgnoreCase)) { s.BlendSrcRgb = first; return true; }
                        s.BlendSrcRgb = first;
                        s.BlendDstRgb = Value();
                        s.BlendSrcAlpha = s.BlendDstAlpha = null;
                        if (IsPunct(Peek(), ",")) { Next(); s.BlendSrcAlpha = Value(); s.BlendDstAlpha = Value(); }
                        return true;
                    }
                    case "blendop":
                        s.BlendOpRgb = Value();
                        s.BlendOpAlpha = null;
                        if (IsPunct(Peek(), ",")) { Next(); s.BlendOpAlpha = Value(); }
                        return true;
                    case "stencil": s.Stencil = ParseStencil(); return true;
                    case "lighting": case "separatespecular": case "conservative": case "colormaterial":
                        Value(); return true; // legacy / unsupported, single value
                    default: return false;
                }
            }

            StencilState ParseStencil()
            {
                var st = new StencilState();
                Expect("{");
                while (true)
                {
                    var t = Next();
                    if (t.Kind == TokKind.End || IsPunct(t, "}")) return st;
                    if (t.Kind != TokKind.Word) continue;
                    var v = Value();
                    switch (t.Text.ToLowerInvariant())
                    {
                        case "ref": st.Ref = v; break;
                        case "readmask": st.ReadMask = v; break;
                        case "writemask": st.WriteMask = v; break;
                        case "comp": st.Comp = v; break;
                        case "pass": st.Pass = v; break;
                        case "fail": st.Fail = v; break;
                        case "zfail": st.ZFail = v; break;
                        case "compfront": st.CompFront = v; break;
                        case "passfront": st.PassFront = v; break;
                        case "failfront": st.FailFront = v; break;
                        case "zfailfront": st.ZFailFront = v; break;
                        case "compback": st.CompBack = v; break;
                        case "passback": st.PassBack = v; break;
                        case "failback": st.FailBack = v; break;
                        case "zfailback": st.ZFailBack = v; break;
                    }
                }
            }
        }
    }
}
