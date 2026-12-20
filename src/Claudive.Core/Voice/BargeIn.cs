namespace Claudive.Core.Voice;

/// <summary>
/// Cutting in while Claudive reads a reply aloud. With speakers, the microphone also hears
/// Claudive's own voice, so a sentence heard while it talks counts only when it is clearly the
/// user: not mostly the reply's own words, and a stop word, the wake phrase, or an answer to a
/// waiting question. Anything else said over the voice is left alone.
/// </summary>
public static class BargeIn
{
    private static readonly HashSet<string> QuietPhrases =
        ["quiet", "be quiet", "shush", "hush", "shut up", "stop talking", "silence", "ok stop", "okay stop", "thats enough", "that is enough"];

    /// <summary>True when most of the heard words are in what Claudive is saying: its own voice, heard back.</summary>
    public static bool IsEcho(string heard, string? spoken)
    {
        if (string.IsNullOrWhiteSpace(spoken)) return false;
        var said = Words(spoken).ToHashSet();
        var got = Words(heard).ToList();
        if (got.Count == 0) return true;
        int inReply = got.Count(said.Contains);
        return inReply >= Math.Max(1, (int)Math.Ceiling(got.Count * 0.6));
    }

    /// <summary>True when a sentence heard over Claudive's voice should silence it and be acted on.</summary>
    public static bool CutsIn(VoiceRouter router, string heard, bool confirmPending)
    {
        string norm = VoiceRouter.Normalize(heard);
        if (norm.Length == 0) return false;
        if (router.TryStripWake(heard, out _)) return true;
        if (IsQuiet(heard)) return true;
        return confirmPending && ConfirmIntent.Classify(heard) != Intent.Unclear;
    }

    /// <summary>"Stop", "be quiet", "that's enough": only silences the voice, when nothing else is going on.</summary>
    public static bool IsQuiet(string heard)
    {
        string norm = VoiceRouter.Normalize(heard).Replace("please", "").Trim();
        while (norm.Contains("  ")) norm = norm.Replace("  ", " ");
        return QuietPhrases.Contains(norm) || ControlIntent.Classify(heard, paused: false) == Control.Stop;
    }

    private static IEnumerable<string> Words(string text) =>
        VoiceRouter.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
