using System.Text.Json.Nodes;

namespace Claudive.Core.Brain;

/// <summary>
/// Test-only timing trace: when a listener is set (the live test sets one), the main steps of a
/// request are reported as short lines, so the time can be split into start-up, model and tool work.
/// Text only: no prompts, replies or screenshots.
/// </summary>
public static class TimingTrace
{
    public static Action<string>? Listener { get; set; }

    public static void Write(string line) => Listener?.Invoke(line);

    /// <summary>A one-line summary of a stream-json event from claude, or null for the ones not worth a line.</summary>
    internal static void Event(string json)
    {
        if (Listener == null) return;
        try
        {
            var n = JsonNode.Parse(json);
            string type = (string?)n?["type"] ?? "";
            switch (type)
            {
                case "system":
                    Write("claude: " + (string?)n?["subtype"]);
                    break;
                case "stream_event":
                    var e = n?["event"];
                    string et = (string?)e?["type"] ?? "";
                    if (et == "message_start") Write($"model: message started ({(string?)e?["message"]?["model"]})");
                    else if (et == "content_block_start") Write("model: " + ((string?)e?["content_block"]?["type"] ?? "?") + " block" + (e?["content_block"]?["name"] is { } tn ? " " + tn : ""));
                    else if (et == "message_delta") Write("model: message done (" + ((string?)e?["delta"]?["stop_reason"] ?? "") + ", out " + e?["usage"]?["output_tokens"] + " tokens)");
                    break;
                case "result":
                    var u = n?["usage"];
                    Write($"result: {n?["duration_ms"]} ms total, {n?["duration_api_ms"]} ms in the API, turns {n?["num_turns"]}, " +
                          $"input {u?["input_tokens"]} + cache read {u?["cache_read_input_tokens"]} + cache write {u?["cache_creation_input_tokens"]}, output {u?["output_tokens"]}");
                    break;
            }
        }
        catch (Exception) { }
    }
}
