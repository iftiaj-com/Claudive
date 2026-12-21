using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Claudive.Core.Safety;
using Claudive.Core.Voice;

namespace Claudive.Core.Memory;

/// <summary>
/// A task the user saved: a follow-up with one person on one platform, or plain steps.
/// Started by its voice trigger, by name, or with Run in Settings.
/// </summary>
public sealed class UserTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Phrases that start it, as said. The name always counts too.</summary>
    public List<string> Triggers { get; set; } = [];
    /// <summary>whatsapp | telegram | gmail | outlook | other | "" (no messaging)</summary>
    public string Platform { get; set; } = "";
    /// <summary>Who it is with and how to find them: a chat name, a phone number or an email address.</summary>
    public string Contact { get; set; } = "";
    /// <summary>The user's own account to send from (email address), when it matters.</summary>
    public string SendFrom { get; set; } = "";
    /// <summary>Why: the goal of the task.</summary>
    public string Why { get; set; } = "";
    /// <summary>What happened so far: a short dated brief, kept up to date after each run.</summary>
    public string SoFar { get; set; } = "";
    /// <summary>Extra steps or notes, as plain instructions. Old routines land here.</summary>
    public string Steps { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime? LastRun { get; set; }

    public static readonly (string Id, string Name)[] Platforms =
        [("", "None"), ("whatsapp", "WhatsApp"), ("telegram", "Telegram"), ("gmail", "Gmail"), ("outlook", "Outlook"), ("other", "Other")];

    public static string PlatformName(string id) => Platforms.FirstOrDefault(p => p.Id == id, (Id: "", Name: id)).Name;

    /// <summary>All the task says, for Claude, in plain lines.</summary>
    public string Describe()
    {
        var lines = new List<string> { $"Task: {Name}" };
        if (Platform.Length > 0) lines.Add("Platform: " + PlatformName(Platform));
        if (Contact.Length > 0) lines.Add("Contact: " + Contact);
        if (SendFrom.Length > 0) lines.Add("Send from (the user's account): " + SendFrom);
        if (Why.Length > 0) lines.Add("Why: " + Why);
        if (SoFar.Length > 0) lines.Add("What happened so far:\n" + SoFar);
        if (Steps.Length > 0) lines.Add("Extra steps:\n" + Steps);
        if (LastRun is { } r) lines.Add($"Last run: {r:MMM d, h:mm tt}");
        return string.Join("\n", lines);
    }
}

/// <summary>The user's tasks, kept encrypted on this PC (see <see cref="SecureFile"/>).</summary>
public sealed partial class TaskStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private List<UserTask> _items = [];
    public event Action? Changed;

    public TaskStore(string? path = null, string? oldRoutinesPath = null)
    {
        _path = path ?? AppPaths.TasksFile;
        try
        {
            if (SecureFile.ReadText(_path) is { } json)
                _items = JsonSerializer.Deserialize<List<UserTask>>(json) ?? [];
        }
        catch (JsonException) { _items = []; }
        MigrateRoutines(oldRoutinesPath ?? (path == null ? AppPaths.RoutinesFile : null));
    }

    /// <summary>Routines from earlier versions become tasks with steps, and the plain file is removed once they are saved.</summary>
    private void MigrateRoutines(string? file)
    {
        if (file == null || !File.Exists(file)) return;
        Dictionary<string, string>? old;
        try { old = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)); }
        catch (Exception e) when (e is JsonException or IOException) { return; }
        lock (_lock)
        {
            foreach (var (name, steps) in old ?? [])
                if (!_items.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    _items.Add(new UserTask { Name = name.Trim(), Steps = steps, Triggers = [name.Trim()] });
            Persist();
        }
        if (SecureFile.ReadText(_path) != null) File.Delete(file); // only once the encrypted copy reads back
    }

    public IReadOnlyList<UserTask> All() { lock (_lock) return _items.Select(Clone).ToList(); }
    public IReadOnlyList<UserTask> Enabled() { lock (_lock) return _items.Where(t => t.Enabled).Select(Clone).ToList(); }

    public UserTask? Get(string idOrName)
    {
        string k = (idOrName ?? "").Trim();
        lock (_lock)
        {
            var t = _items.FirstOrDefault(x => x.Id == k)
                    ?? _items.FirstOrDefault(x => x.Name.Equals(k, StringComparison.OrdinalIgnoreCase))
                    ?? _items.FirstOrDefault(x => Similarity(Key(x.Name), Key(k)) >= 0.85);
            return t == null ? null : Clone(t);
        }
    }

    /// <summary>Adds the task, or replaces the one with the same id.</summary>
    public UserTask Save(UserTask task)
    {
        task.Name = task.Name.Trim();
        task.Triggers = task.Triggers.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lock (_lock)
        {
            int i = _items.FindIndex(x => x.Id == task.Id);
            if (i >= 0) _items[i] = Clone(task); else _items.Add(Clone(task));
            Persist();
        }
        Changed?.Invoke();
        return task;
    }

    public bool Delete(string id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _items.RemoveAll(x => x.Id == id) > 0;
            if (removed) Persist();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    public void SetEnabled(string id, bool on)
    {
        lock (_lock)
        {
            var t = _items.FirstOrDefault(x => x.Id == id);
            if (t == null || t.Enabled == on) return;
            t.Enabled = on;
            Persist();
        }
        Changed?.Invoke();
    }

    public void MarkRun(string id)
    {
        lock (_lock)
        {
            var t = _items.FirstOrDefault(x => x.Id == id);
            if (t == null) return;
            t.LastRun = DateTime.Now;
            Persist();
        }
    }

    private void Persist() => SecureFile.WriteText(_path, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = false }));

    private static UserTask Clone(UserTask t) => JsonSerializer.Deserialize<UserTask>(JsonSerializer.Serialize(t))!;

    // ------------------------------------------------------------ starting a task by voice

    /// <summary>
    /// The enabled task a request names, or null. The request must be the trigger (or the name)
    /// and little else; "run", "do", "start" and "please" around it are fine. Speech-recognition
    /// slips are allowed ("tabi" for "Tabby") by comparing how the words are spelled, loosely.
    /// When two tasks are about as close, none is picked and Claude decides.
    /// </summary>
    public UserTask? Match(string request)
    {
        string said = Key(StripFiller(request));
        if (said.Length < 6) return null;
        var scored = Enabled()
            .Select(t => (Task: t, Score: t.Triggers.Append(t.Name).Where(p => p.Length > 0).Max(p => Similarity(Key(StripFiller(p)), said))))
            .OrderByDescending(x => x.Score).ToList();
        if (scored.Count == 0 || scored[0].Score < MatchThreshold) return null;
        if (scored.Count > 1 && scored[1].Score > scored[0].Score - 0.06) return null; // too close to call
        return scored[0].Task;
    }

    public const double MatchThreshold = 0.82;

    [GeneratedRegex(@"^(?:(?:hey|hi|ok|okay)\s+claude\s+|please\s+|can you\s+|could you\s+|now\s+)*(?:(?:run|start|do|begin)\s+(?:the\s+|my\s+)?(?:task\s+)?(?:called\s+|named\s+)?|task\s+)?", RegexOptions.IgnoreCase)]
    private static partial Regex Filler();

    private static string StripFiller(string text)
    {
        string n = VoiceRouter.Normalize(text);
        n = Filler().Replace(n, "");
        n = Regex.Replace(n, @"\s+(?:please|now|for me)$", "");
        return n.Trim();
    }

    /// <summary>A spelling key that forgives common speech slips: no spaces, doubled letters and silent endings folded.</summary>
    internal static string Key(string text)
    {
        string n = VoiceRouter.Normalize(text).Replace(" ", "");
        n = Regex.Replace(n, @"(.)\1+", "$1");          // tabby -> taby, follow -> folow
        n = n.Replace("ph", "f").Replace("ck", "k").Replace("ie", "y").Replace("ey", "y");
        return n;
    }

    /// <summary>1 for the same, 0 for nothing alike (edit distance over the longer length).</summary>
    internal static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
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
        return 1.0 - (double)d[b.Length] / Math.Max(a.Length, b.Length);
    }
}
