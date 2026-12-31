using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Claudive.Core.Tools;

/// <summary>What a tool gives back: text and image blocks, in the MCP content format.</summary>
public sealed class ToolResult
{
    public List<JsonObject> Content { get; } = [];
    public bool IsError { get; set; }

    /// <summary>True when part of what was asked was left undone, so the task must not be closed as finished.</summary>
    public bool Unfinished { get; set; }

    public static ToolResult Text(string text) => new ToolResult().AddText(text);
    public static ToolResult Error(string text) => new ToolResult { IsError = true }.AddText(text);

    public ToolResult AddText(string text)
    {
        Content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        return this;
    }

    public ToolResult AddJpeg(byte[] jpeg)
    {
        Content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(jpeg), ["mimeType"] = "image/jpeg" });
        return this;
    }

    public ToolResult PrependText(string text)
    {
        Content.Insert(0, new JsonObject { ["type"] = "text", ["text"] = text });
        return this;
    }

    public string AllText() => string.Join("\n", Content.Where(c => (string?)c["type"] == "text").Select(c => (string?)c["text"]));
}

public sealed record McpTool(string Name, string Description, JsonObject InputSchema, Func<JsonObject, CancellationToken, Task<ToolResult>> Handler);

/// <summary>
/// A small MCP server (Streamable HTTP, JSON responses) that the claude CLI connects to.
/// It listens on loopback only, on a random port, and wants a bearer token that changes every run.
/// </summary>
public sealed class McpServer : IAsyncDisposable
{
    public const string ServerName = "pc";
    private readonly Dictionary<string, McpTool> _tools = new(StringComparer.Ordinal);
    private WebApplication? _app;

    public int Port { get; private set; }
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public string Url => $"http://127.0.0.1:{Port}/mcp";
    public IReadOnlyCollection<McpTool> Tools => _tools.Values;

    /// <summary>Raised with the method name of each message that arrives. For diagnostics and tests.</summary>
    public event Action<string>? MethodCalled;

    public void Register(McpTool tool) => _tools[tool.Name] = tool;

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.Map("/mcp", HandleHttpAsync);
        await _app.StartAsync().ConfigureAwait(false);

        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Port = new Uri(address).Port;
    }

    /// <summary>The JSON handed to "claude --mcp-config".</summary>
    public string BuildMcpConfigJson() => new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            [ServerName] = new JsonObject
            {
                ["type"] = "http",
                ["url"] = Url,
                ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + Token },
            },
        },
    }.ToJsonString();

    private async Task HandleHttpAsync(HttpContext ctx)
    {
        // Only the claude CLI on this PC may talk to the tools.
        string auth = ctx.Request.Headers.Authorization.ToString();
        bool tokenOk = auth.StartsWith("Bearer ", StringComparison.Ordinal) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(auth[7..]), Encoding.UTF8.GetBytes(Token));
        string origin = ctx.Request.Headers.Origin.ToString();
        bool originOk = origin.Length == 0 || origin.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || origin.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase);
        if (!tokenOk || !originOk) { ctx.Response.StatusCode = 401; return; }

        if (HttpMethods.IsDelete(ctx.Request.Method)) { ctx.Response.StatusCode = 200; return; }
        if (!HttpMethods.IsPost(ctx.Request.Method)) { ctx.Response.StatusCode = 405; return; }

        JsonNode? body;
        try { body = await JsonNode.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted).ConfigureAwait(false); }
        catch (JsonException) { body = null; }

        JsonNode? reply;
        if (body is JsonArray batch)
        {
            var replies = new JsonArray();
            foreach (var item in batch)
            {
                var r = await HandleAsync(item, ctx.RequestAborted).ConfigureAwait(false);
                if (r != null) replies.Add(r);
            }
            reply = replies.Count > 0 ? replies : null;
        }
        else
        {
            reply = await HandleAsync(body, ctx.RequestAborted).ConfigureAwait(false);
        }

        if (reply == null) { ctx.Response.StatusCode = 202; return; }
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(reply.ToJsonString(), ctx.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Handles one JSON-RPC message. Returns null for notifications, which get no reply.</summary>
    public async Task<JsonNode?> HandleAsync(JsonNode? message, CancellationToken ct)
    {
        if (message is not JsonObject msg) return RpcError(null, -32700, "Parse error");
        JsonNode? id = msg["id"]?.DeepClone();
        string method = (string?)msg["method"] ?? "";
        MethodCalled?.Invoke(method);
        if (id == null) return null; // a notification, or a response we did not ask for

        try
        {
            switch (method)
            {
                case "initialize":
                    return RpcResult(id, new JsonObject
                    {
                        ["protocolVersion"] = (string?)msg["params"]?["protocolVersion"] ?? "2025-06-18",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "claudive-pc", ["version"] = "0.1.2" },
                    });
                case "ping":
                    return RpcResult(id, new JsonObject());
                case "tools/list":
                    var list = new JsonArray();
                    foreach (var t in _tools.Values)
                        list.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.InputSchema.DeepClone() });
                    return RpcResult(id, new JsonObject { ["tools"] = list });
                case "resources/list":
                    return RpcResult(id, new JsonObject { ["resources"] = new JsonArray() });
                case "prompts/list":
                    return RpcResult(id, new JsonObject { ["prompts"] = new JsonArray() });
                case "tools/call":
                    string name = (string?)msg["params"]?["name"] ?? "";
                    if (!_tools.TryGetValue(name, out var tool)) return RpcError(id, -32602, $"Unknown tool: {name}");
                    var args = msg["params"]?["arguments"] as JsonObject ?? new JsonObject();
                    ToolResult result;
                    var toolClock = System.Diagnostics.Stopwatch.StartNew();
                    Claudive.Core.Brain.TimingTrace.Write("tool " + name + " called");
                    try { result = await tool.Handler(args, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { result = ToolResult.Error("Stopped by the user. Do not go on with this task."); }
                    catch (Exception ex) { result = ToolResult.Error($"{name} failed: {ex.Message}"); }
                    var content = new JsonArray();
                    foreach (var c in result.Content) content.Add(c.DeepClone());
                    if (Claudive.Core.Brain.TimingTrace.Listener != null)
                        Claudive.Core.Brain.TimingTrace.Write($"tool {name} done in {toolClock.ElapsedMilliseconds} ms, {content.ToJsonString().Length / 1024} KB back");
                    return RpcResult(id, new JsonObject { ["content"] = content, ["isError"] = result.IsError });
                default:
                    return RpcError(id, -32601, $"Method not found: {method}");
            }
        }
        catch (Exception ex)
        {
            return RpcError(id, -32603, ex.Message);
        }
    }

    private static JsonObject RpcResult(JsonNode id, JsonObject result) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject RpcError(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    public async ValueTask DisposeAsync()
    {
        if (_app != null)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _app.StopAsync(limit.Token).ConfigureAwait(false);
            }
            catch { }
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }
}
