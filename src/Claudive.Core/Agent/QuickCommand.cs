using System.Text;

namespace Claudive.Core.Agent;

public enum QuickKind { Close, Minimize, Maximize, Restore, Focus, Keys, Scroll, Press }

/// <summary>
/// A short request about what is in front, done on this PC at once without a Claude step.
/// Target null means the window in front ("close the window", "close it"); otherwise it names
/// an app or window ("close WhatsApp", "switch to the folder"). Keys holds a shortcut for tab and
/// page commands; Scroll holds wheel notches (positive is down). For Press, Target is the name of a
/// button or link in the window in front ("click Save").
/// </summary>
public sealed record QuickCommand(QuickKind Kind, string? Target = null, string? Keys = null, int Scroll = 0, string Label = "");

public static class QuickCommands
{
    private static readonly string[] Lead =
        ["hey claude", "hey claudive", "please", "can you", "could you", "would you", "will you", "can u", "ok", "okay", "now", "just", "go ahead and", "and"];
    private static readonly string[] Tail = ["please", "for me", "now", "right now", "thanks", "thank you"];

    // Words that point at whatever is in front.
    private static readonly HashSet<string> Pointers =
        ["", "it", "this", "that", "window", "app", "application", "program", "one", "this one", "that one", "the one in front", "current", "top"];

    private static readonly HashSet<string> Determiners = ["the", "this", "that", "my", "current", "active", "top", "front", "open", "topmost", "foremost", "last"];
    private static readonly HashSet<string> Nouns = ["window", "windows", "app", "application", "program", "browser"];

    private static readonly (string Verb, QuickKind Kind)[] WindowVerbs =
    [
        ("get rid of", QuickKind.Close), ("shut down", QuickKind.Close), ("close down", QuickKind.Close), ("close", QuickKind.Close),
        ("exit", QuickKind.Close), ("quit", QuickKind.Close), ("shut", QuickKind.Close), ("kill", QuickKind.Close), ("clothes", QuickKind.Close), ("klose", QuickKind.Close),
        ("minimize", QuickKind.Minimize), ("minimise", QuickKind.Minimize), ("hide", QuickKind.Minimize),
        ("maximize", QuickKind.Maximize), ("maximise", QuickKind.Maximize), ("make full screen", QuickKind.Maximize), ("enlarge", QuickKind.Maximize),
        ("restore", QuickKind.Restore), ("unminimize", QuickKind.Restore),
        ("switch to", QuickKind.Focus), ("switch over to", QuickKind.Focus), ("go to", QuickKind.Focus), ("bring up", QuickKind.Focus),
        ("bring back", QuickKind.Focus), ("show me", QuickKind.Focus), ("focus on", QuickKind.Focus), ("focus", QuickKind.Focus), ("jump to", QuickKind.Focus),
    ];

    // "Click" always means something on the screen. The others may also mean a key ("press Enter").
    private static readonly (string Verb, bool OrKey)[] PressVerbs =
        [("click on", false), ("click", false), ("tap on", false), ("tap", true), ("press on", false), ("press", true), ("hit", true), ("push", true)];

    private static readonly Dictionary<string, (string Keys, string Label)> Fixed = BuildFixed();

    private static Dictionary<string, (string, string)> BuildFixed()
    {
        var d = new Dictionary<string, (string, string)>();
        void Add(string keys, string label, params string[] phrases) { foreach (var p in phrases) d[p] = (keys, label); }
        Add("ctrl+w", "Closed the tab.", "close tab", "close the tab", "close this tab", "close that tab", "close current tab", "close the current tab");
        Add("ctrl+t", "Opened a new tab.", "new tab", "open a new tab", "open new tab", "add a tab", "add a new tab");
        Add("ctrl+shift+t", "Opened the last closed tab again.", "reopen tab", "reopen the tab", "reopen the last tab", "reopen closed tab", "reopen the closed tab", "bring back the tab", "undo close tab");
        Add("ctrl+tab", "Moved to the next tab.", "next tab", "go to the next tab", "switch tab", "switch tabs", "the next tab");
        Add("ctrl+shift+tab", "Moved to the previous tab.", "previous tab", "last tab", "go to the previous tab", "go back a tab", "the previous tab");
        Add("alt+left", "Went back.", "go back", "back", "go back a page", "previous page", "back a page", "go to the previous page");
        Add("alt+right", "Went forward.", "go forward", "forward", "next page", "go forward a page");
        Add("f5", "Reloaded the page.", "refresh", "reload", "refresh the page", "reload the page", "refresh this", "refresh it", "refresh page", "reload page");
        Add("ctrl+home", "Went to the top.", "scroll to the top", "go to the top", "back to the top", "scroll all the way up", "top of the page");
        Add("ctrl+end", "Went to the bottom.", "scroll to the bottom", "go to the bottom", "scroll all the way down", "bottom of the page", "end of the page");
        Add("ctrl+=", "Zoomed in.", "zoom in", "make it bigger", "bigger");
        Add("ctrl+-", "Zoomed out.", "zoom out", "make it smaller", "smaller");
        Add("ctrl+0", "Reset the zoom.", "reset zoom", "reset the zoom", "normal size", "actual size");
        Add("win+m", "Minimized all windows.", "minimize all", "minimize everything", "minimize all windows", "minimise all", "minimise everything", "hide everything", "hide all windows", "clear the screen");
        Add("win+d", "Showed the desktop.", "show desktop", "show the desktop", "go to desktop", "go to the desktop");
        Add("alt+tab", "Switched to the previous window.", "switch window", "switch windows", "previous window", "other window", "the other window", "go to the other window", "switch back");
        return d;
    }

    /// <summary>The quick command meant, or null when the request needs Claude.</summary>
    public static QuickCommand? Parse(string request)
    {
        string t = Clean(request);
        if (t.Length == 0 || t.Split(' ').Length > 8) return null;

        if (Fixed.TryGetValue(t, out var f)) return new QuickCommand(QuickKind.Keys, Keys: f.Keys, Label: f.Label);

        if (t is "scroll down" or "scroll down a bit" or "scroll down more" or "page down" or "scroll" or "go down" or "move down")
            return new QuickCommand(QuickKind.Scroll, Scroll: 5, Label: "Scrolled down.");
        if (t is "scroll up" or "scroll up a bit" or "scroll up more" or "page up" or "go up" or "move up")
            return new QuickCommand(QuickKind.Scroll, Scroll: -5, Label: "Scrolled up.");

        // "Right" is also a filler word ("right, close it"), so a right click is looked for in the words as said.
        bool otherClick = System.Text.RegularExpressions.Regex.IsMatch(request, @"\b(right|double|triple|middle)[\s-]*(click|tap|press)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (var (verb, orKey) in PressVerbs)
        {
            if (!t.StartsWith(verb + " ", StringComparison.Ordinal)) continue;
            if (otherClick) return null;
            string name = t[(verb.Length + 1)..];
            if (name.StartsWith("the ", StringComparison.Ordinal)) name = name[4..];
            // "Click it", "click here" need the screen and the conversation, so Claude decides.
            if (Pointers.Contains(name) || name is "here" or "there" or "button" || (orKey && PressByName.IsKey(name))) return null;
            return new QuickCommand(QuickKind.Press, Target: name);
        }

        foreach (var (verb, kind) in WindowVerbs)
        {
            if (t != verb && !t.StartsWith(verb + " ", StringComparison.Ordinal)) continue;
            string rest = t.Length > verb.Length ? t[(verb.Length + 1)..] : "";
            // "close all windows", "close everything": more than one thing, so Claude decides.
            if (rest.Split(' ').Any(w => w is "all" or "every" or "everything" or "others" or "other")) return null;
            if (rest.Split(' ').Any(w => w is "tab" or "tabs")) return null; // tab phrasings not in the list go to Claude
            string target = TargetOf(rest);
            if (Pointers.Contains(target) || target is "window in front" or "front window" or "foreground window")
            {
                if (kind == QuickKind.Focus) return null; // "go to it" says nothing
                return new QuickCommand(kind);
            }
            if (target.Split(' ').Length > 4) return null;
            return new QuickCommand(kind, Target: target);
        }
        return null;
    }

    private static string TargetOf(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 0 && Determiners.Contains(words[0])) words.RemoveAt(0);
        while (words.Count > 0 && Nouns.Contains(words[^1]) && words.Count > 1) words.RemoveAt(words.Count - 1);
        if (words.Count == 1 && Nouns.Contains(words[0])) return words[0] == "browser" ? "browser" : "window";
        return string.Join(' ', words);
    }

    /// <summary>Lower case, no punctuation, without "please", "can you" and the like.</summary>
    public static string Clean(string? text)
    {
        var sb = new StringBuilder();
        foreach (char c in (text ?? "").ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(c) || c == '\'' ? c : ' ');
        string t = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        bool changed = true;
        t = Claudive.Core.Voice.VoiceRouter.CoreOf(t); // "perfect", "thanks", "okay so" around the command
        while (changed)
        {
            changed = false;
            foreach (var l in Lead)
                if (t.StartsWith(l + " ", StringComparison.Ordinal)) { t = t[(l.Length + 1)..]; changed = true; }
            foreach (var e in Tail)
                if (t.EndsWith(" " + e, StringComparison.Ordinal)) { t = t[..^(e.Length + 1)]; changed = true; }
        }
        return t;
    }
}
