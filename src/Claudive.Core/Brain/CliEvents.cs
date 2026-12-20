using System.Text.Json;
using System.Text.Json.Nodes;

namespace Claudive.Core.Brain;

/// <summary>One line of the claude CLI's stream-json output, in typed form.</summary>
public abstract record CliEvent;

public sealed record InitEvent(string SessionId, string Model, IReadOnlyList<string> Tools, IReadOnlyList<(string Name, string Status)> McpServers, string Version) : CliEvent;

/// <summary>A piece of the reply as it is being written.</summary>
public sealed record TextDeltaEvent(string Text) : CliEvent;

public sealed record ToolUse(string Id, string Name, JsonObject Input);

public sealed record TokenUsage(long Input, long Output, long CacheRead, long CacheWrite)
{
    public long Total => Input + Output + CacheRead + CacheWrite;
    /// <summary>Tokens that weigh most on limits: fresh input, cache writes and output. Cache reads are cheap.</summary>
    public long Billable => Input + Output + CacheWrite;
    public static TokenUsage Zero { get; } = new(0, 0, 0, 0);
    public static TokenUsage operator +(TokenUsage a, TokenUsage b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheRead + b.CacheRead, a.CacheWrite + b.CacheWrite);
}

/// <summary>A full assistant message: its text, any tool calls, and the tokens that model call used.</summary>
public sealed record AssistantEvent(string MessageId, string Text, IReadOnlyList<ToolUse> ToolUses, TokenUsage? Usage, string? Error) : CliEvent;

/// <summary>
/// Token counts for the model call in progress. The CLI reports them twice: at the start of a
/// message (the output count is then only a few tokens) and at its end, with the final counts.
/// <see cref="MessageId"/> is empty in the closing report; it belongs to the message last started.
/// </summary>
public sealed record UsageEvent(string MessageId, TokenUsage Usage) : CliEvent;

public sealed record ToolResultEvent(string ToolUseId, bool IsError) : CliEvent;

/// <summary>The end of one turn.</summary>
public sealed record ResultEvent(bool IsError, string Text, int NumTurns, long DurationMs, string? TerminalReason) : CliEvent;

public sealed record ControlResponseEvent(string RequestId, bool Success) : CliEvent;

public sealed record OtherEvent(string Type, string? Subtype) : CliEvent;

/// <summary>One of the plan's usage windows: how much is used (0 to 1) and when it resets.</summary>
public sealed record PlanWindow(string Id, double Used, DateTimeOffset? Resets);

/// <summary>
/// The plan's use, from the CLI's "rate_limit_event" line. The CLI sends it with each request
/// (seen in claude 2.1.x). It is not a documented format, so missing parts are simply left out.
/// </summary>
public sealed record PlanUsageEvent(IReadOnlyList<PlanWindow> Windows, string Status) : CliEvent;

public static class CliEventParser
{
    /// <summary>Parses one output line. Returns null for blank lines and for text that is not JSON.</summary>
    public static CliEvent? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        JsonObject? o;
        try { o = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
        if (o == null) return null;

        string type = (string?)o["type"] ?? "";
        string? subtype = o["subtype"] is JsonValue sv && sv.TryGetValue(out string? st) ? st : null;

        switch (type)
        {
            case "system" when subtype == "init":
            {
                var tools = (o["tools"] as JsonArray)?.Select(t => (string?)t ?? "").ToList() ?? [];
                var servers = (o["mcp_servers"] as JsonArray)?
                    .Select(s => ((string?)s?["name"] ?? "", (string?)s?["status"] ?? "")).ToList() ?? [];
                return new InitEvent((string?)o["session_id"] ?? "", (string?)o["model"] ?? "", tools, servers,
                    (string?)o["claude_code_version"] ?? "");
            }
            case "stream_event":
            {
                var ev = o["event"];
                if ((string?)ev?["type"] == "content_block_delta" && (string?)ev["delta"]?["type"] == "text_delta")
                    return new TextDeltaEvent((string?)ev["delta"]?["text"] ?? "");
                if ((string?)ev?["type"] == "message_start" && ev["message"]?["usage"] is JsonObject su)
                    return new UsageEvent((string?)ev["message"]?["id"] ?? "", Usage(su));
                if ((string?)ev?["type"] == "message_delta" && ev["usage"] is JsonObject du)
                    return new UsageEvent("", Usage(du));
                return new OtherEvent(type, (string?)ev?["type"]);
            }
            case "assistant":
            {
                var m = o["message"];
                var text = new System.Text.StringBuilder();
                var uses = new List<ToolUse>();
                if (m?["content"] is JsonArray content)
                {
                    foreach (var block in content)
                    {
                        switch ((string?)block?["type"])
                        {
                            case "text":
                                text.Append((string?)block!["text"]);
                                break;
                            case "tool_use":
                                uses.Add(new ToolUse((string?)block!["id"] ?? "", (string?)block["name"] ?? "",
                                    block["input"]?.DeepClone() as JsonObject ?? new JsonObject()));
                                break;
                        }
                    }
                }
                TokenUsage? usage = m?["usage"] is JsonObject u ? Usage(u) : null;
                string? error = o["error"] is JsonValue ev2 && ev2.TryGetValue(out string? es) ? es : null;
                return new AssistantEvent((string?)m?["id"] ?? "", text.ToString(), uses, usage, error);
            }
            case "user":
            {
                if (o["message"]?["content"] is JsonArray content)
                {
                    foreach (var block in content)
                    {
                        if ((string?)block?["type"] == "tool_result")
                            return new ToolResultEvent((string?)block!["tool_use_id"] ?? "", Bool(block["is_error"]));
                    }
                }
                return new OtherEvent(type, null);
            }
            case "result":
                return new ResultEvent(Bool(o["is_error"]), (string?)o["result"] ?? "", (int)Long(o["num_turns"]),
                    Long(o["duration_ms"]), o["terminal_reason"] is JsonValue tr && tr.TryGetValue(out string? trs) ? trs : null);
            case "rate_limit_event":
                return PlanUsage(o["rate_limit_info"] as JsonObject);
            case "control_response":
            {
                var r = o["response"];
                return new ControlResponseEvent((string?)r?["request_id"] ?? "", (string?)r?["subtype"] == "success");
            }
            default:
                return new OtherEvent(type, subtype);
        }
    }

    private static CliEvent PlanUsage(JsonObject? info)
    {
        if (info == null) return new OtherEvent("rate_limit_event", null);
        static DateTimeOffset? When(JsonNode? n)
        {
            long s = Long(n);
            return s > 0 ? DateTimeOffset.FromUnixTimeSeconds(s) : null;
        }
        static double Share(JsonNode? n) =>
            n is JsonValue v && v.TryGetValue(out double d) ? Math.Clamp(d, 0, 1) : n is JsonValue v2 && v2.TryGetValue(out long l) ? Math.Clamp(l, 0, 1) : -1;
        var list = new List<PlanWindow>();
        if (info["unifiedWindows"] is JsonObject windows)
            foreach (var (id, w) in windows)
            {
                double used = Share(w?["utilization"]);
                if (used >= 0) list.Add(new PlanWindow(id, used, When(w?["resetsAt"])));
            }
        else if (Share(info["utilization"]) is var u and >= 0 && (string?)info["rateLimitType"] is { } type)
            list.Add(new PlanWindow(type, u, When(info["resetsAt"])));
        return new PlanUsageEvent(list, (string?)info["status"] ?? "");
    }

    private static TokenUsage Usage(JsonObject u) =>
        new(Long(u["input_tokens"]), Long(u["output_tokens"]), Long(u["cache_read_input_tokens"]), Long(u["cache_creation_input_tokens"]));

    private static long Long(JsonNode? n)
    {
        if (n is not JsonValue v) return 0;
        if (v.TryGetValue(out long l)) return l;
        return v.TryGetValue(out double d) ? (long)d : 0;
    }

    private static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) && b;
}
