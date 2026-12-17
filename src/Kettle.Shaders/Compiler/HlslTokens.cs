using System.Collections.Generic;
using System.Text;

namespace Kettle.Shaders
{
    enum TokKind { Trivia, Ident, Number, String, Punct }

    struct HlslToken
    {
        public TokKind Kind;
        public int Start, Length;
    }

    /// <summary>Preprocessed HLSL as tokens, with edits (replace / insert before) applied on output.
    /// Whitespace, comments and directive lines are trivia tokens and survive untouched.</summary>
    sealed class HlslTokens
    {
        public readonly string Text;
        public readonly List<HlslToken> All = new();
        /// <summary>Indices into <see cref="All"/> of the non-trivia tokens.</summary>
        public readonly List<int> Sig = new();
        readonly Dictionary<int, string> replace = new();
        readonly Dictionary<int, string> before = new();

        public HlslTokens(string text)
        {
            Text = text;
            Lex();
        }

        public int Count => Sig.Count;
        public string this[int i] => i >= 0 && i < Sig.Count ? Str(Sig[i]) : "";
        public TokKind Kind(int i) => i >= 0 && i < Sig.Count ? All[Sig[i]].Kind : TokKind.Trivia;
        public bool IsIdent(int i) => Kind(i) == TokKind.Ident;
        public bool Is(int i, string s) => this[i] == s;

        string Str(int tokenIndex) { var t = All[tokenIndex]; return Text.Substring(t.Start, t.Length); }

        public void Replace(int i, string text) => replace[Sig[i]] = text;
        public void InsertBefore(int i, string text) => before[Sig[i]] = before.TryGetValue(Sig[i], out var b) ? b + text : text;
        public void InsertAfter(int i, string text)
        {
            string cur = replace.TryGetValue(Sig[i], out var r) ? r : this[i];
            replace[Sig[i]] = cur + text;
        }

        /// <summary>Remove significant tokens first..last; keeps line breaks and #line directives in between.</summary>
        public void Delete(int first, int last)
        {
            for (int t = Sig[first]; t <= Sig[last]; t++)
            {
                var tok = All[t];
                if (tok.Kind != TokKind.Trivia) { replace[t] = ""; continue; }
                string s = Str(t);
                if (s.TrimStart().StartsWith("#")) continue;
                int lines = 0;
                foreach (char c in s) if (c == '\n') lines++;
                replace[t] = lines > 0 ? new string('\n', lines) : " ";
            }
        }

        /// <summary>Source text of significant tokens first..last joined by single spaces.</summary>
        public string Join(int first, int last)
        {
            var sb = new StringBuilder();
            for (int i = first; i <= last; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(this[i]);
            }
            return sb.ToString();
        }

        /// <summary>Index of the token closing the bracket at <paramref name="open"/> ( ( [ { ).</summary>
        public int Match(int open)
        {
            string o = this[open];
            string c = o == "(" ? ")" : o == "[" ? "]" : o == "{" ? "}" : o == "<" ? ">" : null;
            int depth = 0;
            for (int i = open; i < Count; i++)
            {
                if (this[i] == o) depth++;
                else if (this[i] == c && --depth == 0) return i;
            }
            return Count - 1;
        }

        public string Emit()
        {
            var sb = new StringBuilder(Text.Length + 1024);
            for (int t = 0; t < All.Count; t++)
            {
                if (before.TryGetValue(t, out var b)) sb.Append(b);
                if (replace.TryGetValue(t, out var r)) sb.Append(r);
                else sb.Append(Text, All[t].Start, All[t].Length);
            }
            return sb.ToString();
        }

        void Lex()
        {
            string s = Text;
            int i = 0;
            bool lineStart = true;
            while (i < s.Length)
            {
                int start = i;
                char c = s[i];
                if (c == '\n') { i++; lineStart = true; Add(TokKind.Trivia, start, i); continue; }
                if (char.IsWhiteSpace(c)) { while (i < s.Length && s[i] != '\n' && char.IsWhiteSpace(s[i])) i++; Add(TokKind.Trivia, start, i); continue; }
                if (c == '#' && lineStart)
                {
                    // a directive line (#line N "file", #pragma ...), with \ continuations
                    while (i < s.Length && s[i] != '\n') { if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] == '\n') i++; i++; }
                    Add(TokKind.Trivia, start, i); continue;
                }
                lineStart = false;
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; Add(TokKind.Trivia, start, i); continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/')) i++;
                    i = System.Math.Min(s.Length, i + 2);
                    Add(TokKind.Trivia, start, i); continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    Add(TokKind.Ident, start, i); continue;
                }
                if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                {
                    while (i < s.Length)
                    {
                        char d = s[i];
                        if (char.IsLetterOrDigit(d) || d == '.' || d == '_') { i++; continue; }
                        if ((d == '-' || d == '+') && (s[i - 1] == 'e' || s[i - 1] == 'E')) { i++; continue; }
                        break;
                    }
                    Add(TokKind.Number, start, i); continue;
                }
                if (c == '"')
                {
                    i++;
                    while (i < s.Length && s[i] != '"' && s[i] != '\n') { if (s[i] == '\\') i++; i++; }
                    i = System.Math.Min(s.Length, i + 1);
                    Add(TokKind.String, start, i); continue;
                }
                i++;
                Add(TokKind.Punct, start, i);
            }
        }

        void Add(TokKind kind, int start, int end)
        {
            if (kind != TokKind.Trivia) Sig.Add(All.Count);
            All.Add(new HlslToken { Kind = kind, Start = start, Length = end - start });
        }
    }
}
