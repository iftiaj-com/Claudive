using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace Claudive.Core.Brain;

public sealed record ClaudeLaunch(
    string Exe, string Model, string SystemPrompt, string McpConfigPath, string AllowedTools,
    string? ResumeSessionId, bool AllowApiKey, string? Effort = null);

/// <summary>
/// One running "claude -p" process, spoken to over stream-json on stdin and stdout.
/// The process is the stock CLI and uses whatever login it already holds.
/// </summary>
public sealed class ClaudeSession : IDisposable
{
    public event Action<CliEvent>? Event;
    public event Action<string>? ErrorLine;
    public event Action? Exited;

    private Process? _process;
    private StreamWriter? _stdin;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _requestSeq;
    private volatile bool _disposed;

    public string? SessionId { get; private set; }
    public string Model { get; private set; } = "";
    public string Effort { get; private set; } = "";
    public bool IsRunning => _process is { HasExited: false };

    public static List<string> BuildArguments(ClaudeLaunch l)
    {
        var args = new List<string>
        {
            "-p",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--verbose",
            "--include-partial-messages",
            "--model", l.Model,
            "--system-prompt", l.SystemPrompt,
            // No built-in tools (no shell, no file edits). Claude gets Claudive's PC tools and nothing else.
            "--tools", "",
            "--mcp-config", l.McpConfigPath,
            "--strict-mcp-config",
            // The user's own plugins, skills and CLAUDE.md are not loaded: smaller prompt, faster turns.
            "--setting-sources", "",
            "--disable-slash-commands",
            "--allowedTools", l.AllowedTools,
            "--permission-mode", "dontAsk",
        };
        if (!string.IsNullOrEmpty(l.Effort))
        {
            args.Add("--effort");
            args.Add(l.Effort);
        }
        if (!string.IsNullOrEmpty(l.ResumeSessionId))
        {
            args.Add("--resume");
            args.Add(l.ResumeSessionId);
        }
        return args;
    }

    public void Start(ClaudeLaunch launch)
    {
        TimingTrace.Write("claude process starting");
        var psi = new ProcessStartInfo(launch.Exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppPaths.WorkDir,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in BuildArguments(launch)) psi.ArgumentList.Add(a);
        ClaudeCli.CleanEnvironment(psi, launch.AllowApiKey);

        Model = launch.Model;
        Effort = launch.Effort ?? "";
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.Exited += (_, _) => { if (!_disposed) Exited?.Invoke(); };
        p.Start();
        _process = p;
        _stdin = p.StandardInput;
        _stdin.AutoFlush = false;

        _ = Task.Run(() => ReadLoopAsync(p.StandardOutput, line =>
        {
            TimingTrace.Event(line);
            var ev = CliEventParser.Parse(line);
            if (ev == null) return;
            if (ev is InitEvent init) SessionId = init.SessionId;
            Event?.Invoke(ev);
        }));
        _ = Task.Run(() => ReadLoopAsync(p.StandardError, line => ErrorLine?.Invoke(line)));
    }

    private async Task ReadLoopAsync(StreamReader reader, Action<string> onLine)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (_disposed) break;
                try { onLine(line); }
                catch
                {
                    // A handler that throws must not end the read loop.
                }
            }
        }
        catch (Exception) when (_disposed || _process is not { HasExited: false })
        {
            // The pipe closes when the process ends.
        }
    }

    /// <summary>Sends a user turn. A screenshot, when given, rides along as an image block.</summary>
    public Task SendUserAsync(string text, byte[]? jpeg, byte[]? camera = null)
    {
        TimingTrace.Write("request sent to claude" + (jpeg != null ? $" with a {jpeg.Length / 1024} KB screenshot" : "") + (camera != null ? $" and a {camera.Length / 1024} KB camera picture" : ""));
        var content = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
        foreach (var img in new[] { jpeg, camera })
        {
            if (img == null) continue;
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(img) },
            });
        }
        return WriteLineAsync(new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
        });
    }

    /// <summary>Asks the CLI to drop the turn in progress. The session itself stays open.</summary>
    public Task InterruptAsync() => WriteLineAsync(new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = "cd-" + Interlocked.Increment(ref _requestSeq),
        ["request"] = new JsonObject { ["subtype"] = "interrupt" },
    });

    private async Task WriteLineAsync(JsonObject message)
    {
        var stdin = _stdin;
        if (stdin == null || !IsRunning) throw new InvalidOperationException("The claude process is not running.");
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await stdin.WriteAsync(message.ToJsonString()).ConfigureAwait(false);
            await stdin.WriteAsync('\n').ConfigureAwait(false);
            await stdin.FlushAsync().ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    public void Kill()
    {
        try { if (_process is { HasExited: false } p) p.Kill(entireProcessTree: true); }
        catch
        {
            // Already gone.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stdin?.Close(); } catch { }
        Kill();
        _process?.Dispose();
    }
}
