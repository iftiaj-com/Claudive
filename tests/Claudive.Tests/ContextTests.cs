using Claudive.Core.Agent;
using Claudive.Core.Desktop;
using Claudive.Core.Safety;
using Xunit;

namespace Claudive.Tests;

public class AppFinderTests
{
    private static readonly InstalledApp[] Apps =
    [
        new("WhatsApp", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App"), new("Claude", "Claude_pzs8sxrjxfjjc!Claude"),
        new("Antigravity IDE", "Google.AntigravityIDE"), new("Google Chrome", "Chrome"), new("Microsoft Edge", "MSEdge"),
        new("Microsoft Teams", "MSTeams_8wekyb3d8bbwe!MSTeams"), new("Telegram", "Telegram.TelegramDesktop"), new("Discord", "com.squirrel.Discord.Discord"),
        new("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), new("Zoom Workplace", "zoom.us.Zoom Video Meetings"),
        new("Windows PowerShell", "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe"),
        new("Command Prompt", "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\cmd.exe"), new("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App"),
    ];

    [Theory]
    [InlineData("whasapp", "WhatsApp")] [InlineData("whats app", "WhatsApp")] [InlineData("watsap", "WhatsApp")] [InlineData("WhatsApp", "WhatsApp")]
    [InlineData("claud", "Claude")] [InlineData("cloud", "Claude")] [InlineData("clod", "Claude")] [InlineData("Claude desktop app", "Claude")]
    [InlineData("anti-gravit", "Antigravity IDE")] [InlineData("anti gravity", "Antigravity IDE")] [InlineData("antigravity", "Antigravity IDE")]
    [InlineData("crome", "Google Chrome")] [InlineData("google crome", "Google Chrome")] [InlineData("teems", "Microsoft Teams")]
    [InlineData("telegrm", "Telegram")] [InlineData("discort", "Discord")] [InlineData("calculater", "Calculator")] [InlineData("zoom", "Zoom Workplace")]
    public void A_misheard_name_finds_the_closest_app(string said, string app) => Assert.Equal(app, AppFinder.Resolve(said, Apps)?.Name);

    [Theory]
    [InlineData("banana")] [InlineData("taxes")] [InlineData("my documents")] [InlineData("spotify")]
    public void A_name_nothing_is_close_to_is_left_for_claude(string said) => Assert.Null(AppFinder.Resolve(said, Apps));

    [Theory]
    [InlineData("powershell")] [InlineData("power shell")] [InlineData("command prompt")] [InlineData("terminal")]
    public void Programs_that_run_commands_are_never_started_by_name(string said) => Assert.Null(AppFinder.Resolve(said, Apps));

    [Fact]
    public void The_browser_is_the_default_browser() => Assert.NotNull(AppFinder.Resolve("browser", Apps));

    [Theory]
    [InlineData("claude", "cloud")] [InlineData("antigravity", "antigravit")]
    public void Alike_sounding_names_share_a_sound_key(string a, string b) => Assert.Equal(AppFinder.Sound(a), AppFinder.Sound(b));
}

public class QuickCommandTests
{
    [Theory]
    [InlineData("Close the window.")] [InlineData("close it")] [InlineData("Close this.")] [InlineData("close this window")] [InlineData("Close that window please")]
    [InlineData("close the app")] [InlineData("Hey Claude, close the window")] [InlineData("Can you close the current window?")] [InlineData("Exit")] [InlineData("quit this app")]
    [InlineData("close the top window")] [InlineData("close the active window")]
    public void Close_the_window_means_the_front_window(string said)
    {
        var c = QuickCommands.Parse(said);
        Assert.NotNull(c);
        Assert.Equal(QuickKind.Close, c!.Kind);
        Assert.Null(c.Target);
    }

    [Theory]
    [InlineData("close whatsapp", "whatsapp")] [InlineData("Close the WhatsApp window", "whatsapp")] [InlineData("close the folder", "folder")]
    [InlineData("close the browser", "browser")] [InlineData("close settings", "settings")] [InlineData("close the settings window", "settings")]
    [InlineData("close the file explorer window", "file explorer")] [InlineData("close claud", "claud")]
    [InlineData("Close chrome browser", "chrome")] [InlineData("Perfect, close the Chrome browser.", "chrome")] [InlineData("okay thanks, close whatsapp", "whatsapp")]
    public void Close_a_named_window(string said, string target)
    {
        var c = QuickCommands.Parse(said);
        Assert.Equal(QuickKind.Close, c?.Kind);
        Assert.Equal(target, c?.Target);
    }

    [Theory]
    [InlineData("minimize it", QuickKind.Minimize)] [InlineData("Minimize this window", QuickKind.Minimize)] [InlineData("maximize the window", QuickKind.Maximize)]
    [InlineData("restore it", QuickKind.Restore)] [InlineData("minimize", QuickKind.Minimize)] [InlineData("hide this", QuickKind.Minimize)]
    public void Window_size_commands(string said, QuickKind kind) => Assert.Equal(kind, QuickCommands.Parse(said)?.Kind);

    [Theory]
    [InlineData("switch to whatsapp", "whatsapp")] [InlineData("go to the browser", "browser")] [InlineData("bring up chrome", "chrome")]
    public void Switching_to_a_window(string said, string target)
    {
        var c = QuickCommands.Parse(said);
        Assert.Equal(QuickKind.Focus, c?.Kind);
        Assert.Equal(target, c?.Target);
    }

    [Theory]
    [InlineData("close the tab", "ctrl+w")] [InlineData("Close this tab.", "ctrl+w")] [InlineData("new tab", "ctrl+t")] [InlineData("open a new tab", "ctrl+t")]
    [InlineData("go back", "alt+left")] [InlineData("Go forward.", "alt+right")] [InlineData("refresh the page", "f5")] [InlineData("reload", "f5")]
    [InlineData("next tab", "ctrl+tab")] [InlineData("reopen the closed tab", "ctrl+shift+t")] [InlineData("zoom in", "ctrl+=")] [InlineData("zoom out", "ctrl+-")]
    [InlineData("minimize everything", "win+m")] [InlineData("show the desktop", "win+d")] [InlineData("scroll to the top", "ctrl+home")]
    public void Tab_and_page_commands(string said, string keys) => Assert.Equal(keys, QuickCommands.Parse(said)?.Keys);

    [Theory]
    [InlineData("scroll down", 5)] [InlineData("Scroll up a bit.", -5)]
    public void Scrolling(string said, int notches) => Assert.Equal(notches, QuickCommands.Parse(said)?.Scroll);

    [Theory]
    [InlineData("close all windows")] [InlineData("close everything")] [InlineData("close the other windows")] [InlineData("open notepad")]
    [InlineData("close the second tab from the left")] [InlineData("go to it")]
    [InlineData("write an email to the team about the meeting and close the window after")]
    public void Anything_else_goes_to_claude(string said) => Assert.Null(QuickCommands.Parse(said));
}

public class QuickOpenNameTests
{
    [Theory]
    [InlineData("open whasapp", "whasapp")] [InlineData("Open anti-gravit.", "anti-gravit")] [InlineData("launch the browser", "browser")]
    [InlineData("Open Claude desktop app", "Claude desktop")] [InlineData("pull up telegram", "telegram")]
    public void The_name_in_a_plain_open_request(string said, string name) => Assert.Equal(name, QuickOpen.SpokenName(said));

    [Theory]
    [InlineData("open youtube.com")] [InlineData("open the third email from my boss in the inbox please now")]
    public void Web_addresses_and_long_requests_go_to_claude(string said) => Assert.Null(QuickOpen.SpokenName(said));
}

public class StartMenuSafetyTests
{
    [Theory]
    [InlineData("Windows PowerShell", "{1AC14E77}\\WindowsPowerShell\\v1.0\\powershell.exe")] [InlineData("Command Prompt", "{1AC14E77}\\cmd.exe")]
    [InlineData("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App")] [InlineData("Ubuntu", "CanonicalGroupLimited.Ubuntu_79rhkp1fndgsc!ubuntu")]
    public void Command_programs_are_refused(string name, string id) => Assert.NotNull(SafetyGate.CheckStartMenuApp(name, id));

    [Theory]
    [InlineData("WhatsApp", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App")] [InlineData("Claude", "Claude_pzs8sxrjxfjjc!Claude")]
    public void Ordinary_apps_are_allowed(string name, string id) => Assert.Null(SafetyGate.CheckStartMenuApp(name, id));
}
