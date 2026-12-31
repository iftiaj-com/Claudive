using System.Text;
using System.Text.RegularExpressions;

namespace Claudive.Core.Voice;

public enum VoiceActionKind
{
    None, Command, Stop, ConfirmYes, ConfirmNo, Resume, WakeOnly,
    /// <summary>"Go to sleep": the wake window closes.</summary>
    Sleep,
    /// <summary>A command for Claudive itself, handled on this PC. Text is its key, such as "shrink" or "model:claude-opus-5-6".</summary>
    AppCommand,
    DictationStart, DictationEnd,
    /// <summary>Text to type into the app that has the keyboard.</summary>
    Dictate,
    /// <summary>A key during dictation: "send" (Enter, then dictation ends), "newline" or "undo".</summary>
    DictateKey,
}

public sealed record VoiceAction(VoiceActionKind Kind, string Text = "")
{
    public static VoiceAction None { get; } = new(VoiceActionKind.None);
}

/// <summary>
/// Decides what a heard sentence means: a request for Claude, "stop", an answer to a confirm
/// prompt, or nothing. Runs on this PC, so "stop" works at once without waiting for Claude.
/// </summary>
public sealed partial class VoiceRouter(IEnumerable<string> wakePhrases, int followUpSeconds = 8, Func<DateTime>? clock = null)
{
    private readonly List<string> _wake = wakePhrases.Select(Normalize).Where(p => p.Length > 0).OrderByDescending(p => p.Length).ToList();
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private DateTime _followUpUntil = DateTime.MinValue;

    // Speech engines often hear "Claude" as one of these.
    private static readonly HashSet<string> ClaudeLike = ["claude", "claud", "cloud", "clod", "clawed", "clode", "klaud", "claude's", "clawd", "glad", "cloudy"];
    // Spellings that are hardly ever anything but the name. They count after any short first word ("stay clawed").
    private static readonly HashSet<string> ClaudeOnly = ["claude", "claud", "clawed", "clawd", "klaud", "clode", "claude's"];
    private static readonly HashSet<string> Greetings = ["hey", "hi", "ok", "okay", "hello", "yo", "a", "hay", "pay", "say", "they", "eh", "heh"];

    private static readonly HashSet<string> StopPhrases =
        ["stop", "stop it", "stop stop", "stop now", "stop that", "cancel", "cancel that", "halt", "abort", "wait", "wait wait", "hold on", "pause", "never mind", "nevermind", "freeze"];
    private static readonly HashSet<string> YesPhrases =
        ["yes", "yeah", "yep", "yes please", "allow", "allow it", "go ahead", "do it", "confirm", "okay", "ok", "sure", "proceed", "approve", "approved"];
    private static readonly HashSet<string> NoPhrases =
        ["no", "nope", "deny", "don't", "do not", "dont", "cancel", "stop", "no thanks", "denied", "reject"];
    private static readonly HashSet<string> YesStarts = ["allow", "allowed", "yes", "yeah", "yep", "approve", "approved", "confirm", "confirmed", "proceed"];
    private static readonly HashSet<string> NoStarts =
        ["no", "nope", "deny", "denied", "denies", "denise", "denny", "deni", "danny", "don't", "dont", "do", "cancel", "reject", "stop", "never"];
    private static readonly HashSet<string> SleepPhrases =
        ["go to sleep", "sleep", "sleep now", "that's all", "thats all", "that is all", "that's all for now", "goodbye", "good bye", "bye claude", "goodbye claude"];
    private static readonly HashSet<string> ResumePhrases = ["continue", "resume", "go on", "carry on", "keep going"];

    /// <summary>Short phrases that act on their own. A speech engine can be told to expect them.</summary>
    public static IEnumerable<string> ControlPhrases =>
        StopPhrases.Concat(YesPhrases).Concat(NoPhrases).Concat(ResumePhrases).Distinct();

    // Things speech models print for silence or background noise.
    private static readonly HashSet<string> Noise =
        ["", "you", "thank you", "thanks", "thanks for watching", "thank you for watching", "bye", "uh", "um", "hmm", "mm", "oh", "ah", "the", "so", "and", "okay", "ok", "yeah"];

    [GeneratedRegex(@"[\[\(\*].*?[\]\)\*]")]
    private static partial Regex Bracketed();

    /// <summary>Lower case, no punctuation, single spaces. "Hey, Claude!" becomes "hey claude".</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        text = Bracketed().Replace(text, " ").Normalize(NormalizationForm.FormC); // [BLANK_AUDIO], (music), *sigh*
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.ToLowerInvariant())
        {
            // Vowel signs (Hindi, Bengali, Tamil, Burmese) are marks, not letters, but belong to the word.
            if (char.IsLetterOrDigit(c) || c == '\'' || IsMark(c)) sb.Append(c);
            else if (c is '\u200c' or '\u200d') { } // invisible joiners inside a word
            else sb.Append(' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool IsMark(char c) => char.GetUnicodeCategory(c) is
        System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark;

    /// <summary>How many words a normalized line has. Chinese and Burmese put no spaces between words, so there two letters count as one.</summary>
    internal static int WordCount(string norm)
    {
        int unspaced = norm.Count(c => c is >= '\u3400' and <= '\u9fff' || c is >= '\u1000' and <= '\u109f' && char.IsLetter(c));
        return Math.Max(norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, (unspaced + 1) / 2);
    }

    /// <summary>
    /// Speech models sometimes print a sentence several times over when the sound is noisy:
    /// "open the settings open the settings open". This keeps one copy. Phrases of one or two
    /// words are left alone, since "stop stop" and "no no" are things people say.
    /// </summary>
    public static string CollapseRepeats(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var norm = words.Select(Normalize).ToArray();
        for (int period = 3; period * 2 <= words.Length; period++)
        {
            bool repeats = true;
            for (int i = period; i < words.Length && repeats; i++) repeats = norm[i] == norm[i % period];
            if (repeats) return string.Join(' ', words.Take(period));
        }
        return text.Trim();
    }

    /// <summary>
    /// If the sentence starts with the wake phrase, returns true and the rest of the sentence
    /// in its original wording.
    /// </summary>
    public bool TryStripWake(string heard, out string rest)
    {
        rest = "";
        var words = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var norm = words.Select(Normalize).ToArray();
        int consumed = 0;

        string joined = string.Join(' ', norm.Where(w => w.Length > 0));
        foreach (var phrase in _wake)
        {
            if (joined == phrase || joined.StartsWith(phrase + " ", StringComparison.Ordinal))
            {
                int need = phrase.Split(' ').Length, seen = 0;
                for (int i = 0; i < norm.Length && seen < need; i++)
                {
                    consumed = i + 1;
                    if (norm[i].Length > 0) seen += norm[i].Split(' ').Length;
                }
                break;
            }
        }

        if (consumed == 0)
        {
            // Fuzzy form: an optional greeting, then something that sounds like "Claude".
            int i = 0;
            while (i < norm.Length && norm[i].Length == 0) i++;
            if (i < norm.Length && Greetings.Contains(norm[i]) && i + 1 < norm.Length && ClaudeLike.Contains(norm[i + 1])) consumed = i + 2;
            else if (i + 1 < norm.Length && norm[i].Length is > 0 and <= 5 && ClaudeOnly.Contains(norm[i + 1])) consumed = i + 2;
            else if (i < norm.Length && norm[i] == "claude") consumed = i + 1;
        }

        if (consumed == 0) return false;
        rest = string.Join(' ', words.Skip(consumed)).Trim(' ', ',', '.', '!', '?', ':', ';', '-');
        return true;
    }

    // ------------------------------------------------------------ commands for Claudive itself

    /// <summary>
    /// Phrases that act on Claudive at once, without Claude. They count only when said on their
    /// own (with "please" or the wake word around them at most), so a longer request that happens
    /// to contain them still goes to Claude.
    /// </summary>
    public static IReadOnlyDictionary<string, string> AppCommands { get; } = BuildAppCommands();

    private static Dictionary<string, string> BuildAppCommands()
    {
        var d = new Dictionary<string, string>();
        void Add(string key, params string[] phrases) { foreach (var p in phrases) d[p] = key; }
        // Only phrasings that name Claudive, its bar or its orb. A bare "minimize" or "bigger" is about
        // the window or page in front, and is handled there.
        Add("shrink", "shrink", "shrink claudive", "go small", "minimize claudive", "minimise claudive", "minimize claude dive", "minimize claw dive", "minimise claw dive", "minimize clive", "shrink claw dive",
            "orb mode", "small mode", "hide the bar", "collapse", "collapse the bar", "shrink the bar", "minimize the bar", "make claudive small");
        Add("expand", "expand", "expand claudive", "open the bar", "show the bar", "full bar", "expand the bar", "open claudive", "show claudive", "open claude dive", "show claude dive", "make claudive bigger");
        // The names, and the ways the speech model was heard to spell them ("use Sonnet" came out as "use on it").
        foreach (var (name, id) in new[] { ("sonnet", "claude-sonnet-5-6"), ("sonnets", "claude-sonnet-5-6"), ("sonic", "claude-sonnet-5-6"), ("on it", "claude-sonnet-5-6"),
                                           ("opus", "claude-opus-5-6"), ("opis", "claude-opus-5-6"),
                                           ("haiku", "claude-haiku-5-5"), ("hi ku", "claude-haiku-5-5"), ("high coo", "claude-haiku-5-5") })
            Add("model:" + id, "use " + name, "switch to " + name, "change to " + name, "model " + name, name + " model", "use the " + name + " model");
        foreach (var (word, effort) in new[] { ("low", "low"), ("medium", "medium"), ("high", "high"), ("extra high", "xhigh"), ("x high", "xhigh"), ("xhigh", "xhigh"), ("max", "max"), ("maximum", "max") })
            Add("effort:" + effort, "effort " + word, word + " effort", "use " + word + " effort", "set effort to " + word, "effort to " + word);
        Add("toast:close", "close the message", "close message", "close the toast", "close toast", "dismiss", "dismiss it", "dismiss that",
            "dismiss the message", "dismiss the toast", "hide the message", "hide the toast", "close the notification", "close the popup", "close the pop up",
            "close the caption", "clear the message", "close that message", "close this message", "remove the message", "got it thanks");
        // Captions: only phrasings that name captions or "your" text. "Make the text bigger" alone is
        // most likely about the page in front (zoom), so it goes to Claude.
        foreach (var w in new[] { "captions", "caption", "your text", "the captions", "the caption", "caption text", "the caption text", "your captions" })
        {
            Add("caption:bigger", $"make {w} bigger", $"make {w} larger", $"bigger {w}", $"larger {w}", $"increase {w} size", $"{w} bigger");
            Add("caption:smaller", $"make {w} smaller", $"smaller {w}", $"{w} smaller", $"decrease {w} size");
            foreach (var c in new[] { "white", "yellow", "orange", "green", "blue" })
                Add("caption:color:" + c, $"make {w} {c}", $"{c} {w}", $"turn {w} {c}", $"change {w} to {c}", $"{w} {c}");
        }
        Add("drawings", "clear the drawings", "clear drawings", "clear the drawing", "remove the drawings", "remove the drawing", "erase the drawings",
            "clear the marks", "remove the marks", "clear your drawings", "clear the annotations", "remove the annotations", "clear the screen drawings", "hide the drawings");
        // Camera: Claudive's own floating camera window.
        foreach (var c in new[] { "camera", "the camera", "webcam", "the webcam", "my camera", "your camera", "cam" })
        {
            Add("camera:open", $"open {c}", $"turn on {c}", $"turn {c} on", $"start {c}", $"switch on {c}", $"{c} on", $"show me {c}");
            Add("camera:keep", $"keep {c} on", $"leave {c} on", $"keep {c} open", $"{c} always on", $"keep {c} running", $"continuous {c}");
            Add("camera:hide", $"hide {c}", $"hide {c} window", $"minimize {c}");
            Add("camera:show", $"show {c}", $"show {c} window", $"bring back {c}");
            Add("camera:off", $"turn off {c}", $"turn {c} off", $"{c} off", $"close {c}", $"stop {c}", $"switch off {c}", $"shut {c}", $"shut off {c}");
        }
        Add("newsession", "new session", "start a new session", "fresh session", "start fresh", "start over");
        Add("pin", "pin it", "pin the bar", "always on top", "keep on top");
        Add("unpin", "unpin", "unpin it", "unpin the bar", "not on top");
        Add("voice:off", "voice off", "turn voice off", "stop listening");
        Add("voice:push", "push to talk", "push to talk mode");
        Add("voice:wake", "wake word", "wake word mode");
        Add("voice:continuous", "open mic", "open mike", "continuous mode", "continuous listening");
        Add("settings", "open settings", "show settings");
        Add("mode:do", "do mode");
        Add("mode:teach", "teach mode");
        Add("mode:ask", "ask mode");
        return d;
    }

    private static readonly HashSet<string> DictationStartPhrases =
        ["dictate", "dictation", "start dictating", "start dictation", "dictation mode", "type what i say", "take dictation", "start typing"];
    private static readonly HashSet<string> DictationEndPhrases =
        ["stop dictating", "stop dictation", "end dictation", "done dictating", "dictation off", "stop typing", "stop", "that's all", "thats all"];
    private static readonly HashSet<string> DictationSendPhrases = ["send", "send it", "send that", "send message", "send the message", "press enter"];
    private static readonly HashSet<string> DictationNewLinePhrases = ["new line", "next line", "newline", "new paragraph"];
    private static readonly HashSet<string> DictationUndoPhrases = ["delete that", "scratch that", "undo that", "remove that"];

    private bool _dictating;
    private DateTime _dictationLast;
    /// <summary>Dictation ends by itself after this long with nothing said.</summary>
    public TimeSpan DictationIdleLimit { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>True while spoken sentences are typed into the app in front.</summary>
    public bool Dictating => _dictating && _now() - _dictationLast < DictationIdleLimit;

    public void EndDictation() => _dictating = false;

    /// <summary>The Claudive command a typed or spoken line asks for, or null (for text typed in the bar).</summary>
    public static string? AppCommandFor(string text) => Lookup(WithoutPlease(Normalize(text)));

    /// <summary>
    /// A command for Claudive in what was said, in plain everyday wording: "Perfect, close the
    /// camera", "can you turn the webcam off please", "ok hide the camera window". Words around the
    /// command (thanks, ok, can you, please, now) are let go; the command itself must be all that is left.
    /// </summary>
    public static string? Lookup(string norm)
    {
        if (norm.Length == 0) return null;
        if (AppCommands.TryGetValue(norm, out var key)) return key;
        string core = CoreOf(norm);
        if (core != norm && AppCommands.TryGetValue(core, out key)) return key;
        return Claudive.Core.Camera.CameraIntent.CommandFor(core);
    }

    private static readonly string[] LeadingSoft =
    [
        "perfect", "per fact", "great", "good", "nice", "cool", "awesome", "thanks", "thank you", "ok", "okay", "alright", "all right",
        "right", "yes", "yeah", "yep", "now", "so", "and", "then", "also", "hey", "claude", "please", "just", "go ahead and",
        "can you", "could you", "would you", "will you", "can you please", "could you please", "i want you to", "i'd like you to", "let's", "lets",
    ];
    private static readonly string[] TrailingSoft = ["please", "now", "right now", "for me", "thanks", "thank you", "thank you so much", "again"];

    /// <summary>The command part of a normalized line, without polite or filler words around it.</summary>
    public static string CoreOf(string norm)
    {
        string s = " " + norm + " ";
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var w in LeadingSoft.OrderByDescending(x => x.Length))
                if (s.StartsWith(" " + w + " ", StringComparison.Ordinal) && s.Length > w.Length + 3) { s = s[(w.Length + 1)..]; changed = true; }
            foreach (var w in TrailingSoft.OrderByDescending(x => x.Length))
                if (s.EndsWith(" " + w + " ", StringComparison.Ordinal) && s.Length > w.Length + 3) { s = s[..^(w.Length + 1)]; changed = true; }
        }
        return s.Trim();
    }

    private static string WithoutPlease(string norm)
    {
        var words = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w != "please").ToList();
        if (words.Count > 0 && words[0] is "now" or "ok" or "okay") words.RemoveAt(0);
        return string.Join(' ', words);
    }

    /// <summary>
    /// The wake window: after a wake phrase, after each request and after each reply, Claudive keeps
    /// listening without the wake phrase for this long (Settings: "Stay awake for").
    /// </summary>
    public void OpenFollowUp() => _followUpUntil = _now().AddSeconds(followUpSeconds);
    public void CloseFollowUp() => _followUpUntil = DateTime.MinValue;

    public bool FollowUpOpen => _now() < _followUpUntil;

    /// <param name="heard">The recognised sentence.</param>
    /// <param name="mode">push, wake or continuous.</param>
    /// <param name="busy">Claude is working on a task.</param>
    /// <param name="confirmPending">A confirm prompt is on screen.</param>
    /// <param name="paused">The task is paused because the user took over.</param>
    public VoiceAction Route(string heard, string mode, bool busy, bool confirmPending, bool paused = false)
    {
        string norm = Normalize(heard);
        if (norm.Length == 0) return VoiceAction.None;

        bool hadWake = TryStripWake(heard, out string rest);
        string restNorm = hadWake ? Normalize(rest) : norm;

        // Answers and "stop" are checked first, in every mode, with or without the wake word.
        string spoken = hadWake ? rest : heard;
        // "Stop", "abort", "that's enough" end the whole task, a waiting question included (which then counts as no).
        if ((busy || paused || confirmPending) && ControlIntent.Classify(spoken, paused) == Control.Stop
            && (!confirmPending || restNorm.Split(' ').Any(w => w is "stop" or "abort" or "halt" or "freeze" or "enough")))
            return new(VoiceActionKind.Stop);

        if (confirmPending)
        {
            // Any plain yes is yes and any plain no is no, however it is put. In doubt, nothing happens
            // and the question stays up (the window shows what was heard).
            switch (ConfirmIntent.Classify(spoken))
            {
                case Intent.Yes: return new(VoiceActionKind.ConfirmYes);
                case Intent.No: return new(VoiceActionKind.ConfirmNo);
                case Intent.Unclear: return VoiceAction.None;
            }
        }
        // While a prompt waits, a short sentence that is not an answer is most likely a misheard
        // answer. It is not sent to Claude as a new instruction.
        if (confirmPending && WordCount(restNorm) <= 3) return VoiceAction.None;
        if (paused && ControlIntent.Classify(spoken, paused: true) == Control.Resume) return new(VoiceActionKind.Resume);
        // "Keep going" while Claude is already going changes nothing, so it is not sent as a new message.
        if (busy && !paused && ControlIntent.Classify(spoken, paused: true) == Control.Resume) return VoiceAction.None;

        // ---- dictation: every sentence is typed, except the few that steer it
        if (Dictating)
        {
            _dictationLast = _now();
            string d = WithoutPlease(restNorm);
            if (DictationEndPhrases.Contains(d)) { _dictating = false; OpenFollowUp(); return new(VoiceActionKind.DictationEnd); }
            if (DictationSendPhrases.Contains(d)) { _dictating = false; OpenFollowUp(); return new(VoiceActionKind.DictateKey, "send"); }
            if (DictationNewLinePhrases.Contains(d)) return new(VoiceActionKind.DictateKey, "newline");
            if (DictationUndoPhrases.Contains(d)) return new(VoiceActionKind.DictateKey, "undo");
            if (IsNoise(norm)) return VoiceAction.None;
            return new(VoiceActionKind.Dictate, (hadWake ? rest : heard).Trim());
        }
        _dictating = false;

        // ---- commands for Claudive itself, and the start of dictation
        string said = WithoutPlease(restNorm);
        bool addressed = mode != "wake" || hadWake || FollowUpOpen;
        if (addressed && !confirmPending)
        {
            if (DictationStartPhrases.Contains(said))
            {
                _dictating = true;
                _dictationLast = _now();
                return new(VoiceActionKind.DictationStart);
            }
            if (Lookup(said) is { } key)
            {
                if (mode == "wake") OpenFollowUp();
                return new(VoiceActionKind.AppCommand, key);
            }
        }

        switch (mode)
        {
            case "push":
                // The user held the key, so everything said is meant for Claude.
                return restNorm.Length == 0 ? VoiceAction.None : new(VoiceActionKind.Command, hadWake ? rest : heard.Trim());

            case "wake":
                // Once woken, Claudive stays awake: every request (and every reply) starts the time again.
                if (hadWake)
                {
                    if (SleepPhrases.Contains(said)) { CloseFollowUp(); return new(VoiceActionKind.Sleep); }
                    OpenFollowUp();
                    return restNorm.Length == 0 ? new(VoiceActionKind.WakeOnly) : new(VoiceActionKind.Command, rest);
                }
                if (FollowUpOpen && !IsNoise(norm))
                {
                    if (SleepPhrases.Contains(said)) { CloseFollowUp(); return new(VoiceActionKind.Sleep); }
                    // One stray word is more likely room noise than a request.
                    if (WordCount(norm) < 2 && !busy) return VoiceAction.None;
                    OpenFollowUp();
                    return new(VoiceActionKind.Command, heard.Trim());
                }
                return VoiceAction.None;

            case "continuous":
                if (hadWake) return restNorm.Length == 0 ? new(VoiceActionKind.WakeOnly) : new(VoiceActionKind.Command, rest);
                if (IsNoise(norm)) return VoiceAction.None;
                // One stray word is more likely noise than a request.
                if (WordCount(norm) < 2 && !busy) return VoiceAction.None;
                return new(VoiceActionKind.Command, heard.Trim());

            default:
                return VoiceAction.None;
        }
    }

    private static bool IsNoise(string normalized) => Noise.Contains(normalized);
}
