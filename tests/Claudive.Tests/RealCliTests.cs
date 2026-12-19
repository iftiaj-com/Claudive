using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Claudive.Core;
using Claudive.Core.Brain;
using Claudive.Core.Tools;

namespace Claudive.Tests;

/// <summary>
/// Starts the installed claude program against the tool server. It is opt-in, because it runs a
/// real program: set CLAUDIVE_REAL_CLI=1. With CLAUDIVE_REAL_CLI_OUT set, what was seen is written to that file.
/// </summary>
public class RealCliTests
{
    [Fact]
    public async Task The_installed_claude_program_connects_to_the_tool_server()
    {
        if (Environment.GetEnvironmentVariable("CLAUDIVE_REAL_CLI") != "1") return;

        string? exe = ClaudeCli.Locate(new AppSettings());
        Assert.NotNull(exe);

        await using var server = new McpServer();
        server.Register(new McpTool("look", "Test tool. Returns the word ok.", new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
            (_, _) => Task.FromResult(ToolResult.Text("ok"))));
        var methods = new ConcurrentQueue<string>();
        server.MethodCalled += methods.Enqueue;
        await server.StartAsync();

        string config = Path.Combine(Path.GetTempPath(), "claudive-mcp-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(config, server.BuildMcpConfigJson());
        var seen = new ConcurrentQueue<string>();
        InitEvent? init = null;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var session = new ClaudeSession();
            session.Event += e =>
            {
                switch (e)
                {
                    case InitEvent i:
                        init = i;
                        seen.Enqueue($"init: cli {i.Version}, model {i.Model}, tools [{string.Join(",", i.Tools)}], servers [{string.Join(",", i.McpServers.Select(s => s.Name + "=" + s.Status))}]");
                        break;
                    case AssistantEvent a:
                        seen.Enqueue($"assistant: error={a.Error ?? "none"} text=\"{a.Text}\" tokens={a.Usage?.Total}");
                        break;
                    case ResultEvent r:
                        seen.Enqueue($"result: is_error={r.IsError} reason={r.TerminalReason} text=\"{r.Text}\"");
                        done.TrySetResult();
                        break;
                }
            };
            session.Exited += () => done.TrySetResult();
            session.Start(new ClaudeLaunch(exe!, "haiku", "You are a connection test. Reply with the single word: ready.", config, "mcp__pc", null, false));
            await session.SendUserAsync("Reply with the single word: ready.", null);
            await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(90)));
            await Task.Delay(500);
        }
        finally
        {
            File.Delete(config);
            string? outFile = Environment.GetEnvironmentVariable("CLAUDIVE_REAL_CLI_OUT");
            if (!string.IsNullOrEmpty(outFile))
                await File.WriteAllLinesAsync(outFile, seen.Append("server saw: " + string.Join(", ", methods)));
        }

        Assert.NotNull(init);
        Assert.Contains(init!.McpServers, s => s.Name == "pc");
        Assert.Contains("initialize", methods);
        Assert.Contains("tools/list", methods);
    }
}
