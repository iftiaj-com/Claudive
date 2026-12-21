using System.IO;
using System.Text.Json;

namespace Claudive.Core.Brain;

/// <summary>
/// The plan's use as the claude program last reported it (the 5-hour and weekly windows), with
/// the notice and the pause-and-ask levels from Settings > Brain > Usage. Each level fires once
/// per window until that window resets.
/// </summary>
public sealed class PlanUsage
{
    private readonly string? _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private State _state = new();

    private sealed class State
    {
        public List<PlanWindow> Windows { get; set; } = [];
        public DateTimeOffset? Seen { get; set; }
        /// <summary>"window@reset" keys already told about, and already approved to go on.</summary>
        public List<string> Noticed { get; set; } = [];
        public List<string> Approved { get; set; } = [];
    }

    public PlanUsage(string? path = null, Func<DateTimeOffset>? now = null)
    {
        _path = path;
        _now = now ?? (() => DateTimeOffset.Now);
        try
        {
            if (_path != null && File.Exists(_path)) _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _state = new(); }
    }

    /// <summary>The windows not yet reset, most used first.</summary>
    public IReadOnlyList<PlanWindow> Windows
    {
        get
        {
            lock (_lock)
            {
                var now = _now();
                return _state.Windows.Where(w => w.Resets is not { } r || r > now).OrderByDescending(w => w.Used).ToList();
            }
        }
    }

    /// <summary>When the numbers were last reported.</summary>
    public DateTimeOffset? Seen { get { lock (_lock) return _state.Seen; } }

    public void Update(PlanUsageEvent e)
    {
        if (e.Windows.Count == 0) return;
        lock (_lock)
        {
            foreach (var w in e.Windows)
            {
                _state.Windows.RemoveAll(x => x.Id == w.Id);
                _state.Windows.Add(w);
            }
            _state.Seen = _now();
            Save();
        }
    }

    private static string Key(PlanWindow w) => $"{w.Id}@{w.Resets?.ToUnixTimeSeconds()}";

    /// <summary>A notice the first time a window reaches the level (in percent). 0 is off.</summary>
    public string? Notice(int level)
    {
        if (level <= 0) return null;
        lock (_lock)
        {
            var w = Windows.FirstOrDefault(x => x.Used * 100 >= level && !_state.Noticed.Contains(Key(x)));
            if (w == null) return null;
            _state.Noticed.Add(Key(w));
            Trim(_state.Noticed);
            Save();
            return $"Your plan's {Label(w.Id)} use is at {Percent(w.Used)}. {ResetText(w)}";
        }
    }

    /// <summary>The window past the level that the user has not said to go on with yet. 0 is off.</summary>
    public PlanWindow? NeedsAsk(int level)
    {
        if (level <= 0) return null;
        lock (_lock) return Windows.FirstOrDefault(x => x.Used * 100 >= level && !_state.Approved.Contains(Key(x)));
    }

    /// <summary>The user said to go on: no more asking for this window until it resets.</summary>
    public void Approve(PlanWindow w)
    {
        lock (_lock)
        {
            _state.Approved.Add(Key(w));
            Trim(_state.Approved);
            Save();
        }
    }

    /// <summary>One line for the bar and Settings, e.g. "5-hour 12% · weekly 40%".</summary>
    public string? Summary()
    {
        var ws = Windows.OrderBy(w => Order(w.Id)).ToList();
        return ws.Count == 0 ? null : string.Join(" \u00B7 ", ws.Select(w => $"{Label(w.Id)} {Percent(w.Used)}"));
    }

    public string ResetText(PlanWindow w)
    {
        if (w.Resets is not { } r) return "";
        var local = r.ToLocalTime();
        var now = _now().ToLocalTime();
        string when = local.Date == now.Date ? local.ToString("h:mm tt") : local.Date == now.Date.AddDays(1) ? "tomorrow " + local.ToString("h:mm tt") : local.ToString("ddd h:mm tt");
        return $"It resets {when}.";
    }

    public static string Label(string id) => id switch
    {
        "five_hour" => "5-hour",
        "seven_day" => "weekly",
        "seven_day_opus" => "weekly Opus",
        "seven_day_sonnet" => "weekly Sonnet",
        _ => id.Replace('_', ' '),
    };

    private static int Order(string id) => id == "five_hour" ? 0 : id.StartsWith("seven_day", StringComparison.Ordinal) ? 1 : 2;

    public static string Percent(double used) => $"{Math.Round(used * 100)}%";

    private static void Trim(List<string> keys) { if (keys.Count > 40) keys.RemoveRange(0, keys.Count - 40); }

    private void Save()
    {
        if (_path == null) return;
        try { File.WriteAllText(_path, JsonSerializer.Serialize(_state)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
