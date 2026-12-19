// A stand-in for the claude program, used only by the self-test. It speaks the same stream-json
// lines as "claude -p" and calls the app's PC tools over HTTP, so the whole loop can be checked
// without a sign-in and without spending any usage.
//
// A user message that holds  FAKE:[{"tool":"act","args":{...}}, ...]  makes it call those tools in order.
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

if (args.Length >= 2 && args[0] == "auth" && args[1] == "status")
{
    Console.WriteLine("""{"loggedIn":true,"authMethod":"fake"}""");
    return 0;
}

string? configPath = null, model = "fake-model";
for (int i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--mcp-config") configPath = args[i + 1];
    if (args[i] == "--model") model = args[i + 1];
}

string url = "", auth = "";
if (configPath != null)
{
    var pc = JsonNode.Parse(File.ReadAllText(configPath))?["mcpServers"]?["pc"];
    url = (string?)pc?["url"] ?? "";
    auth = (string?)pc?["headers"]?["Authorization"] ?? "";
}

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
if (auth.StartsWith("Bearer ")) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth[7..]);

var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
var writeLock = new object();
void Emit(JsonObject o) { lock (writeLock) stdout.WriteLine(o.ToJsonString()); }

string sessionId = Guid.NewGuid().ToString();
int counter = 0;
Emit(new JsonObject
{
    ["type"] = "system", ["subtype"] = "init", ["session_id"] = sessionId, ["model"] = model,
    ["tools"] = new JsonArray(), ["claude_code_version"] = "fake",
    ["mcp_servers"] = new JsonArray(new JsonObject { ["name"] = "pc", ["status"] = url.Length > 0 ? "connected" : "failed" }),
});

CancellationTokenSource? turnCts = null;
Task turn = Task.CompletedTask;

JsonObject Assistant(JsonArray content) => new()
{
    ["type"] = "assistant", ["session_id"] = sessionId,
    ["message"] = new JsonObject
    {
        ["id"] = "msg_fake_" + (++counter), ["role"] = "assistant", ["content"] = content,
        ["usage"] = new JsonObject { ["input_tokens"] = 100, ["output_tokens"] = 20, ["cache_read_input_tokens"] = 0, ["cache_creation_input_tokens"] = 0 },
    },
};

JsonObject Result(bool isError, string text, string reason) => new()
{
    ["type"] = "result", ["subtype"] = isError ? "error_during_execution" : "success", ["is_error"] = isError,
    ["result"] = text, ["num_turns"] = 1, ["duration_ms"] = 1, ["terminal_reason"] = reason, ["session_id"] = sessionId,
};

async Task RunTurn(string text, CancellationToken ct)
{
    try
    {
        int at = text.IndexOf("FAKE:", StringComparison.Ordinal);
        if (at >= 0)
        {
            string rest = text[(at + 5)..];
            int end = rest.IndexOf('\n');
            var calls = JsonNode.Parse(end >= 0 ? rest[..end] : rest)!.AsArray();
            foreach (var call in calls)
            {
                string toolId = "toolu_fake_" + (++counter);
                Emit(Assistant(new JsonArray(new JsonObject
                {
                    ["type"] = "tool_use", ["id"] = toolId, ["name"] = "mcp__pc__" + (string)call!["tool"]!, ["input"] = call["args"]!.DeepClone(),
                })));

                var rpc = new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = counter, ["method"] = "tools/call",
                    ["params"] = new JsonObject { ["name"] = (string)call["tool"]!, ["arguments"] = call["args"]!.DeepClone() },
                };
                var resp = await http.PostAsync(url, new StringContent(rpc.ToJsonString(), Encoding.UTF8, "application/json"), ct);
                var reply = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                bool isError = (bool?)reply?["result"]?["isError"] ?? true;

                Emit(new JsonObject
                {
                    ["type"] = "user", ["session_id"] = sessionId,
                    ["message"] = new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = toolId, ["is_error"] = isError }),
                    },
                });
            }
        }
        ct.ThrowIfCancellationRequested();
        Emit(new JsonObject
        {
            ["type"] = "stream_event",
            ["event"] = new JsonObject { ["type"] = "content_block_delta", ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = "fake " } },
        });
        Emit(Assistant(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "fake done" })));
        Emit(Result(false, "fake done", "completed"));
    }
    catch (OperationCanceledException)
    {
        Emit(Result(true, "", "aborted"));
    }
    catch (Exception ex)
    {
        Emit(Result(true, "fake claude failed: " + ex.Message, "error"));
    }
}

using var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
while (await stdin.ReadLineAsync() is { } line)
{
    JsonNode? msg;
    try { msg = JsonNode.Parse(line); } catch { continue; }
    string type = (string?)msg?["type"] ?? "";

    if (type == "control_request")
    {
        turnCts?.Cancel();
        Emit(new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = (string?)msg!["request_id"] },
        });
        continue;
    }
    if (type != "user") continue;

    var sb = new StringBuilder();
    var content = msg!["message"]?["content"];
    if (content is JsonArray blocks)
    {
        foreach (var b in blocks)
            if ((string?)b?["type"] == "text") sb.AppendLine((string?)b!["text"]);
    }
    else if (content is JsonValue v && v.TryGetValue(out string? s)) sb.Append(s);

    if (!turn.IsCompleted) continue; // text sent while working would steer a real model; the stand-in ignores it
    turnCts = new CancellationTokenSource();
    turn = RunTurn(sb.ToString(), turnCts.Token);
}
return 0;
