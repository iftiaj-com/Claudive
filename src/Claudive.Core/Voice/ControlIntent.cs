namespace Claudive.Core.Voice;

public enum Control
{
    /// <summary>Not a stop or a resume: an ordinary request or remark.</summary>
    None,
    Stop,
    Resume,
}

/// <summary>
/// Reads "stop" and "go on" the way a person means them while Claude works: "okay stop", "that's
/// enough", "cancel that", "hold on a sec", "stop what you're doing" all stop; "keep going", "you
/// can carry on", "don't stop" all resume. A sentence that only names a stop button or a cancel
/// link ("click the stop button") is a request, not a stop. When a reply could be either, stop
/// wins: stopping is always safe.
/// </summary>
public static class ControlIntent
{
    private static readonly string[] ResumePhrases =
    [
        "don't stop", "dont stop", "do not stop", "keep going", "keep at it", "keep working", "go on", "carry on",
        "you can continue", "you can go on", "please continue", "go ahead", "back to work", "pick it up", "pick up where you left off",
        "where you left off", "i'm done", "im done", "i am done", "all yours", "your turn", "it's yours", "you can take over", "take over",
    ];

    private static readonly string[] StopPhrases =
    [
        "that's enough", "thats enough", "that is enough", "enough of that", "never mind", "nevermind", "forget it", "forget about it",
        "cut it out", "knock it off", "quit it", "hold on", "hang on", "hold it", "wait a second", "wait a sec", "wait a minute",
        "one second", "one sec", "one moment", "hold up", "not that", "leave it", "drop it", "call it off", "pull back",
        "don't do that", "dont do that", "do not do that", "let me do it", "let me", "i'll do it", "ill do it", "i've got it", "i got it",
        "stand down", "back off", "hands off", "shut it down", "shut up",
    ];

    private static readonly HashSet<string> StopWords =
        ["stop", "stopp", "stopped", "cancel", "abort", "halt", "freeze", "wait", "pause", "enough", "quit", "end", "kill", "terminate", "whoa", "woah", "nope"];

    private static readonly HashSet<string> ResumeWords = ["continue", "resume", "proceed", "unpause", "continued", "continuing"];

    // A stop word that names a thing ("the stop button", "a cancel link") is not a stop.
    private static readonly HashSet<string> ThingWords =
        ["button", "link", "sign", "icon", "key", "option", "menu", "tab", "watch", "timer", "stopwatch", "subscription", "order", "booking", "meeting", "reservation", "flight", "appointment", "music", "song", "video", "recording", "download", "upload", "print", "printing"];

    private static readonly HashSet<string> Actions =
        ["click", "press", "tap", "hit", "find", "open", "select", "choose", "type", "write", "show", "look", "check", "search", "set", "make", "add"];

    // "don't stop" flips a stop into "go on". A bare "no" does not: "no, no, stop" is a stop.
    private static readonly HashSet<string> Negations = ["don't", "dont", "not", "never"];

    // Words that carry no meaning here.
    private static readonly HashSet<string> Fillers =
    [
        "please", "now", "right", "ok", "okay", "alright", "hey", "claude", "claudive", "um", "uh", "oh", "ah", "well", "so", "just",
        "it", "that", "this", "everything", "all", "what", "you're", "youre", "you", "are", "doing", "the", "task", "a", "for", "and",
        "i", "said", "immediately", "now", "there", "there's", "thanks", "thank", "sec", "second", "moment", "minute", "bit", "can",
        "need", "to", "want", "no", "your", "work", "working", "with", "up", "again", "yes", "yeah", "then", "go", "we", "let's", "lets",
    ];

    /// <param name="text">What was said or typed while Claude works or waits.</param>
    /// <param name="paused">Claude is paused because the user took over. Only then can a reply mean "go on".</param>
    public static Control Classify(string? text, bool paused)
    {
        string norm = VoiceRouter.Normalize(text);
        if (norm.Length == 0) return Control.None;
        var raw = norm.Split(' ');
        if (raw.Length > 10) return Control.None; // a long sentence is a request

        string s = " " + norm + " ";
        // "wait for the page", "wait until it loads" are requests to Claude, not a stop.
        s = s.Replace(" wait for ", " \u0002 ").Replace(" wait until ", " \u0002 ").Replace(" wait till ", " \u0002 ");
        foreach (var p in ResumePhrases.OrderByDescending(p => p.Length)) s = s.Replace(" " + p + " ", " \u0001go ");
        foreach (var p in StopPhrases.OrderByDescending(p => p.Length)) s = s.Replace(" " + p + " ", " \u0001stop ");

        int stop = 0, resume = 0, other = 0;
        bool thing = false, action = false, negating = false;
        foreach (var w in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (w == "\u0001go" || ResumeWords.Contains(w))
            {
                // "don't continue" is a stop.
                if (negating) stop++; else resume++;
                negating = false;
            }
            else if (w == "\u0001stop" || StopWords.Contains(w))
            {
                // "don't stop" is "go on"; "don't continue" is a stop.
                if (negating) resume++; else stop++;
                negating = false;
            }
            else if (Negations.Contains(w)) negating = true;
            else if (ThingWords.Contains(w)) { thing = true; other++; }
            else if (Actions.Contains(w)) { action = true; other++; }
            else if (!Fillers.Contains(w)) { other++; negating = false; }
        }

        if (stop > 0 && (thing || action)) return Control.None; // "click the stop button", "cancel my order"
        if (stop > 0 && other <= 3) return Control.Stop;          // stop wins over resume: it is always safe
        if (resume > 0 && stop == 0 && other <= 3 && paused) return Control.Resume;
        return Control.None;
    }
}
