using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    public enum VoiceMode { Off, PushToTalk, AlwaysListening }

    /// <summary>Something that turns speech into text. It raises <see cref="Heard"/> with partial text while someone
    /// speaks and once with the final text; the engine decides what the words mean.</summary>
    public interface IVoiceProvider
    {
        string Name { get; }
        /// <summary>Starts or stops listening (push-to-talk holds it on; always-listening leaves it on).</summary>
        void Listen(bool on);
        /// <summary>Called once a frame on the main thread; raise <see cref="Heard"/> from here.</summary>
        void Tick(float dt);
        event Action<string, bool> Heard;
    }

    /// <summary>
    /// Voice input, pluggable (M12): a provider (the stub below, or a real recogniser later) hears; what it hears goes
    /// down the same path as text typed into the command bar: <see cref="Submit"/> turns a sentence into a command
    /// (<see cref="Intents"/>) and runs it as "voice" (or "typed"). Push-to-talk listens while held; always-listening
    /// until turned off; <see cref="Listening"/> is what the indicator shows. No paid service is needed.
    /// </summary>
    public static class Voice
    {
        public static IVoiceProvider Provider { get; private set; }
        public static VoiceMode Mode { get; private set; } = VoiceMode.PushToTalk;
        public static bool Listening { get; private set; }
        /// <summary>What is being heard right now (partial), and the last sentence and its answer.</summary>
        public static string Partial, LastHeard, LastCommand, LastAnswer;
        /// <summary>(who, sentence, command, answer) after each submission.</summary>
        public static event Action<string, string, string, string> Answered;
        static bool hooked, held;

        public static void Use(IVoiceProvider p)
        {
            if (Provider != null) { Provider.Listen(false); Provider.Heard -= OnHeard; }
            Provider = p;
            if (p != null) p.Heard += OnHeard;
            if (!hooked) { hooked = true; PlayerLoop.EarlyUpdate += Tick; }
            Apply();
            Log.Info($"voice: {p?.Name ?? "none"} ({Mode})");
        }

        public static void SetMode(VoiceMode m) { Mode = m; held = false; Apply(); Log.Info("voice: " + m); }

        /// <summary>Push-to-talk: the key or button went down / up.</summary>
        public static void Talk(bool down) { if (Mode != VoiceMode.PushToTalk) return; held = down; Apply(); }

        static void Apply()
        {
            bool on = Provider != null && (Mode == VoiceMode.AlwaysListening || (Mode == VoiceMode.PushToTalk && held));
            if (on == Listening) return;
            Listening = on;
            if (!on) Partial = null;
            Provider?.Listen(on);
        }

        static void Tick() => Provider?.Tick(Time.unscaledDeltaTime);

        static void OnHeard(string text, bool final)
        {
            if (!final) { Partial = text; return; }
            Partial = null;
            Submit(text, "voice");
        }

        /// <summary>A sentence, spoken or typed, as a command run by <paramref name="who"/>. Returns the answer.</summary>
        public static string Submit(string sentence, string who = "typed")
        {
            LastHeard = sentence;
            var cmd = Intents.ToCommand(sentence);
            string answer;
            if (cmd != null) answer = Commands.Run(cmd, who);
            else if (Asks.Provider.Ready && sentence.IndexOf(' ') > 0) answer = $"asked {Asks.Provider.Name} (#{Asks.Post(sentence, who).Id})";   // something listens for asks: hand it on
            else answer = Commands.No + $"didn't understand \"{sentence}\"";
            LastCommand = cmd; LastAnswer = answer;
            if (cmd == null) Log.Info($"voice [{who}] \"{sentence}\" → not understood");
            Answered?.Invoke(who, sentence, cmd, answer);
            return answer;
        }
    }

    /// <summary>
    /// A stub provider for checks and demos: plays scripted phrases as if spoken, word by word, while it is listening
    /// (so push-to-talk and the indicator behave as with a real recogniser). Phrases queue with <see cref="Say"/>.
    /// </summary>
    public sealed class ScriptedVoice : IVoiceProvider
    {
        public string Name => "scripted phrases";
        public event Action<string, bool> Heard;
        readonly Queue<string> phrases = new Queue<string>();
        bool listening;
        string[] words;
        int word;
        float timer;
        public float SecondsPerWord = 0.12f;

        public void Say(string phrase) => phrases.Enqueue(phrase);
        public void Listen(bool on) { listening = on; if (!on) Finish(); }

        public void Tick(float dt)
        {
            if (!listening) return;
            if (words == null)
            {
                if (phrases.Count == 0) return;
                words = phrases.Dequeue().Split(' ', StringSplitOptions.RemoveEmptyEntries); word = 0; timer = 0;
            }
            timer += Math.Max(dt, 1f / 60f);
            while (timer >= SecondsPerWord && word < words.Length) { timer -= SecondsPerWord; word++; Heard?.Invoke(string.Join(" ", words, 0, word), false); }
            if (word >= words.Length && timer >= SecondsPerWord * 2) Finish();
        }

        void Finish()
        {
            if (words == null) return;
            var text = string.Join(" ", words, 0, Math.Max(word, 0));
            words = null;
            if (text.Length > 0) Heard?.Invoke(text, true);
        }
    }

    /// <summary>
    /// Everyday sentences as commands: "move it up 2 metres", "make the horse bigger", "turn it around", "select the
    /// horse", "set jump height on the player to 3", "checkpoint before lighting", "go back to before lighting", "what's
    /// near here", "undo that", "save". A sentence that already is a command passes through. A small fixed grammar —
    /// a language model can take this place later behind the same call.
    /// </summary>
    public static class Intents
    {
        static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        const string Obj = @"(?<obj>it|this|that|the selection|this one|that one|(?:the )?[\w ()'-]+?)";
        const string Num = @"(?<n>-?\d+(?:\.\d+)?|a|one|two|three|four|five|ten|half a)";

        static readonly (Regex re, Func<Match, string> make)[] rules =
        {
            (R(@"^(?:undo|undo that|take that back|no,? (?:go )?back|no,? undo(?: that)?|go back one)$"), m => "undo"),
            (R(@"^(?:redo|redo that)$"), m => "redo"),
            (R(@"^(?:open|load|go to|switch to) (?:the )?scene (?<s>[\w ()'-]+)$"), m => $"scene \"{m.Groups["s"].Value.Trim()}\""),
            (R(@"^(?:open|load|go to|switch to) the (?<s>[\w ()'-]+?) scene$"), m => $"scene \"{m.Groups["s"].Value.Trim()}\""),
            (R(@"^(?:make|create) a new scene(?: called (?<s>[\w ()'-]+))?$"), m => $"new-scene \"{(m.Groups["s"].Success ? m.Groups["s"].Value.Trim() : "New Scene")}\""),
            (R(@"^(?:save|save it|save everything|save all)$"), m => "save"),
            (R(@"^(?:select|pick|grab) " + Obj + "$"), m => $"select {O2(m)}"),
            (R(@"^(?:deselect|select nothing|clear the selection)$"), m => "select none"),
            (R(@"^(?:move|put|lift|raise|lower) " + Obj + @" (?<dir>up|down|left|right|forward|forwards|back|backward|backwards)(?: by)? " + Num + @"(?: ?(?:m|metres?|meters?))?$"), Move),
            (R(@"^(?:move|put|bring) " + Obj + @" (?:over )?(?<where>here|there)$"), m => $"move {O2(m)} to there"),
            (R(@"^(?:make|scale) " + Obj + @" (?<how>bigger|larger|smaller|twice as big|half the size|half as big)$"), m => $"scale {O2(m)} {Scale(m.Groups["how"].Value)}"),
            (R(@"^(?:turn|rotate|spin) " + Obj + @" around$"), m => $"turn {O2(m)} 180"),
            (R(@"^(?:turn|rotate) " + Obj + @" (?<lr>left|right)$"), m => $"turn {O2(m)} {(m.Groups["lr"].Value.ToLowerInvariant() == "left" ? -90 : 90)}"),
            (R(@"^(?:turn|rotate) " + Obj + @" (?:by )?" + Num + @" ?(?:degrees|°)$"), m => $"turn {O2(m)} {N(m)}"),
            (R(@"^(?:delete|remove|get rid of) " + Obj + "$"), m => $"delete {O2(m)}"),
            (R(@"^(?:copy|duplicate|clone) " + Obj + "$"), m => $"duplicate {O2(m)}"),
            (R(@"^(?:turn off|hide|disable|switch off) " + Obj + "$"), m => $"disable {O2(m)}"),
            (R(@"^(?:turn on|show|enable|switch on) " + Obj + "$"), m => $"enable {O2(m)}"),
            (R(@"^(?:call|name|rename) " + Obj + @" (?:to )?(?<name>[\w ()'-]+)$"), m => $"rename {O2(m)} \"{m.Groups["name"].Value.Trim()}\""),
            (R(@"^set (?:the )?(?<field>[\w ]+?) (?:of|on) " + Obj + @" to (?<v>.+)$"), m => $"set {O2(m)} {Field(m.Groups["field"].Value)} {m.Groups["v"].Value.Trim()}"),
            (R(@"^(?:make a |add a |mark a |save a )?checkpoint(?: called| named)? (?<name>.+)$"), m => $"checkpoint {m.Groups["name"].Value.Trim()}"),
            (R(@"^(?:go back to|back to|return to|restore) (?:the checkpoint )?(?<name>.+)$"), m => $"goto {m.Groups["name"].Value.Trim()}"),
            (R(@"^(?:revert|undo) (?:change |edit )?(?:number )?#?(?<id>\d+)$"), m => $"revert {m.Groups["id"].Value}"),
            (R(@"^what(?:'s| is) (?:near|around|close to) (?<where>here|there|me|it|this)\??$"), m => m.Groups["where"].Value is "it" or "this" ? "query near this 10" : "query near there 10"),
            (R(@"^what(?:'s| is) (?:this|that|selected)\??$"), m => "context"),
            (R(@"^(?:how(?:'s| is) the frame rate|how fast is it running|frame time)\??$"), m => "query frame"),
            (R(@"^(?:pause|pause the game|stop time)$"), m => "pause"),
            (R(@"^(?:play|resume|unpause|carry on)$"), m => "resume"),
        };

        static Regex R(string p) => new Regex(p, O);

        public static string ToCommand(string sentence)
        {
            if (string.IsNullOrWhiteSpace(sentence)) return null;
            var s = Regex.Replace(sentence.Trim().TrimEnd('.', '!'), @"\s+", " ");
            s = Regex.Replace(s, @"^(?:please |can you |could you |ok |okay |now |and )+", "", O);
            s = Regex.Replace(s, @"(?: please)$", "", O);
            var first = Commands.Split(s);
            foreach (var (re, make) in rules)
            {
                var m = re.Match(s);
                if (m.Success) return make(m);
            }
            return first.Count > 0 && Commands.Has(first[0]) ? s : null;
        }

        static string O2(Match m)
        {
            var o = m.Groups["obj"].Value.Trim();
            if (o.StartsWith("the ", StringComparison.OrdinalIgnoreCase)) o = o.Substring(4);
            o = o.ToLowerInvariant() is "it" or "this" or "that" or "selection" or "this one" or "that one" ? "this" : o;
            return o.Contains(' ') ? "\"" + o + "\"" : o;
        }

        static float N(Match m) => m.Groups["n"].Value.ToLowerInvariant() switch
        {
            "a" or "one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5, "ten" => 10, "half a" => 0.5f,
            var v => float.Parse(v, CultureInfo.InvariantCulture),
        };

        static string Move(Match m)
        {
            float n = N(m);
            var d = m.Groups["dir"].Value.ToLowerInvariant();
            // left / right / forward / back are the viewer's, flattened onto the ground
            var view = EditContext.ViewHook?.Invoke() ?? (Camera.main != null ? new Ray(Camera.main.transform.position, Camera.main.transform.forward) : new Ray(Vector3.zero, Vector3.forward));
            var fwd = Vector3.ProjectOnPlane(view.direction, Vector3.up);
            fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
            var right = Vector3.Cross(Vector3.up, fwd);
            Vector3 v = d switch
            {
                "up" => Vector3.up, "down" => Vector3.down, "left" => -right, "right" => right,
                "forward" or "forwards" => fwd, _ => -fwd,
            } * n;
            return string.Format(CultureInfo.InvariantCulture, "move {0} {1:0.###},{2:0.###},{3:0.###}", O2(m), v.x, v.y, v.z);
        }

        static string Scale(string how) => how.ToLowerInvariant() switch
        {
            "bigger" or "larger" => "1.25", "smaller" => "0.8", "twice as big" => "2", _ => "0.5",
        };

        /// <summary>"jump height" → "jumpHeight" (Unity's field naming).</summary>
        static string Field(string words)
        {
            var parts = words.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1) return parts[0];
            var s = parts[0].ToLowerInvariant();
            for (int i = 1; i < parts.Length; i++) s += char.ToUpperInvariant(parts[i][0]) + parts[i].Substring(1).ToLowerInvariant();
            return s;
        }
    }
}
