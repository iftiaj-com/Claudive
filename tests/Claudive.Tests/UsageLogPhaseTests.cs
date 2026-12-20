using Claudive.Core;
using Claudive.Core.Brain;
using Claudive.Core.Tools;
using Xunit;

namespace Claudive.Tests;

public class UsageLogPhaseTests
{
    // The shape claude 2.1.353 sent on this PC (ids shortened).
    private const string RateLine = """{"type":"rate_limit_event","rate_limit_info":{"status":"allowed","resetsAt":1797759000,"rateLimitType":"five_hour","overageStatus":"rejected","isUsingOverage":false,"unifiedWindows":{"five_hour":{"utilization":0.03,"resetsAt":1797759000,"status":"allowed"},"seven_day":{"utilization":0.23,"resetsAt":1798160400,"status":"allowed"}}},"session_id":"s"}""";

    private static readonly DateTimeOffset Before = DateTimeOffset.FromUnixTimeSeconds(1797759000 - 3600);

    [Fact]
    public void PlanUseIsReadFromTheCliLine()
    {
        var e = Assert.IsType<PlanUsageEvent>(CliEventParser.Parse(RateLine));
        Assert.Equal("allowed", e.Status);
        Assert.Equal(2, e.Windows.Count);
        var five = e.Windows.Single(w => w.Id == "five_hour");
        Assert.Equal(0.03, five.Used, 3);
        Assert.Equal(1797759000, five.Resets!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public void AnOlderLineWithOneWindowStillCounts()
    {
        var e = Assert.IsType<PlanUsageEvent>(CliEventParser.Parse("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning","rateLimitType":"seven_day","utilization":0.81,"resetsAt":1798160400}}"""));
        Assert.Equal("seven_day", Assert.Single(e.Windows).Id);
        var none = Assert.IsType<PlanUsageEvent>(CliEventParser.Parse("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed"}}"""));
        Assert.Empty(none.Windows);
    }

    private static PlanUsage Plan(double five, double week, DateTimeOffset now, string? path = null)
    {
        var p = new PlanUsage(path, () => now);
        p.Update(new PlanUsageEvent(
            [new PlanWindow("five_hour", five, DateTimeOffset.FromUnixTimeSeconds(1797759000)), new PlanWindow("seven_day", week, DateTimeOffset.FromUnixTimeSeconds(1798160400))], "allowed"));
        return p;
    }

    [Fact]
    public void ANoticeComesOncePerWindow()
    {
        var p = Plan(0.83, 0.40, Before);
        string notice = p.Notice(80)!;
        Assert.StartsWith("Your plan's 5-hour use is at 83%.", notice);
        Assert.Contains("It resets", notice);
        Assert.Null(p.Notice(80));
        Assert.Null(Plan(0.83, 0.40, Before).Notice(0));      // off
        Assert.Null(Plan(0.50, 0.40, Before).Notice(80));     // below
        Assert.Equal("5-hour 83% \u00B7 weekly 40%", p.Summary());
    }

    [Fact]
    public void AskingStopsAfterAYesUntilTheWindowResets()
    {
        string f = Path.Combine(Path.GetTempPath(), "claudive-plan-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var p = Plan(0.92, 0.40, Before, f);
            var w = p.NeedsAsk(90);
            Assert.Equal("five_hour", w?.Id);
            p.Approve(w!);
            Assert.Null(p.NeedsAsk(90));
            Assert.Null(new PlanUsage(f, () => Before).NeedsAsk(90));   // kept across restarts
            // After the reset the old numbers no longer count.
            var later = new PlanUsage(f, () => DateTimeOffset.FromUnixTimeSeconds(1797759000 + 60));
            Assert.DoesNotContain(later.Windows, x => x.Id == "five_hour");
            Assert.Null(later.NeedsAsk(90));
        }
        finally { File.Delete(f); }
    }

    private static string LogDir(params (string Day, string Text)[] files)
    {
        string dir = Path.Combine(Path.GetTempPath(), "claudive-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var (day, text) in files) File.WriteAllText(Path.Combine(dir, $"actions-{day}.log"), text);
        File.WriteAllText(Path.Combine(dir, "other.txt"), "not a log");
        return dir;
    }

    [Fact]
    public void OldLogDaysAreRemovedAndOthersKept()
    {
        var now = new DateTime(2026, 12, 20, 9, 0, 0);
        string dir = LogDir(("20261220", "09:00:00 a\n"), ("20260922", "09:00:00 b\n"), ("20260921", "09:00:00 c\n"), ("20250101", "09:00:00 d\n"));
        try
        {
            Assert.Equal(0, LogFiles.Prune(dir, 0, now));                 // forever
            Assert.Equal(2, LogFiles.Prune(dir, 90, now));                // Sep 21 and 2025 go; Sep 22 is day 90
            Assert.True(File.Exists(Path.Combine(dir, "actions-20260922.log")));
            Assert.True(File.Exists(Path.Combine(dir, "other.txt")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void LogPeriodsReadBackAsCsv()
    {
        var now = new DateTime(2026, 12, 20, 9, 0, 0);
        string dir = LogDir(("20261220", "08:01:02 open WhatsApp\r\n08:01:05 type \"Hi, Mahim\"\r\n"), ("20261215", "10:00:00 =SUM(A1)\n"), ("20261101", "11:00:00 old\n"));
        try
        {
            Assert.Equal(2, LogFiles.Read(dir, 1, now).Count);
            Assert.Equal(3, LogFiles.Read(dir, 7, now).Count);
            Assert.Equal(4, LogFiles.Read(dir, 0, now).Count);
            string csv = LogFiles.ToCsv(LogFiles.Read(dir, 7, now));
            Assert.Equal(
                "Date,Time,Action\r\n2026-12-15,10:00:00,'=SUM(A1)\r\n2026-12-20,08:01:02,open WhatsApp\r\n2026-12-20,08:01:05,\"type \"\"Hi, Mahim\"\"\"\r\n",
                csv);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NewSettingsFallBackToTheirDefaults()
    {
        string f = Path.Combine(Path.GetTempPath(), "claudive-set-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(f, """{"UsageNoticeAt":33,"UsageAskAt":7,"LogKeepDays":12}""");
            var s = AppSettings.Load(f);
            Assert.Equal((80, 0, 90), (s.UsageNoticeAt, s.UsageAskAt, s.LogKeepDays));
            Assert.Equal((80, 0, 90), (new AppSettings().UsageNoticeAt, new AppSettings().UsageAskAt, new AppSettings().LogKeepDays));
        }
        finally { File.Delete(f); }
    }
}
