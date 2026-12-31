using System.Text.RegularExpressions;

namespace Claudive.Core.Agent;

/// <summary>
/// Requests that only start a well-known app ("open Notepad", "launch the calculator"). They are
/// done on this PC at once, without a Claude step. Anything longer or any other name goes to Claude.
/// </summary>
public static partial class QuickOpen
{
    private static readonly Dictionary<string, (string Target, string Label)> Apps = Build();

    private static Dictionary<string, (string, string)> Build()
    {
        var d = new Dictionary<string, (string, string)>();
        void Add(string target, string label, params string[] names) { foreach (var n in names) d[n] = (target, label); }
        Add("notepad", "Notepad", "notepad", "note pad");
        Add("calc", "Calculator", "calculator", "calc", "the calculator");
        Add("mspaint", "Paint", "paint", "ms paint", "microsoft paint");
        Add("explorer", "File Explorer", "file explorer", "explorer", "files", "my files", "windows explorer");
        Add("chrome", "Chrome", "chrome", "google chrome", "the browser chrome");
        Add("msedge", "Edge", "edge", "microsoft edge");
        Add("ms-settings:", "Settings", "settings", "windows settings", "the settings app");
        Add("taskmgr", "Task Manager", "task manager");
        Add("wt", "Terminal", "terminal", "windows terminal");
        Add("cmd", "Command Prompt", "command prompt", "cmd");
        Add("winword", "Word", "word", "microsoft word", "ms word");
        Add("excel", "Excel", "excel", "microsoft excel", "ms excel");
        Add("powerpnt", "PowerPoint", "powerpoint", "power point", "microsoft powerpoint");
        Add("outlook", "Outlook", "outlook", "microsoft outlook");
        Add("snippingtool", "Snipping Tool", "snipping tool", "the snipping tool");
        return d;
    }

    [GeneratedRegex(@"^(?:please\s+|can you\s+|could you\s+|hey claude,?\s+)?(?:open|launch|start|run|load|fire up|pull up|bring up|get me|go to)\s+(?:up\s+)?(?:the\s+|a\s+new\s+|a\s+|my\s+)?(?<name>[a-z0-9][a-z0-9 .'\-]*?)(?:\s+app|\s+application|\s+program)?(?:\s+for me)?(?:\s+please)?[.!]?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    [GeneratedRegex(@"\b(?:new|another|second)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NewWords();

    /// <summary>True when the user asks for one more window ("open a new Notepad"), not the one already open.</summary>
    public static bool WantsNew(string request) => NewWords().IsMatch(request ?? "");

    /// <summary>The program to start and its display name, or null when the request is not a plain "open X".</summary>
    public static (string Target, string Label)? Match(string request)
    {
        string t = Regex.Replace((request ?? "").Trim(), @"\s+", " ");
        if (t.Length > 60) return null;
        var m = Pattern().Match(t);
        if (!m.Success) return null;
        string name = m.Groups["name"].Value.Trim().TrimEnd('.').ToLowerInvariant();
        return Apps.TryGetValue(name, out var app) ? app : null;
    }

    /// <summary>The app name in a plain "open X" request, as said, or null.</summary>
    public static string? SpokenName(string request)
    {
        string t = Regex.Replace((request ?? "").Trim(), @"\s+", " ");
        if (t.Length > 60) return null;
        var m = Pattern().Match(t);
        if (!m.Success) return null;
        string name = m.Groups["name"].Value.Trim().TrimEnd('.');
        // Web addresses and things on a site go to Claude.
        if (name.Contains('.') || name.Split(' ').Length > 4) return null;
        return name;
    }
}
