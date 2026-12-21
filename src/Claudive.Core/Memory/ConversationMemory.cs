using System.IO;
using System.Text;
using System.Text.Json;
using Claudive.Core.Safety;

namespace Claudive.Core.Memory;

/// <summary>
/// What was asked, done and said in past conversations, so a new conversation starts with the
/// story so far. Kept encrypted on this PC (see <see cref="SecureFile"/>), for 14 days at most.
/// It holds the words of each turn and the kind of each step, never screenshots or audio.
/// Claude's private reasoning is not available to Claudive, so it is not kept.
/// </summary>
public sealed class ConversationMemory
{
    public sealed record Entry(DateTime When, string Who, string Text);

    private readonly string _path;
    private readonly object _lock = new();
    private List<Entry> _items = [];
    public const int KeepDays = 14, KeepEntries = 400, RecallChars = 4000;

    public ConversationMemory(string? path = null)
    {
        _path = path ?? AppPaths.MemoryFile;
        try
        {
            if (SecureFile.ReadText(_path) is { } json) _items = JsonSerializer.Deserialize<List<Entry>>(json) ?? [];
        }
        catch (JsonException) { _items = []; }
    }

    public int Count { get { lock (_lock) return _items.Count; } }

    /// <param name="who">You (the user), Claude, or Did (a step Claudive took).</param>
    public void Add(string who, string text, DateTime? when = null)
    {
        text = (text ?? "").Trim().Replace('\n', ' ');
        if (text.Length == 0) return;
        if (text.Length > 400) text = text[..397] + "...";
        lock (_lock)
        {
            // Steps repeat ("move", "move"): keep one.
            if (_items.Count > 0 && _items[^1].Who == who && _items[^1].Text == text) return;
            _items.Add(new Entry(when ?? DateTime.Now, who, text));
            var cutoff = DateTime.Now.AddDays(-KeepDays);
            _items.RemoveAll(e => e.When < cutoff);
            if (_items.Count > KeepEntries) _items.RemoveRange(0, _items.Count - KeepEntries);
            Persist();
        }
    }

    public void Clear()
    {
        lock (_lock) { _items.Clear(); if (File.Exists(_path)) File.Delete(_path); }
    }

    /// <summary>
    /// The most recent history that fits, oldest first, with dates, for the first request of a new
    /// conversation. Null when there is none.
    /// </summary>
    /// <param name="skipLatest">The request being sent now: left out, since it follows anyway.</param>
    public string? Recall(int maxChars = RecallChars, string? skipLatest = null)
    {
        List<Entry> items;
        lock (_lock) items = [.. _items];
        if (skipLatest != null)
        {
            int last = items.FindLastIndex(e => e.Who == "You");
            if (last >= 0 && skipLatest.StartsWith(items[last].Text.TrimEnd('.'), StringComparison.Ordinal)) items.RemoveRange(last, items.Count - last);
        }
        if (items.Count == 0) return null;
        var lines = new List<string>();
        int used = 0;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var e = items[i];
            string line = $"{e.When:MMM d h:mm tt} {e.Who}: {e.Text}";
            if (used + line.Length + 1 > maxChars) break;
            lines.Add(line);
            used += line.Length + 1;
        }
        lines.Reverse();
        var sb = new StringBuilder();
        sb.AppendLine($"(now: {DateTime.Now:MMM d h:mm tt}; {lines.Count} of {items.Count} entries from the last {KeepDays} days)");
        foreach (var l in lines) sb.AppendLine(l);
        return sb.ToString().TrimEnd();
    }

    private void Persist() => SecureFile.WriteText(_path, JsonSerializer.Serialize(_items));
}
