using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Claudive.Core;

/// <summary>Where Claudive keeps its files. Nothing here points at the source tree.</summary>
public static class AppPaths
{
    /// <summary>Data folder. CLAUDIVE_DATA_DIR overrides it (used by tests).</summary>
    public static string DataDir
    {
        get
        {
            var over = Environment.GetEnvironmentVariable("CLAUDIVE_DATA_DIR");
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = !string.IsNullOrWhiteSpace(over) ? over : Path.Combine(local, "Claudive");
            if (string.IsNullOrWhiteSpace(over)) MoveOldDataFolder(local, dir);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>
    /// The app was called "ClaudeDive" before. Its data folder (settings, usage, routines, logs,
    /// speech models) is moved once to the new name, so nothing is lost. This is the only place
    /// the old name is kept.
    /// </summary>
    private static void MoveOldDataFolder(string local, string dir)
    {
        try
        {
            string old = Path.Combine(local, "ClaudeDive");
            if (Directory.Exists(old) && !Directory.Exists(dir)) Directory.Move(old, dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string UsageFile => Path.Combine(DataDir, "usage.json");
    public static string PlanUsageFile => Path.Combine(DataDir, "plan-usage.json");
    public static string RoutinesFile => Path.Combine(DataDir, "routines.json");
    /// <summary>Tasks, memory and About you: encrypted for this Windows user (see SecureFile).</summary>
    public static string TasksFile => Path.Combine(DataDir, "tasks.dat");
    public static string MemoryFile => Path.Combine(DataDir, "memory.dat");
    public static string PersonalFile => Path.Combine(DataDir, "personal.dat");
    public static string LogsDir => Sub("logs");
    public static string ModelsDir => Sub("models");
    /// <summary>Working folder handed to the claude CLI, so its project state stays out of the way.</summary>
    public static string WorkDir => Sub("work");

    private static string Sub(string name)
    {
        var p = Path.Combine(DataDir, name);
        Directory.CreateDirectory(p);
        return p;
    }
}

public sealed class AppSettings
{
    // Window
    public bool AlwaysOnTop { get; set; } = true;
    public double? BarLeft { get; set; }
    public double? BarTop { get; set; }
    public bool ShowLog { get; set; }
    public bool HideFromCapture { get; set; } = true;
    /// <summary>Draw an orange line around the screen while Claude works.</summary>
    public bool ShowScreenEdge { get; set; }
    /// <summary>Show the small floating orb in place of the bar.</summary>
    public bool Compact { get; set; } = true;
    /// <summary>Start well-known apps for a plain "open X" request without a Claude step.</summary>
    public bool QuickOpen { get; set; } = true;
    /// <summary>In teach mode, watch the user's progress and give the next step without being asked.</summary>
    public bool TeachFollowAlong { get; set; } = true;
    public double? OrbLeft { get; set; }
    public double? OrbTop { get; set; }

    // How Claude works
    /// <summary>do | teach | ask</summary>
    public string WorkMode { get; set; } = "do";
    /// <summary>The model name handed to the claude program with --model.</summary>
    public string Model { get; set; } = "claude-sonnet-5-6";
    /// <summary>1 once a saved Opus or Sonnet 5.5 was moved to 5.6, and the old default speed, Balanced, to Fast. Later choices stay.</summary>
    public int ModelsVersion { get; set; }
    /// <summary>How long the model thinks before it answers: low, medium, high, xhigh or max. Handed over with --effort.</summary>
    public string Effort { get; set; } = "low";

    /// <summary>The models offered in the bar's menu. Any other name can be typed in Settings.</summary>
    public static IReadOnlyList<(string Id, string Label, string Note)> KnownModels { get; } =
    [
        ("claude-haiku-5-5", "Haiku 5.5", "Quickest and lightest on your plan. Fine for simple steps."),
        ("claude-sonnet-5-6", "Sonnet 5.6", "The default. A good balance of speed and skill."),
        ("claude-opus-5-6", "Opus 5.6", "Strongest of the three and the heaviest on your plan."),
    ];

    public static IReadOnlyList<string> Efforts { get; } = ["low", "medium", "high", "xhigh", "max"];

    public static string ModelLabel(string id) =>
        KnownModels.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Label ?? id;
    public string? ClaudePath { get; set; }
    /// <summary>When false, ANTHROPIC_* variables are removed so the CLI uses the stored subscription login.</summary>
    public bool AllowApiKeyEnv { get; set; }
    public bool AttachScreenToCommand { get; set; } = true;
    /// <summary>A new task after this many idle seconds starts a fresh session.</summary>
    public int FollowUpSeconds { get; set; } = 180;

    // Eyes and hands
    /// <summary>"deliberate", "balanced" or "fast". Sets the cursor, typing, screenshot size and screen waits together.</summary>
    public string? ActionSpeed { get; set; }

    /// <summary>What one Action speed choice sets.</summary>
    public sealed record SpeedProfile(string Id, string Name, string Note, int CursorMs, int TypePauseMs, int ShotEdge, int SettleMinMs, int SettleMaxMs);

    /// <summary>The three Action speed choices offered in Settings.</summary>
    public static readonly SpeedProfile[] ActionSpeeds =
    [
        new("deliberate", "Deliberate", "Easy to watch", 350, 20, 1600, 250, 1800),
        new("balanced", "Balanced", "Easier to follow", 160, 6, 1280, 140, 1200),
        new("fast", "Fast", "Recommended", 60, 2, 960, 80, 900),
    ];

    /// <summary>The Action speed for a new install. With Sonnet 5.6 it was the quickest combo in the speed benchmark.</summary>
    public const string DefaultSpeed = "fast";

    /// <summary>The Action speed in use.</summary>
    [JsonIgnore]
    public SpeedProfile Speed => ActionSpeeds.FirstOrDefault(p => p.Id == ActionSpeed) ?? ActionSpeeds.First(p => p.Id == DefaultSpeed);

    /// <summary>Picks an Action speed and applies what it sets.</summary>
    public void SetActionSpeed(string id)
    {
        ActionSpeed = ActionSpeeds.Any(p => p.Id == id) ? id : DefaultSpeed;
        ScreenshotMaxEdge = Speed.ShotEdge;
        CursorMoveMs = Speed.CursorMs;
    }

    /// <summary>Longest edge of the screenshots, in pixels. Set by the Action speed.</summary>
    public int ScreenshotMaxEdge { get; set; } = 960;

    /// <summary>The three screenshot sizes offered in Settings: longest edge in pixels.</summary>
    public static readonly (string Name, string Note, int Edge)[] ScreenshotSizes =
        [("Small", "Faster", 960), ("Default", "Balanced", 1280), ("Large", "Slower", 1600)];

    /// <summary>Which of the three sizes a saved edge is closest to.</summary>
    public static int ScreenshotSizeIndex(int edge)
    {
        int best = 0;
        for (int i = 1; i < ScreenshotSizes.Length; i++)
            if (Math.Abs(ScreenshotSizes[i].Edge - edge) < Math.Abs(ScreenshotSizes[best].Edge - edge)) best = i;
        return best;
    }

    /// <summary>The picture shown in the orb: "claudive" or a hero's id.</summary>
    public string Avatar { get; set; } = "claudive";
    /// <summary>"2d" or "3d".</summary>
    public string AvatarStyle { get; set; } = "2d";
    /// <summary>Which way a 3D avatar faces: 0 left, 2 front, 4 right, with half turns between.</summary>
    public int AvatarTurn { get; set; } = 2;
    public const int AvatarTurns = 5;
    /// <summary>A slow, gentle float of the avatar in the orb.</summary>
    public bool AvatarFloat { get; set; }
    public int JpegQuality { get; set; } = 75;
    public int MaxElements { get; set; } = 60;
    public int CursorMoveMs { get; set; } = 60;

    // Safety
    public bool ConfirmRiskyActions { get; set; } = true;
    public int ConfirmTimeoutSeconds { get; set; } = 30;
    public bool PauseOnUserInput { get; set; } = true;
    /// <summary>"say": wait until the user says continue. "idle": go on once the user stops for a few seconds.</summary>
    public string AfterTakeover { get; set; } = "say";
    public const int ResumeIdleSeconds = 3;
    /// <summary>"ask": the confirm window. "countdown": sending goes ahead after a short countdown unless stopped.</summary>
    public string BeforeSending { get; set; } = "ask";
    public int CountdownSeconds { get; set; } = 3;
    public static readonly int[] CountdownChoices = [2, 3, 4, 5];
    /// <summary>With the countdown on, deleting and removing still ask first.</summary>
    public bool AlwaysAskDelete { get; set; } = true;
    public List<string> BlockedApps { get; set; } =
    [
        "KeePass", "KeePassXC", "1Password", "Bitwarden", "LastPass", "Dashlane", "NordPass", "ProtonPass", "RoboForm",
    ];
    /// <summary>0 means no limit.</summary>
    public long DailyTokenBudget { get; set; }
    /// <summary>Tell me when the plan's 5-hour or weekly use reaches this percent. 0 is off.</summary>
    public int UsageNoticeAt { get; set; } = 80;
    public static readonly int[] UsageNoticeChoices = [0, 50, 80, 90];
    /// <summary>Before a new request, ask to go on when the plan's use is at this percent. 0 is off.</summary>
    public int UsageAskAt { get; set; }
    public static readonly int[] UsageAskChoices = [0, 80, 90, 95];
    // Camera
    /// <summary>The camera's device id; "" is the first camera Windows lists.</summary>
    public string CameraDevice { get; set; } = "";
    /// <summary>An opened (not "kept on") camera turns off after this many seconds unused.</summary>
    public int CameraOffSeconds { get; set; } = 60;
    public static readonly int[] CameraOffChoices = [30, 60, 300];
    /// <summary>The camera window shows a mirror view, like a video call. Claude gets the real view.</summary>
    public bool CameraMirror { get; set; } = true;
    /// <summary>A question about what the user holds opens the camera by itself and sends a picture.</summary>
    public bool CameraAutoPicture { get; set; } = true;
    /// <summary>The floating window shows when the camera turns on (it can be hidden either way).</summary>
    public bool CameraShowWindow { get; set; } = true;
    /// <summary>A shortcut that turns the camera on, or off when it is on.</summary>
    public bool CameraHotkeyOn { get; set; }
    public string CameraHotkey { get; set; } = DefaultCameraHotkey;
    public const string DefaultCameraHotkey = "Ctrl + Alt + C";
    /// <summary>Width of the picture sent to Claude.</summary>
    public int CameraPictureWidth { get; set; } = 768;
    public static readonly (int Width, string Name, string Note)[] CameraPictureSizes =
        [(512, "Small", "512 px wide"), (768, "Medium", "768 px wide"), (1024, "Large", "1024 px wide")];
    /// <summary>Where the camera window was put; null until it is dragged.</summary>
    public double? CameraLeft { get; set; }
    public double? CameraTop { get; set; }

    /// <summary>Days of action log kept. 0 keeps them all.</summary>
    public int LogKeepDays { get; set; } = 90;
    public static readonly int[] LogKeepChoices = [30, 90, 365, 0];

    // Voice
    /// <summary>off | push | wake | continuous</summary>
    public string VoiceMode { get; set; } = "wake";
    public List<string> WakePhrases { get; set; } = ["hey claude", "ok claude", "okay claude", "hi claude"];
    /// <summary>Push-to-talk shortcut, as <see cref="Input.KeyBinding"/> text. "or" separates choices; "+" joins keys held together.</summary>
    public string PushToTalkKey { get; set; } = DefaultPushToTalk;
    public string Hotkey { get; set; } = DefaultHotkey;
    public const string DefaultPushToTalk = "Left Shift or Right Shift", DefaultHotkey = "Ctrl + Alt + Space";
    /// <summary>Bumped when the shortcut defaults change, so old defaults move to the new ones once.</summary>
    public int KeysVersion { get; set; }
    /// <summary>tinyasr | sherpa (Moonshine and the like) | windows. "auto", from older versions, means tinyasr.</summary>
    public string SttEngine { get; set; } = "tinyasr";
    /// <summary>The language Claudive listens in, as a <see cref="Voice.VoiceLanguages"/> code. TinyASR only.</summary>
    public string SpeechLanguage { get; set; } = Voice.VoiceLanguages.Default;
    /// <summary>Find the language of each phrase; <see cref="SpeechLanguage"/> is then where it starts.</summary>
    public bool DetectLanguage { get; set; }
    public string? SpeechModelDir { get; set; }
    /// <summary>The microphone's name, as Windows lists it. Empty means the Windows default microphone.</summary>
    public string? Microphone { get; set; }
    public bool SpeakReplies { get; set; }
    /// <summary>The Windows voice that reads replies, by name. Null means the Windows default voice.</summary>
    public string? SpeakVoice { get; set; }
    /// <summary>slow | normal | fast</summary>
    public string SpeakSpeed { get; set; } = "normal";
    public static readonly (string Id, string Name, int Rate)[] SpeakSpeeds = [("slow", "Slower", -1), ("normal", "Normal", 1), ("fast", "Faster", 3)];
    [JsonIgnore] public int SpeakRate => SpeakSpeeds.FirstOrDefault(s => s.Id == SpeakSpeed, SpeakSpeeds[1]).Rate;
    /// <summary>Show Claude's short replies as a toast near the bottom of the screen.</summary>
    public bool ShowToasts { get; set; } = true;
    /// <summary>How long a toast stays in Do mode, 0.5 to 5 seconds. It stays longer while the mouse rests on it.</summary>
    public double ToastDo { get; set; } = 1.0;
    /// <summary>How long a toast stays in Teach mode, 0.5 to 5 seconds, or 0 for "until the next toast".</summary>
    public double ToastTeach { get; set; } = 5.0;
    /// <summary>How long a toast stays in Ask mode, 0.5 to 5 seconds, or 0 for "until the next toast".</summary>
    public double ToastAsk { get; set; } = 3.0;

    public const double UntilNextToast = 0;

    // ---- captions (Claude's short replies on screen) and drawings
    /// <summary>bottom (near the bottom of the screen) | near (next to where Claude is working)</summary>
    public string CaptionPlace { get; set; } = "bottom";
    /// <summary>normal | large | larger</summary>
    public string CaptionSize { get; set; } = "normal";
    /// <summary>white | yellow | orange | green | blue</summary>
    public string CaptionColor { get; set; } = "white";
    public static readonly (string Id, string Name, double Size)[] CaptionSizes = [("normal", "Normal", 13.5), ("large", "Large", 16.5), ("larger", "Larger", 20)];
    public static readonly (string Id, string Name, string Hex)[] CaptionColors =
        [("white", "White", "#F5F4EF"), ("yellow", "Yellow", "#F2D46B"), ("orange", "Orange", "#F0A07E"), ("green", "Green", "#8FD18A"), ("blue", "Blue", "#8DBEF0")];
    [JsonIgnore] public double CaptionFontSize => CaptionSizes.FirstOrDefault(x => x.Id == CaptionSize, CaptionSizes[0]).Size;
    [JsonIgnore] public string CaptionHex => CaptionColors.FirstOrDefault(x => x.Id == CaptionColor, CaptionColors[0]).Hex;

    /// <summary>One size step up (+1) or down (-1). False when it is already at the end.</summary>
    public bool StepCaptionSize(int direction)
    {
        int i = Math.Max(0, Array.FindIndex(CaptionSizes, x => x.Id == CaptionSize));
        int next = Math.Clamp(i + Math.Sign(direction), 0, CaptionSizes.Length - 1);
        CaptionSize = CaptionSizes[next].Id;
        return next != i;
    }

    /// <summary>The color of Claude's drawings when it names none: orange | red | yellow | green | blue</summary>
    public string DrawColor { get; set; } = "orange";
    public static readonly (string Id, string Name)[] DrawColors = [("orange", "Orange"), ("red", "Red"), ("yellow", "Yellow"), ("green", "Green"), ("blue", "Blue")];
    /// <summary>How long drawings stay, in seconds, when Claude does not say. 0 means until they are cleared.</summary>
    public int DrawSeconds { get; set; } = 10;
    public static readonly int[] DrawChoices = [5, 10, 20, 30, 0];
    /// <summary>The ring that follows the pointer while Claude works.</summary>
    public bool PointerGlow { get; set; } = true;
    /// <summary>The bar shows today's token count.</summary>
    public bool ShowTokenUsage { get; set; } = true;
    /// <summary>The bar shows how much of the plan's 5-hour window is used.</summary>
    public bool ShowPlanPercent { get; set; } = true;

    /// <summary>The toast time for a mode, in seconds; 0 means it stays until the next toast or a close.</summary>
    public double ToastSecondsFor(string mode) => mode switch { "teach" => ToastTeach, "ask" => ToastAsk, _ => ToastDo };

    /// <summary>A toast time as the settings allow it: half-second steps from 0.5 to 5, or 0 where allowed.</summary>
    /// <summary>A shortcut in its tidy written form, or the fallback when it can't be read or used.</summary>
    public static string CleanKeys(string? text, string fallback) =>
        Input.KeyBinding.TryParse(text ?? "", out var b) && b.Problem() == null ? b.ToString() : fallback;

    public static double CleanToastTime(double v, double fallback, bool allowUntilNext) =>
        !double.IsFinite(v) ? fallback
        : v <= 0 ? (allowUntilNext ? UntilNextToast : fallback)
        : Math.Round(Math.Clamp(v, 0.5, 5) * 2) / 2;
    /// <summary>Show the words of a sentence while it is still being spoken (local speech model only).</summary>
    public bool LiveText { get; set; } = true;
    /// <summary>After a wake phrase, how long Claudive keeps listening without one. Each request, and each reply, starts the time again.</summary>
    public int AwakeMinutes { get; set; } = 2;
    public static readonly int[] AwakeChoices = [1, 2, 3, 4, 5, 10, 15, 20, 25, 30];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AppSettings Load(string? path = null)
    {
        path ??= AppPaths.SettingsFile;
        try
        {
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOpts);
                if (s != null) return s.Normalize();
            }
        }
        catch
        {
            // A broken settings file must not stop the app. Defaults are used and the file is left alone.
        }
        return new AppSettings();
    }

    public void Save(string? path = null)
    {
        path ??= AppPaths.SettingsFile;
        ModelsVersion = 1; // what is saved from here on is the user's own choice
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts));
    }

    private AppSettings Normalize()
    {
        WorkMode = OneOf(WorkMode, "do", "do", "teach", "ask");
        Model = string.IsNullOrWhiteSpace(Model) ? "claude-sonnet-5-6" : Model.Trim();
        if (ModelsVersion < 1)
        {
            Model = Model switch { "claude-sonnet-5-5" => "claude-sonnet-5-6", "claude-opus-5-5" => "claude-opus-5-6", _ => Model };
        }
        Effort = OneOf(Effort, "low", [.. Efforts]);
        VoiceMode = OneOf(VoiceMode, "wake", "off", "push", "wake", "continuous");
        SttEngine = OneOf(SttEngine, "tinyasr", "tinyasr", "sherpa", "windows");
        SpeechLanguage = Voice.VoiceLanguages.Find(SpeechLanguage)?.Code ?? Voice.VoiceLanguages.Default;
        ScreenshotMaxEdge = Math.Clamp(ScreenshotMaxEdge, 640, 2560);
        // Before Action speed, the screenshot size was its own choice: the nearest speed takes its place.
        if (ActionSpeed is null) ActionSpeed = ScreenshotSizeIndex(ScreenshotMaxEdge) switch { 0 => "fast", 2 => "deliberate", _ => "balanced" };
        SetActionSpeed(ActionSpeed.Trim().ToLowerInvariant());
        if (ModelsVersion < 1)
        {
            if (ActionSpeed == "balanced") SetActionSpeed(DefaultSpeed);
            ModelsVersion = 1;
        }
        AfterTakeover = OneOf(AfterTakeover, "say", "say", "idle");
        BeforeSending = OneOf(BeforeSending, "ask", "ask", "countdown");
        CountdownSeconds = Math.Clamp(CountdownSeconds, CountdownChoices[0], CountdownChoices[^1]);
        // Core to speed, so always on.
        if (!SpeakSpeeds.Any(x => x.Id == SpeakSpeed)) SpeakSpeed = "normal";
        if (CaptionPlace is not ("bottom" or "near")) CaptionPlace = "bottom";
        if (!CaptionSizes.Any(x => x.Id == CaptionSize)) CaptionSize = "normal";
        if (!CaptionColors.Any(x => x.Id == CaptionColor)) CaptionColor = "white";
        if (!DrawColors.Any(x => x.Id == DrawColor)) DrawColor = "orange";
        if (!DrawChoices.Contains(DrawSeconds)) DrawSeconds = 10;
        if (!UsageNoticeChoices.Contains(UsageNoticeAt)) UsageNoticeAt = 80;
        if (!UsageAskChoices.Contains(UsageAskAt)) UsageAskAt = 0;
        if (!LogKeepChoices.Contains(LogKeepDays)) LogKeepDays = 90;
        if (!CameraOffChoices.Contains(CameraOffSeconds)) CameraOffSeconds = 60;
        if (!CameraPictureSizes.Any(x => x.Width == CameraPictureWidth)) CameraPictureWidth = 768;
        CameraDevice ??= "";
        CameraHotkey = CleanKeys(CameraHotkey, DefaultCameraHotkey);
        AttachScreenToCommand = true;
        QuickOpen = true;
        AwakeMinutes = Math.Clamp(AwakeMinutes, 1, 30);
        if (KeysVersion < 1)
        {
            // The old default (F9), or a plain "Shift" that never worked, becomes Left Shift or Right Shift.
            if (PushToTalkKey is null || PushToTalkKey.Trim().ToLowerInvariant() is "f9" or "shift") PushToTalkKey = DefaultPushToTalk;
            KeysVersion = 1;
        }
        PushToTalkKey = CleanKeys(PushToTalkKey, DefaultPushToTalk);
        Hotkey = CleanKeys(Hotkey, DefaultHotkey);
        AvatarStyle = AvatarStyle == "3d" ? "3d" : "2d";
        AvatarTurn = Math.Clamp(AvatarTurn, 0, AvatarTurns - 1);
        if (string.IsNullOrWhiteSpace(Avatar) || Avatar.Any(c => !char.IsAsciiLetterOrDigit(c))) Avatar = "claudive";
        JpegQuality = Math.Clamp(JpegQuality, 30, 95);
        MaxElements = Math.Clamp(MaxElements, 0, 200);
        CursorMoveMs = Math.Clamp(CursorMoveMs, 0, 2000);
        ConfirmTimeoutSeconds = Math.Clamp(ConfirmTimeoutSeconds, 5, 300);
        ToastDo = CleanToastTime(ToastDo, 1, allowUntilNext: false);
        ToastTeach = CleanToastTime(ToastTeach, 5, allowUntilNext: true);
        ToastAsk = CleanToastTime(ToastAsk, 3, allowUntilNext: true);
        BlockedApps ??= [];
        WakePhrases ??= [];
        return this;
    }

    private static string OneOf(string? value, string fallback, params string[] allowed)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        return allowed.Contains(v) ? v : fallback;
    }
}
