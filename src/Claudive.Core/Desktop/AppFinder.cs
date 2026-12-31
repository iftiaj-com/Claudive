using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Claudive.Core.Desktop;

/// <summary>An app from the Start menu: its shown name, the id Windows starts it by, and the program file its shortcut points to (empty for Store apps).</summary>
public sealed record InstalledApp(string Name, string AppId, string Target = "");

/// <summary>What a spoken app name was taken to mean.</summary>
public sealed record AppMatch(string Name, string FileName, string Arguments, double Score, bool Exact);

/// <summary>
/// Finds the app the user means from a spoken name, the way a person would: "whasapp" is WhatsApp,
/// "claud" is Claude, "anti-gravit" is Antigravity, "browser" is the default browser. Names are
/// compared by spelling and by sound. Only apps in this PC's Start menu are considered, so a guess
/// is always something that exists here.
/// </summary>
public static class AppFinder
{
    /// <summary>The lowest score taken as a match. Below it the name goes to Claude as it was said.</summary>
    public const double Threshold = 0.78;

    private static readonly object Gate = new();
    private static List<InstalledApp>? _apps;
    private static DateTime _loadedAt;

    private static readonly HashSet<string> BrowserWords =
        ["browser", "web browser", "internet", "the internet", "default browser", "my browser", "internet browser", "web"];

    // Words that say nothing about which app is meant.
    private static readonly HashSet<string> Generic =
        ["the", "a", "my", "app", "application", "program", "desktop", "ide", "workplace", "for", "windows", "preview", "beta", "window", "client", "studio", "classic", "new"];

    private static readonly HashSet<string> Vendors = ["microsoft", "google", "adobe", "mozilla", "apple"];

    /// <summary>The Start menu's apps, read once and again every ten minutes.</summary>
    public static IReadOnlyList<InstalledApp> Apps()
    {
        lock (Gate)
        {
            if (_apps != null && (DateTime.UtcNow - _loadedAt).TotalMinutes < 10) return _apps;
        }
        var list = ReadStartMenu();
        lock (Gate)
        {
            if (list.Count > 0 || _apps == null) { _apps = list; _loadedAt = DateTime.UtcNow; }
            return _apps;
        }
    }

    /// <summary>The list as last read, without waiting for a new read. Empty before the first one.</summary>
    public static IReadOnlyList<InstalledApp> KnownApps { get { lock (Gate) return _apps ?? []; } }

    /// <summary>Reads the list in the background, so the first spoken "open" does not wait for it.</summary>
    public static void Preload() => _ = Task.Run(Apps);

    private static List<InstalledApp> ReadStartMenu()
    {
        var result = new List<InstalledApp>();
        // The Shell objects want a single-threaded apartment.
        var t = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return;
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                foreach (dynamic item in folder.Items())
                {
                    string name = item.Name;
                    string id = item.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                    if (name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue; // web links
                    string file = item.ExtendedProperty("System.Link.TargetParsingPath") as string ?? "";
                    result.Add(new InstalledApp(name, id, file));
                }
            }
            catch (Exception) { }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join(TimeSpan.FromSeconds(10));
        return result;
    }

    /// <summary>The program to start for a spoken app name, or null when no app is close enough.</summary>
    public static AppMatch? Resolve(string spoken) => Resolve(spoken, Apps());

    public static AppMatch? Resolve(string spoken, IReadOnlyList<InstalledApp> apps)
    {
        string said = Words(spoken);
        if (said.Length == 0) return null;
        if (BrowserWords.Contains(said) || BrowserWords.Contains(Words(spoken, stripGeneric: true)))
            return DefaultBrowser();

        var best = Best(spoken, apps.Select(a => a.Name));
        if (best is not { } b) return null;
        var app = apps.First(a => a.Name == b.Name);
        // Programs that run commands are never started this way, matched or not.
        if (Claudive.Core.Safety.SafetyGate.CheckStartMenuApp(app.Name, app.AppId) != null) return null;
        return new AppMatch(app.Name, "explorer.exe", "shell:AppsFolder\\" + app.AppId, b.Score, b.Score >= 0.999);
    }

    /// <summary>The closest of the given names to what was said, with its score, or null below the threshold.</summary>
    public static (string Name, double Score)? Best(string spoken, IEnumerable<string> names)
    {
        var said = Keys(spoken);
        if (said.Count == 0) return null;
        string first = said[0].Length > 0 ? said[0][..1] : "";
        (string Name, double Score, bool SameFirst)? best = null;
        foreach (var name in names)
        {
            double score = 0;
            foreach (var k in Keys(name))
                foreach (var s in said)
                    score = Math.Max(score, Similarity(s, k));
            if (score < Threshold) continue;
            bool sameFirst = Keys(name).Any(k => k.StartsWith(first, StringComparison.Ordinal));
            if (best is not { } cur || score > cur.Score + 1e-9
                || (Math.Abs(score - cur.Score) < 1e-9 && (sameFirst && !cur.SameFirst || sameFirst == cur.SameFirst && name.Length < cur.Name.Length)))
                best = (name, score, sameFirst);
        }
        return best is { } r ? (r.Name, r.Score) : null;
    }

    /// <summary>The forms a name is compared in: as said, and without vendor and generic words.</summary>
    private static List<string> Keys(string name)
    {
        var keys = new List<string>();
        string all = Squash(Words(name));
        string core = Squash(Words(name, stripGeneric: true));
        if (all.Length > 0) keys.Add(all);
        if (core.Length > 0 && core != all) keys.Add(core);
        return keys;
    }

    /// <summary>How alike two squashed names are, from 0 to 1, by spelling, start and sound.</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        int max = Math.Max(a.Length, b.Length);
        double score = max >= 4 ? 1.0 - (double)Distance(a, b) / max : 0;
        // A name cut short ("anti gravit" for "antigravity").
        if (a.Length >= 5 && b.StartsWith(a, StringComparison.Ordinal) && a.Length >= 0.6 * b.Length) score = Math.Max(score, 0.9);
        string pa = Sound(a), pb = Sound(b);
        if (pa.Length >= 3 && pa == pb) score = Math.Max(score, 0.88);
        return score;
    }

    /// <summary>A rough key for how a word sounds: alike-sounding letters merged, vowels dropped after the first letter.</summary>
    public static string Sound(string s)
    {
        s = new string(s.ToLowerInvariant().Where(char.IsLetter).ToArray());
        if (s.Length == 0) return "";
        s = s.Replace("ph", "f").Replace("wh", "w").Replace("ck", "k").Replace("gh", "").Replace("th", "t").Replace("sh", "s")
             .Replace("x", "ks").Replace("q", "k").Replace("c", "k").Replace("z", "s");
        var sb = new StringBuilder();
        sb.Append(s[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? 'a' : s[0]);
        for (int i = 1; i < s.Length; i++)
        {
            char c = s[i];
            if (c is 'a' or 'e' or 'i' or 'o' or 'u' or 'y' or 'h' or 'w') continue;
            if (sb[^1] == c) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string Words(string text, bool stripGeneric = false)
    {
        var sb = new StringBuilder();
        foreach (char c in (text ?? "").ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).AsEnumerable();
        if (stripGeneric) words = words.Where(w => !Generic.Contains(w) && !Vendors.Contains(w));
        return string.Join(' ', words);
    }

    private static string Squash(string words) => words.Replace(" ", "");

    public static int Distance(string a, string b)
    {
        var d = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) d[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = d[0];
            d[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return d[b.Length];
    }

    /// <summary>The browser Windows opens web links with.</summary>
    public static AppMatch DefaultBrowser()
    {
        string? progId = null;
        foreach (var scheme in new[] { "https", "http" })
        {
            progId = Registry.GetValue($@"HKEY_CURRENT_USER\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{scheme}\UserChoice", "ProgId", null) as string;
            if (!string.IsNullOrEmpty(progId)) break;
        }
        string? exe = null;
        if (!string.IsNullOrEmpty(progId) && Registry.GetValue($@"HKEY_CLASSES_ROOT\{progId}\shell\open\command", "", null) is string cmd)
        {
            cmd = cmd.Trim();
            exe = cmd.StartsWith('"') ? cmd[1..cmd.IndexOf('"', 1)] : cmd.Split(' ')[0];
            if (!File.Exists(exe)) exe = null;
        }
        string name = BrowserName(progId, exe);
        // Without a known program, a web page still opens in the default browser.
        return exe != null
            ? new AppMatch(name, exe, "", 1, true)
            : new AppMatch(name, "https://www.google.com", "", 1, true);
    }

    private static string BrowserName(string? progId, string? exe)
    {
        string p = (progId ?? "") + " " + Path.GetFileNameWithoutExtension(exe ?? "");
        if (p.Contains("edge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (p.Contains("chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (p.Contains("firefox", StringComparison.OrdinalIgnoreCase)) return "Firefox";
        if (p.Contains("brave", StringComparison.OrdinalIgnoreCase)) return "Brave";
        if (p.Contains("opera", StringComparison.OrdinalIgnoreCase)) return "Opera";
        return "your default browser";
    }

    /// <summary>Starts a matched app.</summary>
    public static void Start(AppMatch m)
    {
        using var p = Process.Start(new ProcessStartInfo(m.FileName) { Arguments = m.Arguments, UseShellExecute = true });
    }
}
