using System.Drawing;
using Claudive.Core.Agent;
using Claudive.Core.Desktop;

namespace Claudive.Tests;

public class RunningAppsTests
{
    private const string ChromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    private const string Office = @"C:\Program Files\Microsoft Office\root\Office16\";

    private static readonly InstalledApp[] Apps =
    [
        new("Google Chrome", "Chrome", ChromeExe),
        new("YouTube", "Chrome._crx_abc", @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe"),
        new("WhatsApp", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App"),
        new("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),
        new("Discord", "com.squirrel.Discord.Discord", @"C:\Users\me\AppData\Local\Discord\Update.exe"),
        new("CapCut", "capcut.id", @"C:\Users\me\AppData\Local\CapCut\Apps\CapCut.exe"),
        new("OneNote", "Office.ONENOTE", Office + "ONENOTE.EXE"),
        new("Sticky Notes (new)", "Office.Sticky", Office + "ONENOTE.EXE"),
        new("File Explorer", "Microsoft.Windows.Explorer", "::{52205FD8}"),
    ];

    private static nint _next = 100;

    private static AppWindow W(string title, string process, string exe = "", string id = "", string cls = "", bool minimized = false, bool side = false) =>
        new(new WindowInfo(++_next, "w1", title, process, 1, new Rectangle(0, 0, 800, 600), minimized, false), id, exe, cls, side);

    private static string? Open(string name, params AppWindow[] windows)
    {
        var app = Apps.First(a => a.Name == name);
        return RunningApps.Pick(windows, "explorer.exe", @"shell:AppsFolder\" + app.AppId, Apps)?.Title;
    }

    private static string? Start(string file, string args, params AppWindow[] windows) => RunningApps.Pick(windows, file, args, Apps)?.Title;

    [Fact]
    public void A_minimized_app_is_found()
    {
        var chrome = W("News - Google Chrome", "chrome", ChromeExe, minimized: true);
        Assert.Equal("News - Google Chrome", Open("Google Chrome", chrome));
        Assert.Equal("News - Google Chrome", Start("chrome", "", chrome));
        Assert.Equal("News - Google Chrome", Start(ChromeExe, "", chrome)); // "the browser"
        Assert.Equal("Untitled - Notepad", Start("notepad", "", W("Untitled - Notepad", "Notepad", minimized: true)));
    }

    [Fact]
    public void The_front_one_of_several_windows_is_chosen() =>
        Assert.Equal("B - Google Chrome", Start("chrome", "", W("B - Google Chrome", "chrome", ChromeExe), W("A - Google Chrome", "chrome", ChromeExe, minimized: true)));

    [Fact]
    public void A_floating_video_or_dialog_gives_way_to_the_main_window()
    {
        var video = W("Picture in picture", "chrome", ChromeExe, side: true);
        Assert.Equal("News - Google Chrome", Start("chrome", "", video, W("News - Google Chrome", "chrome", ChromeExe, minimized: true)));
        Assert.Equal("Picture in picture", Start("chrome", "", video));
    }

    [Fact]
    public void A_title_alone_is_not_the_app()
    {
        Assert.Null(Open("WhatsApp", W("WhatsApp Web - Google Chrome", "chrome", ChromeExe, "Chrome")));
        Assert.Null(Open("Google Chrome", W("Download Google Chrome - Microsoft Edge", "msedge", @"C:\Edge\msedge.exe", "MSEdge")));
        Assert.Null(Start("notepad", "", W("notepad.txt - Visual Studio Code", "Code")));
    }

    [Fact]
    public void A_web_app_and_its_browser_are_kept_apart()
    {
        var web = W("YouTube", "chrome", ChromeExe, "Chrome._crx_abc");
        Assert.Equal("YouTube", Open("YouTube", web));
        Assert.Null(Open("Google Chrome", web));
        Assert.Null(Start("chrome", "", web));
        Assert.Null(Start(ChromeExe, "", web));
        Assert.Null(Open("YouTube", W("YouTube - Google Chrome", "chrome", ChromeExe, "Chrome")));
    }

    [Fact]
    public void Apps_started_through_a_helper_are_found()
    {
        Assert.Equal("#general", Open("Discord", W("#general", "Discord", @"C:\Users\me\AppData\Local\Discord\app-1.0.9\Discord.exe")));
        Assert.Equal("CapCut", Open("CapCut", W("CapCut", "CapCut", @"C:\Users\me\AppData\Local\CapCut\Apps\10.0\CapCut.exe")));
        Assert.Null(Open("Discord", W("Other", "Other", @"C:\Users\me\AppData\Local\Discord\app-1.0.9\Other.exe")));
    }

    [Fact]
    public void Two_apps_of_one_program_are_told_apart_by_title()
    {
        var note = W("Plans - OneNote", "ONENOTE", Office + "ONENOTE.EXE");
        Assert.Equal("Plans - OneNote", Open("OneNote", note));
        Assert.Null(Open("Sticky Notes (new)", note));
    }

    [Fact]
    public void Only_folder_windows_count_as_file_explorer()
    {
        var desktop = W("Something", "explorer", @"C:\Windows\explorer.exe", cls: "Progman");
        var folder = W("Downloads - File Explorer", "explorer", @"C:\Windows\explorer.exe", cls: "CabinetWClass");
        Assert.Null(Start("explorer", "", desktop));
        Assert.Equal("Downloads - File Explorer", Start("explorer", "", desktop, folder));
        Assert.Equal("Downloads - File Explorer", Open("File Explorer", desktop, folder));
    }

    [Theory]
    [InlineData("https://www.google.com", "")] [InlineData("ms-settings:display", "")] [InlineData("chrome", "--incognito")]
    [InlineData(ChromeExe, "--profile-directory=\"Profile 1\"")] [InlineData(@"C:\Users\me\chrome", "")] [InlineData("chrome.docx", "")] [InlineData("", "")]
    public void Asking_for_a_page_a_file_or_a_profile_still_starts_it(string file, string args) =>
        Assert.Null(Start(file, args, W("News - Google Chrome", "chrome", ChromeExe)));

    [Fact]
    public void Settings_and_calculator_are_known_by_their_taskbar_id()
    {
        var settings = W("Settings", "ApplicationFrameHost", id: "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", minimized: true);
        var calc = W("Calculator", "ApplicationFrameHost", id: "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", minimized: true);
        Assert.Equal("Settings", Start("ms-settings:", "", calc, settings));
        Assert.Equal("Calculator", Start("calc", "", settings, calc));
    }

    [Theory]
    [InlineData("open a new notepad", true)] [InlineData("open another chrome window", true)] [InlineData("open a new chrome window", true)]
    [InlineData("open chrome", false)] [InlineData("open the news app", false)]
    public void A_new_window_is_started_when_asked_for(string said, bool isNew) => Assert.Equal(isNew, QuickOpen.WantsNew(said));
}
