using System.Drawing;
using System.Text.Json.Nodes;
using Claudive.Core;
using Claudive.Core.Brain;
using Claudive.Core.Input;
using Claudive.Core.Safety;
using Claudive.Core.Screen;
using Claudive.Core.Tools;

namespace Claudive.Tests;

public class ScreenFrameTests
{
    [Fact]
    public void Full_hd_is_scaled_to_1280_wide()
    {
        var f = ScreenFrame.Create(0, new Rectangle(0, 0, 1920, 1080), 1280);
        Assert.Equal(1280, f.ImageWidth);
        Assert.Equal(720, f.ImageHeight);
    }

    [Fact]
    public void Small_screens_are_not_enlarged()
    {
        var f = ScreenFrame.Create(0, new Rectangle(0, 0, 1024, 768), 1280);
        Assert.Equal(1.0, f.Scale);
        Assert.Equal(1024, f.ImageWidth);
    }

    [Fact]
    public void Image_point_maps_to_real_pixels_and_back()
    {
        var f = ScreenFrame.Create(0, new Rectangle(0, 0, 1920, 1080), 1280);
        var p = f.ToPhysical(640, 360);
        Assert.Equal(new Point(960, 540), p);
        Assert.Equal(new Point(640, 360), f.ToImage(p.X, p.Y));
    }

    [Fact]
    public void Second_monitor_to_the_left_uses_its_own_origin()
    {
        var f = ScreenFrame.Create(1, new Rectangle(-2560, 0, 2560, 1440), 1280);
        Assert.Equal(new Point(-2560 + 200, 100), f.ToPhysical(100, 50));
    }

    [Fact]
    public void Points_outside_the_image_are_clamped_to_the_monitor()
    {
        var f = ScreenFrame.Create(0, new Rectangle(0, 0, 1920, 1080), 1280);
        Assert.Equal(new Point(1919, 1079), f.ToPhysical(5000, 5000));
        Assert.Equal(new Point(0, 0), f.ToPhysical(-10, -10));
    }
}

public class KeyParserTests
{
    [Fact]
    public void Parses_a_chord_with_modifiers()
    {
        var c = KeyParser.ParseChord("ctrl+shift+s");
        Assert.Equal([KeyParser.VK_CONTROL, KeyParser.VK_SHIFT], c.Modifiers);
        Assert.Equal((ushort)'S', c.Key);
    }

    [Theory]
    [InlineData("enter", 0x0D)]
    [InlineData("Esc", 0x1B)]
    [InlineData("f5", 0x74)]
    [InlineData("pagedown", 0x22)]
    [InlineData("win", 0x5B)]
    [InlineData("7", '7')]
    [InlineData("/", 0xBF)]
    public void Parses_named_keys(string name, int vk) => Assert.Equal((ushort)vk, KeyParser.ParseKey(name));

    [Fact]
    public void Parses_a_sequence_of_chords()
    {
        var seq = KeyParser.ParseSequence("ctrl+a delete");
        Assert.Equal(2, seq.Count);
        Assert.Equal(KeyParser.VK_DELETE, seq[1].Key);
    }

    [Fact]
    public void Unknown_keys_are_rejected() => Assert.Throws<FormatException>(() => KeyParser.ParseChord("ctrl+banana"));

    [Fact]
    public void Lock_and_ctrl_alt_delete_are_refused()
    {
        Assert.NotNull(KeyParser.BlockedReason(KeyParser.ParseChord("win+l")));
        Assert.NotNull(KeyParser.BlockedReason(KeyParser.ParseChord("ctrl+alt+delete")));
        Assert.Null(KeyParser.BlockedReason(KeyParser.ParseChord("ctrl+l")));
    }
}

public class ActStepTests
{
    private static List<ActStep> Parse(string json) => ActStep.ParseAll(JsonNode.Parse(json));

    [Fact]
    public void Parses_a_typical_batch()
    {
        var steps = Parse("""[{"do":"click","el":"e3"},{"do":"type","text":"hello"},{"do":"key","keys":"enter"}]""");
        Assert.Equal([StepKind.Click, StepKind.Type, StepKind.Key], steps.Select(s => s.Kind));
        Assert.Equal("e3", steps[0].Element);
        Assert.Equal("hello", steps[1].Text);
    }

    [Fact]
    public void Coordinates_may_arrive_as_text()
    {
        var steps = Parse("""[{"do":"click","x":"120","y":"45.5"}]""");
        Assert.Equal(120, steps[0].X);
        Assert.Equal(45.5, steps[0].Y);
    }

    [Fact]
    public void Double_and_right_click_set_count_and_button()
    {
        var steps = Parse("""[{"do":"double_click","x":1,"y":2},{"do":"right_click","x":1,"y":2}]""");
        Assert.Equal(2, steps[0].Count);
        Assert.Equal(MouseButton.Right, steps[1].Button);
    }

    [Fact]
    public void A_click_without_a_target_names_the_step()
    {
        var ex = Assert.Throws<FormatException>(() => Parse("""[{"do":"wait"},{"do":"click"}]"""));
        Assert.StartsWith("Step 2", ex.Message);
    }

    [Fact]
    public void Too_many_steps_are_refused()
    {
        string many = "[" + string.Join(",", Enumerable.Repeat("""{"do":"wait","ms":1}""", 26)) + "]";
        Assert.Throws<FormatException>(() => Parse(many));
    }

    [Fact]
    public void The_log_line_never_holds_the_typed_text()
    {
        var step = Parse("""[{"do":"type","text":"my private note"}]""")[0];
        Assert.DoesNotContain("private", step.Describe());
        Assert.Contains("15", step.Describe());
    }
}

public class SafetyRuleTests
{
    [Theory]
    [InlineData("Send", true)]
    [InlineData("Delete forever", true)]
    [InlineData("Place order", true)]
    [InlineData("Install now", true)]
    [InlineData("Save", false)]
    [InlineData("Sender name", false)]
    [InlineData("Cancel", false)]
    [InlineData("", false)]
    public void Risky_labels_are_spotted(string label, bool risky) => Assert.Equal(risky, SafetyGate.IsRiskyLabel(label));

    [Theory]
    [InlineData("notepad", true)]
    [InlineData("https://example.com/page", true)]
    [InlineData("ms-settings:display", true)]
    [InlineData(@"C:\Users\someone\Documents\report.docx", true)]
    [InlineData("powershell", false)]
    [InlineData(@"C:\Windows\System32\cmd.exe", false)]
    [InlineData(@"C:\temp\run.bat", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("regedit", false)]
    [InlineData("", false)]
    public void Open_targets_are_checked(string target, bool allowed) =>
        Assert.Equal(allowed, SafetyGate.CheckOpenTarget(target, null) == null);

    [Fact]
    public void Blocked_apps_match_by_part_of_the_name()
    {
        string[] blocked = ["KeePass", "1Password"];
        Assert.True(SafetyGate.IsBlockedProcess("KeePassXC", blocked));
        Assert.True(SafetyGate.IsBlockedProcess("1password", blocked));
        Assert.False(SafetyGate.IsBlockedProcess("notepad", blocked));
    }

    [Theory]
    [InlineData("4111 1111 1111 1111", true)]   // a well-known test card number
    [InlineData("4111-1111-1111-1112", false)]  // fails the checksum
    [InlineData("call me on 0123456789", false)]
    [InlineData("sk-ant-REDACTEDREDACTEDREDACTED", true)]
    [InlineData("hello world", false)]
    public void Card_numbers_and_keys_are_not_typed(string text, bool refused) =>
        Assert.Equal(refused, SafetyGate.SecretReason(text) != null);

    [Fact]
    public void Shift_delete_asks_first()
    {
        Assert.NotNull(SafetyGate.RiskyChordQuestion(KeyParser.ParseChord("shift+delete")));
        Assert.Null(SafetyGate.RiskyChordQuestion(KeyParser.ParseChord("delete")));
    }
}

public class CliEventTests
{
    // Lines captured from claude 2.1.278, trimmed.
    private const string InitLine = """{"type":"system","subtype":"init","session_id":"d8ef1eb7","tools":[],"mcp_servers":[{"name":"pc","status":"connected"}],"model":"claude-haiku-4-5-20251001","permissionMode":"default","claude_code_version":"2.1.278"}""";
    private const string AuthErrorLine = """{"type":"assistant","message":{"id":"0db7e54f","model":"<synthetic>","role":"assistant","usage":{"input_tokens":0,"output_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":0},"content":[{"type":"text","text":"Failed to authenticate: OAuth session expired and could not be refreshed"}]},"error":"authentication_failed"}""";
    private const string ResultLine = """{"duration_api_ms":0,"session_id":"d8ef1eb7","total_cost_usd":0,"terminal_reason":"api_error","is_error":true,"num_turns":1,"subtype":"success","result":"Failed to authenticate","type":"result","duration_ms":263}""";

    [Fact]
    public void Init_carries_session_model_and_tool_server_state()
    {
        var e = Assert.IsType<InitEvent>(CliEventParser.Parse(InitLine));
        Assert.Equal("d8ef1eb7", e.SessionId);
        Assert.Equal("claude-haiku-4-5-20251001", e.Model);
        Assert.Equal(("pc", "connected"), e.McpServers.Single());
    }

    [Fact]
    public void A_sign_in_failure_is_reported_as_an_error()
    {
        var e = Assert.IsType<AssistantEvent>(CliEventParser.Parse(AuthErrorLine));
        Assert.Equal("authentication_failed", e.Error);
        Assert.Contains("authenticate", e.Text);
    }

    [Fact]
    public void Result_marks_the_end_of_a_turn()
    {
        var e = Assert.IsType<ResultEvent>(CliEventParser.Parse(ResultLine));
        Assert.True(e.IsError);
        Assert.Equal(1, e.NumTurns);
        Assert.Equal("api_error", e.TerminalReason);
    }

    [Fact]
    public void Text_deltas_and_tool_calls_are_read()
    {
        var delta = CliEventParser.Parse("""{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hel"}}}""");
        Assert.Equal("Hel", Assert.IsType<TextDeltaEvent>(delta).Text);

        var call = CliEventParser.Parse("""{"type":"assistant","message":{"id":"m1","usage":{"input_tokens":10,"output_tokens":20,"cache_read_input_tokens":300,"cache_creation_input_tokens":5},"content":[{"type":"text","text":"On it."},{"type":"tool_use","id":"t1","name":"mcp__pc__act","input":{"steps":[{"do":"key","keys":"win"}]}}]}}""");
        var a = Assert.IsType<AssistantEvent>(call);
        Assert.Equal("On it.", a.Text);
        Assert.Equal("mcp__pc__act", a.ToolUses.Single().Name);
        Assert.Equal(new TokenUsage(10, 20, 300, 5), a.Usage);

        var result = CliEventParser.Parse("""{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","is_error":false}]}}""");
        Assert.Equal("t1", Assert.IsType<ToolResultEvent>(result).ToolUseId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    public void Junk_lines_are_ignored(string line) => Assert.Null(CliEventParser.Parse(line));

    [Fact]
    public void Launch_arguments_keep_claude_to_the_pc_tools_only()
    {
        var args = ClaudeSession.BuildArguments(new ClaudeLaunch("claude", "sonnet", "prompt", @"C:\x\mcp.json", "mcp__pc", "abc", false));
        Assert.Contains("--strict-mcp-config", args);
        Assert.Equal("", args[args.IndexOf("--tools") + 1]);
        Assert.Equal("stream-json", args[args.IndexOf("--input-format") + 1]);
        Assert.Equal("dontAsk", args[args.IndexOf("--permission-mode") + 1]);
        Assert.Equal("abc", args[args.IndexOf("--resume") + 1]);
        Assert.DoesNotContain("--dangerously-skip-permissions", args);
        Assert.DoesNotContain("--bare", args); // bare mode would skip the subscription login
        Assert.DoesNotContain("--effort", args);

        args = ClaudeSession.BuildArguments(new ClaudeLaunch("claude", "claude-sonnet-5-5", "prompt", @"C:\x\mcp.json", "mcp__pc", null, false, "low"));
        Assert.Equal("claude-sonnet-5-5", args[args.IndexOf("--model") + 1]);
        Assert.Equal("low", args[args.IndexOf("--effort") + 1]);
    }
}

public class UsageMeterTests
{
    // Lines recorded from claude 2.1.278 (trimmed). The assistant line carries the opening count
    // (4 output tokens); the real total (171) only comes in the closing message_delta.
    private const string StartLine = """{"type":"stream_event","event":{"type":"message_start","message":{"id":"msg_01","role":"assistant","content":[],"usage":{"input_tokens":10,"cache_creation_input_tokens":6870,"cache_read_input_tokens":0,"output_tokens":4}}}}""";
    private const string AssistantLine = """{"type":"assistant","message":{"id":"msg_01","role":"assistant","content":[{"type":"text","text":"One, two"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":6870,"cache_read_input_tokens":0,"output_tokens":4}}}""";
    private const string DeltaLine = """{"type":"stream_event","event":{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"input_tokens":10,"cache_creation_input_tokens":6870,"cache_read_input_tokens":0,"output_tokens":171,"iterations":[{"input_tokens":10,"output_tokens":171}]}}}""";

    [Fact]
    public void The_closing_token_count_of_a_message_is_the_one_that_counts()
    {
        var start = Assert.IsType<UsageEvent>(CliEventParser.Parse(StartLine));
        var mid = Assert.IsType<AssistantEvent>(CliEventParser.Parse(AssistantLine));
        var end = Assert.IsType<UsageEvent>(CliEventParser.Parse(DeltaLine));
        Assert.Equal("msg_01", start.MessageId);
        Assert.Equal("", end.MessageId);
        Assert.Equal(171, end.Usage.Output);

        var m = new UsageMeter(TempFile());
        m.Record(start.MessageId, start.Usage);
        m.Record(mid.MessageId, mid.Usage!);
        m.Record(mid.MessageId, mid.Usage!);          // the CLI repeats this line per content block
        m.Record(start.MessageId, end.Usage);         // the closing report, filed under the open message
        Assert.Equal(new TokenUsage(10, 171, 0, 6870), m.Session);
        Assert.Equal(1, m.SessionCalls);
    }

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "claudive-test-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void Repeated_reports_of_one_message_are_counted_once()
    {
        var m = new UsageMeter(TempFile());
        m.Record("m1", new TokenUsage(100, 10, 0, 0));
        m.Record("m1", new TokenUsage(100, 35, 0, 0)); // the same call, further along
        m.Record("m2", new TokenUsage(50, 5, 0, 0));
        Assert.Equal(new TokenUsage(150, 40, 0, 0), m.Session);
        Assert.Equal(2, m.SessionCalls);
    }

    [Fact]
    public void The_daily_total_survives_a_restart_and_resets_the_next_day()
    {
        string file = TempFile();
        var day = new DateTime(2026, 12, 19, 10, 0, 0);
        var m = new UsageMeter(file, () => day);
        m.Record("m1", new TokenUsage(1000, 200, 0, 0));
        m.TurnDone();

        var again = new UsageMeter(file, () => day);
        Assert.Equal(1200, again.Today.Billable);
        Assert.True(again.OverBudget(1000));
        Assert.False(again.OverBudget(0)); // 0 means no cap

        var tomorrow = new UsageMeter(file, () => day.AddDays(1));
        Assert.Equal(0, tomorrow.Today.Billable);
        File.Delete(file);
    }
}

public class SettingsTests
{
    [Fact]
    public void Settings_round_trip_and_bad_values_fall_back()
    {
        string file = Path.Combine(Path.GetTempPath(), "claudive-settings-" + Guid.NewGuid().ToString("N") + ".json");
        new AppSettings { VoiceMode = "continuous", Model = "claude-haiku-5-5", Effort = "high", AlwaysOnTop = false }.Save(file);
        var s = AppSettings.Load(file);
        Assert.Equal("continuous", s.VoiceMode);
        Assert.Equal("claude-haiku-5-5", s.Model);
        Assert.Equal("high", s.Effort);
        Assert.False(s.AlwaysOnTop);

        File.WriteAllText(file, """{ "voiceMode": "telepathy", "screenshotMaxEdge": 99999, "effort": "turbo", "speed": "fast" }""");
        s = AppSettings.Load(file);
        Assert.Equal("wake", s.VoiceMode);          // the mic is on by default, acting only after the wake word
        Assert.True(s.Compact);                       // starts as the orb
        Assert.Equal("low", s.Effort);
        Assert.Equal("claude-sonnet-5-5", s.Model);   // an older file without a model gets the default
        Assert.False(s.ShowScreenEdge);
        Assert.Equal("deliberate", s.ActionSpeed);  // the old Large screenshot size becomes the Deliberate speed
        Assert.Equal(1600, s.ScreenshotMaxEdge);

        File.WriteAllText(file, "{ this is not json");
        Assert.Equal("claude-sonnet-5-5", AppSettings.Load(file).Model);
        File.Delete(file);
    }
}
