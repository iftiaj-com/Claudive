namespace Claudive.Core.Voice;

public enum Intent
{
    /// <summary>Not an answer at all (a long sentence, most likely a new request).</summary>
    None,
    Yes,
    No,
    /// <summary>Sounds like an answer, but not a clear yes or no ("yes, but not that one", "hmm").</summary>
    Unclear,
}

/// <summary>
/// Reads a spoken or typed reply to a "may I?" question the way a person would: any plain yes
/// ("sure", "go for it", "send it", "no problem") is yes, any plain no ("nah", "not now", "hold on")
/// is no. Case, punctuation and the wake word do not matter. When a reply holds both, or adds a
/// condition ("yes, but…"), it is not taken as yes: a wrong yes can send or delete something, so
/// in doubt the question is asked again.
/// </summary>
public static class ConfirmIntent
{
    // Phrases first, longest first, so "no problem" counts as yes before "no" is seen.
    private static readonly string[] YesPhrases =
    [
        "permission granted", "be my guest", "fire away", "green light", "thumbs up", "make it so",
        "not a problem", "no problem", "no problems", "no worries", "i don't mind", "i dont mind", "don't mind",
        "why not", "of course", "go ahead", "go for it", "go on", "do it", "do that", "please do", "yes please",
        "sounds good", "looks good", "that's fine", "thats fine", "that's right", "thats right", "that's ok", "that's okay",
        "all right", "let's go", "lets go", "let's do it", "lets do it", "carry on", "you can", "you may", "i agree",
        "uh huh", "mm hmm", "mhm", "yes yes", "a low", "hell yes", "you bet", "right away", "just do it",
    ];

    private static readonly string[] NoPhrases =
    [
        "i don't think so", "i dont think so", "don't do it", "dont do it", "do not", "rather not", "better not",
        "not now", "not yet", "not today", "no way", "no thanks", "no thank you", "hold on", "hang on", "hold off",
        "forget it", "never mind", "nevermind", "leave it", "skip it", "wait a second", "wait a minute", "not really",
    ];

    private static readonly HashSet<string> YesWords =
    [
        "yes", "yeah", "yea", "yep", "yup", "ya", "yah", "yas", "sure", "ok", "okay", "okey", "k", "alright", "fine",
        "allow", "allowed", "allows", "approve", "approved", "confirm", "confirmed", "proceed", "affirmative",
        "correct", "right", "agreed", "agree", "indeed", "exactly",
        "accept", "accepted", "granted", "continue", "aloud", "allo",
        // The action itself, said back: "send it", "delete them", "buy".
        "send", "delete", "submit", "post", "buy", "install", "remove", "save", "publish", "pay", "close", "run", "share",
    ];

    private static readonly HashSet<string> NoWords =
    [
        "no", "nope", "nah", "nay", "naw", "deny", "denied", "denies", "denise", "denny", "deni", "danny", "dany",
        "don't", "dont", "not", "never", "cancel", "cancelled", "stop", "reject", "rejected", "decline", "declined",
        "abort", "negative", "wait", "refuse", "disallow", "block", "halt",
    ];

    // Words that mean yes on their own ("absolutely") but only make a no stronger ("absolutely not").
    private static readonly HashSet<string> Intensifiers = ["absolutely", "definitely", "certainly", "totally", "surely", "100", "percent"];

    // Words that add a condition. A yes that carries one is not a clean yes.
    private static readonly HashSet<string> Hedges = ["but", "except", "instead", "first", "only", "unless", "however", "although", "though", "maybe", "perhaps"];

    // Words that carry no meaning here.
    private static readonly HashSet<string> Fillers =
        ["please", "um", "uh", "er", "erm", "well", "oh", "ah", "hey", "hi", "claude", "claudive", "just", "then", "so", "it", "that", "this", "them", "the", "a", "now", "go", "do", "you", "can", "i", "thanks", "thank", "for", "and", "to", "very", "much", "really"];

    /// <param name="text">The reply, as heard or typed. The wake word, if any, may be left in.</param>
    public static Intent Classify(string? text)
    {
        string norm = VoiceRouter.Normalize(text);
        if (norm.Length == 0) return Intent.None;
        int wordCount = norm.Split(' ').Length;
        if (wordCount > 14) return Intent.None; // a long sentence is a request, not an answer

        string s = " " + norm + " ";
        foreach (var p in YesPhrases.OrderByDescending(p => p.Length)) s = s.Replace(" " + p + " ", " \u0001yes ");
        foreach (var p in NoPhrases.OrderByDescending(p => p.Length)) s = s.Replace(" " + p + " ", " \u0001no ");

        int yes = 0, no = 0, hedges = 0, other = 0, strong = 0;
        bool negating = false; // "don't send it", "not now", "no, go ahead": a no right before a yes turns it into a no
        foreach (var w in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (w == "\u0001yes" || YesWords.Contains(w))
            {
                if (negating) no++; else yes++;
                negating = false;
            }
            else if (w == "\u0001no" || NoWords.Contains(w)) { no++; negating = true; }
            else if (Intensifiers.Contains(w)) strong++;
            else if (Hedges.Contains(w)) { hedges++; negating = false; }
            else if (!Fillers.Contains(w)) { other++; negating = false; }
        }

        if (no == 0 && strong > 0) yes += strong;          // "absolutely" alone is yes; "absolutely not" stays no
        if (no > 0 && yes == 0) return Intent.No;           // any plain no is no, even inside a longer reply
        if (yes > 0 && no == 0 && hedges == 0)
            return other <= 4 ? Intent.Yes : Intent.Unclear; // "sure, send it" is yes; a yes plus a new instruction is asked again
        if (yes > 0 || no > 0 || hedges > 0) return Intent.Unclear;
        return wordCount <= 4 ? Intent.Unclear : Intent.None;
    }
}
