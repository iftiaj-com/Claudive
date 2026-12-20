using System.Drawing;
using System.IO;
using System.Text.Json;
using Claudive.Core.Screen;

namespace Claudive.Core.Tools;

/// <summary>A shape drawn on the overlay. Positions are real desktop pixels.</summary>
public sealed record Annotation(string Type, Rectangle Bounds, Point? To, string? Text, string? Color);

/// <summary>What the tools need from the visible app: the overlay, captions and the confirm prompt.</summary>
public interface IAgentUi
{
    void ShowClick(int x, int y);
    void ShowAnnotations(IReadOnlyList<Annotation> shapes, double seconds, bool clearFirst);
    void ShowCaption(string text, bool speak);
    /// <summary>Asks the user to allow a step. False on "no" and on timeout.</summary>
    Task<bool> ConfirmAsync(string question, CancellationToken ct);
    /// <summary>Shows a short countdown before a step. True when it ran out without the user stopping it.</summary>
    Task<bool> CountdownAsync(string question, int seconds, CancellationToken ct) => ConfirmAsync(question, ct);
}

/// <summary>A screenshot plus a text summary of the screen, ready to send to Claude.</summary>
public sealed record Observation(string Text, byte[] Jpeg, ScreenFrame Frame, nint ForegroundHandle = 0);

/// <summary>Named tasks the user asked Claudive to remember.</summary>
public sealed class Routines
{
    private readonly string _path;
    private readonly object _lock = new();
    private Dictionary<string, string> _items;

    public Routines(string? path = null)
    {
        _path = path ?? AppPaths.RoutinesFile;
        try
        {
            _items = File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? new()
                : new();
        }
        catch { _items = new(); }
        _items = new Dictionary<string, string>(_items, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> Names() { lock (_lock) return _items.Keys.OrderBy(k => k).ToList(); }
    public string? Get(string name) { lock (_lock) return _items.GetValueOrDefault(name.Trim()); }

    public void Save(string name, string steps)
    {
        lock (_lock) { _items[name.Trim()] = steps; Persist(); }
    }

    public bool Delete(string name)
    {
        lock (_lock)
        {
            bool removed = _items.Remove(name.Trim());
            if (removed) Persist();
            return removed;
        }
    }

    private void Persist() =>
        File.WriteAllText(_path, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
}

/// <summary>
/// A plain text record of what Claudive did. Kept on this PC only.
/// No screenshots, no audio and no typed text are written, only the kind of each step.
/// </summary>
public sealed class ActionLog
{
    private readonly object _lock = new();
    private readonly string _dir;

    public ActionLog(string? dir = null) => _dir = dir ?? AppPaths.LogsDir;

    public void Write(string line)
    {
        try
        {
            lock (_lock)
            {
                string file = Path.Combine(_dir, $"actions-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss} {line.Replace('\n', ' ')}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never break a task.
        }
    }
}
