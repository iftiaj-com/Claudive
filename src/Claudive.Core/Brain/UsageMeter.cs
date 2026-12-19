using System.IO;
using System.Text.Json;

namespace Claudive.Core.Brain;

/// <summary>
/// Counts the tokens Claudive spends, per session and per day. The numbers come from the
/// CLI's own messages. They are Claudive's share only, not the whole subscription.
/// </summary>
public sealed class UsageMeter
{
    private readonly string _path;
    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private readonly Dictionary<string, TokenUsage> _perMessage = new();

    private sealed class DayRecord
    {
        public string Date { get; set; } = "";
        public long Input { get; set; }
        public long Output { get; set; }
        public long CacheRead { get; set; }
        public long CacheWrite { get; set; }
        public int Turns { get; set; }
        public int Calls { get; set; }
    }

    private DayRecord _day = new();

    public TokenUsage Session { get; private set; } = TokenUsage.Zero;
    public int SessionTurns { get; private set; }
    public int SessionCalls { get; private set; }

    public UsageMeter(string? path = null, Func<DateTime>? now = null)
    {
        _path = path ?? AppPaths.UsageFile;
        _now = now ?? (() => DateTime.Now);
        try
        {
            if (File.Exists(_path)) _day = JsonSerializer.Deserialize<DayRecord>(File.ReadAllText(_path)) ?? new();
        }
        catch { _day = new(); }
        Roll();
    }

    public TokenUsage Today { get { lock (_lock) { Roll(); return new(_day.Input, _day.Output, _day.CacheRead, _day.CacheWrite); } } }
    public int TodayTurns { get { lock (_lock) { Roll(); return _day.Turns; } } }

    /// <summary>
    /// Records the usage of one model call. The CLI can report the same message more than once
    /// while it streams, so only the growth since the last report is added.
    /// </summary>
    public void Record(string messageId, TokenUsage usage)
    {
        lock (_lock)
        {
            Roll();
            var before = TokenUsage.Zero;
            bool seen = false;
            if (messageId.Length > 0 && _perMessage.TryGetValue(messageId, out var previous))
            {
                seen = true;
                before = previous;
            }
            var delta = new TokenUsage(
                Math.Max(0, usage.Input - before.Input), Math.Max(0, usage.Output - before.Output),
                Math.Max(0, usage.CacheRead - before.CacheRead), Math.Max(0, usage.CacheWrite - before.CacheWrite));
            if (messageId.Length > 0)
            {
                if (_perMessage.Count > 2000) _perMessage.Clear();
                _perMessage[messageId] = usage;
            }
            if (!seen) { SessionCalls++; _day.Calls++; }

            Session += delta;
            _day.Input += delta.Input;
            _day.Output += delta.Output;
            _day.CacheRead += delta.CacheRead;
            _day.CacheWrite += delta.CacheWrite;
        }
    }

    public void TurnDone()
    {
        lock (_lock)
        {
            Roll();
            SessionTurns++;
            _day.Turns++;
            Save();
        }
    }

    public void ResetSession()
    {
        lock (_lock) { Session = TokenUsage.Zero; SessionTurns = 0; SessionCalls = 0; }
    }

    /// <summary>True when the user's own daily cap is reached. A cap of 0 means no cap.</summary>
    public bool OverBudget(long dailyBudget) => dailyBudget > 0 && Today.Billable >= dailyBudget;

    private void Roll()
    {
        string today = _now().ToString("yyyy-MM-dd");
        if (_day.Date != today) _day = new DayRecord { Date = today };
    }

    private void Save()
    {
        try { File.WriteAllText(_path, JsonSerializer.Serialize(_day)); }
        catch
        {
            // The meter is a convenience. A failed write is not worth stopping for.
        }
    }

    public static string Format(long tokens) => tokens switch
    {
        >= 1_000_000 => $"{tokens / 1_000_000.0:0.0}M",
        >= 1_000 => $"{tokens / 1_000.0:0.0}k",
        _ => tokens.ToString(),
    };
}
