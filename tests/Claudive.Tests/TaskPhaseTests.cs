using Claudive.Core.Memory;
using Claudive.Core.Safety;
using Claudive.Core.Tools;
using Xunit;

namespace Claudive.Tests;

public class TaskPhaseTests
{
    private static string Temp(string ext) => Path.Combine(Path.GetTempPath(), "claudive-c-" + Guid.NewGuid().ToString("N") + ext);

    [Fact]
    public void SecureFileRoundTripsAndHidesTheText()
    {
        string f = Temp(".dat");
        try
        {
            SecureFile.WriteText(f, "Mahim on WhatsApp about the Tabby migration");
            Assert.Equal("Mahim on WhatsApp about the Tabby migration", SecureFile.ReadText(f));
            Assert.DoesNotContain("Mahim", File.ReadAllText(f));
            File.WriteAllText(f, "plain text someone wrote");
            Assert.Null(SecureFile.ReadText(f));
        }
        finally { File.Delete(f); }
    }

    private static TaskStore Store(out string file)
    {
        file = Temp(".dat");
        var s = new TaskStore(file);
        s.Save(new UserTask { Name = "Follow up on Tabby Migration", Triggers = ["follow up on tabby migration", "tabby follow up"], Platform = "whatsapp", Contact = "Mahim" });
        s.Save(new UserTask { Name = "Weekly report", Triggers = ["send the weekly report"], Platform = "gmail", SendFrom = "me@example.com" });
        s.Save(new UserTask { Name = "Old thing", Triggers = ["do the old thing"], Enabled = false });
        return s;
    }

    [Theory]
    [InlineData("follow up on tabby migration", "Follow up on Tabby Migration")]
    [InlineData("Hey Claude, follow up on tabi migration please", "Follow up on Tabby Migration")]   // misheard name
    [InlineData("follow up on tabby migrations", "Follow up on Tabby Migration")]
    [InlineData("run the task tabby follow up", "Follow up on Tabby Migration")]
    [InlineData("Send the weekly report.", "Weekly report")]
    [InlineData("send the weekly reports", "Weekly report")]
    [InlineData("do the old thing", null)]                     // turned off
    [InlineData("follow up on the alpha migration", null)]     // a different task
    [InlineData("open notepad", null)]
    [InlineData("follow up on tabby migration and also book a flight to Dhaka tomorrow", null)] // more than the trigger: Claude decides
    public void TriggersMatchLooselyButNotWildly(string said, string? task)
    {
        var s = Store(out var f);
        try { Assert.Equal(task, s.Match(said)?.Name); }
        finally { File.Delete(f); }
    }

    [Fact]
    public void TwoAlikeTasksAreLeftToClaude()
    {
        var s = Store(out var f);
        try
        {
            s.Save(new UserTask { Name = "Follow up on Tabby Migrations", Triggers = ["follow up on tabby migrations"] });
            Assert.Null(s.Match("follow up on tabby migratio"));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void RoutinesMoveIntoTasksAndThePlainFileGoes()
    {
        string f = Temp(".dat"), old = Temp(".json");
        File.WriteAllText(old, "{\"morning\":\"Open the calendar. Open the mail app.\"}");
        try
        {
            var s = new TaskStore(f, old);
            var t = s.Get("morning");
            Assert.NotNull(t);
            Assert.Contains("Open the calendar", t!.Steps);
            Assert.False(File.Exists(old));
            Assert.Equal("Open the calendar. Open the mail app.", new TaskStore(f).Get("morning")!.Steps);
        }
        finally { File.Delete(f); File.Delete(old); }
    }

    [Fact]
    public void MemoryRecallsTheStorySoFarAndSkipsTheCurrentRequest()
    {
        string f = Temp(".dat");
        try
        {
            var m = new ConversationMemory(f);
            m.Add("You", "Text Mahim on WhatsApp that the Tabby migration needs a date");
            m.Add("Did", "open WhatsApp");
            m.Add("Did", "open WhatsApp");   // repeats are kept once
            m.Add("Claude", "Sent Mahim: Can we fix a date for the Tabby migration?");
            m.Add("You", "Follow up on Tabby Migration");
            string recall = new ConversationMemory(f).Recall(skipLatest: "Follow up on Tabby Migration")!;
            Assert.Contains("Sent Mahim", recall);
            Assert.Single(recall.Split('\n'), l => l.Contains("open WhatsApp"));
            Assert.DoesNotContain("You: Follow up on Tabby Migration", recall);
            Assert.DoesNotContain("Mahim", File.ReadAllText(f));
            m.Clear();
            Assert.Null(new ConversationMemory(f).Recall());
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void MemoryRecallFitsItsLimitKeepingTheNewest()
    {
        string f = Temp(".dat");
        try
        {
            var m = new ConversationMemory(f);
            for (int i = 0; i < 300; i++) m.Add("You", $"request number {i} with some words to fill the line");
            string recall = m.Recall(maxChars: 1000)!;
            Assert.True(recall.Length < 1200);
            Assert.Contains("request number 299", recall);
            Assert.DoesNotContain("request number 0 ", recall);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void PersonalInfoIsSealedAndOnlySentWhenFilled()
    {
        string f = Temp(".dat");
        try
        {
            Assert.Null(new PersonalInfo().ForClaude());
            new PersonalInfo { Name = "Ifty", SignOff = "Best regards, Ifty", CustomInstructions = "Use Chrome for web searches." }.Save(f);
            var p = PersonalInfo.Load(f);
            Assert.Equal("Ifty", p.Name);
            string block = p.ForClaude()!;
            Assert.Contains("[about the user]", block);
            Assert.Contains("Email sign-off: Best regards, Ifty", block);
            Assert.Contains("[custom instructions", block);
            Assert.DoesNotContain("Ifty", File.ReadAllText(f));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void ChromeProfileIsFoundByEmailFromTheProfileList()
    {
        const string state = """
        {"profile":{"info_cache":{
          "Default":{"name":"Work","user_name":"work@example.com"},
          "Profile 3":{"name":"Personal","user_name":"Me@Example.com"},
          "Profile 4":{"name":"Guest-ish","user_name":""}}}}
        """;
        var list = ChromeProfiles.Parse(state);
        Assert.Equal(3, list.Count);
        Assert.Equal("Profile 3", ChromeProfiles.ForEmail("me@example.com", list)!.Folder);
        Assert.Null(ChromeProfiles.ForEmail("nobody@example.com", list));
        Assert.Empty(ChromeProfiles.Parse("not json"));
    }

    [Theory]
    [InlineData("https://mail.google.com/mail/", "https://mail.google.com/mail/?authuser=me%40example.com")]
    [InlineData("https://mail.google.com/mail/u/0/#inbox", "https://mail.google.com/mail/u/0/?authuser=me%40example.com#inbox")]
    [InlineData("https://outlook.live.com/mail/", "https://outlook.live.com/mail/")]
    public void GooglePagesAskForTheAccount(string url, string expected) =>
        Assert.Equal(expected, ChromeProfiles.WithAccount(url, "me@example.com"));
}
