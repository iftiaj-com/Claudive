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
    public static string RoutinesFile => Path.Combine(DataDir, "routines.json");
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
    public string Model { get; set; } = "claude-sonnet-5-5";
    /// <summary>How long the model thinks before it answers: low, medium, high, xhigh or max. Handed over with --effort.</summary>
    public string Effort { get; set; } = "low";

    /// <summary>The models offered in the bar's menu. Any other name can be typed in Settings.</summary>
    public static IReadOnlyList<(string Id, string Label, string Note)> KnownModels { get; } =
    [
        ("claude-haiku-5-5", "Haiku 5.5", "Quickest and lightest on your plan. Fine for simple steps."),
        ("claude-sonnet-5-5", "Sonnet 5.5", "The default. A good balance of speed and skill."),
        ("claude-opus-5-5", "Opus 5.5", "Strongest of the three and the heaviest on your plan."),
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
    public int ScreenshotMaxEdge { get; set; } = 1280;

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
    public int CursorMoveMs { get; set; } = 160;

    // Safety
    public bool ConfirmRiskyActions { get; set; } = true;
    public int ConfirmTimeoutSeconds { get; set; } = 30;
    public bool PauseOnUserInput { get; set; } = true;
    public List<string> BlockedApps { get; set; } =
    [
        "KeePass", "KeePassXC", "1Password", "Bitwarden", "LastPass", "Dashlane", "NordPass", "ProtonPass", "RoboForm",
    ];
    /// <summary>0 means no limit.</summary>
    public long DailyTokenBudget { get; set; }

    // Voice
    /// <summary>off | push | wake | continuous</summary>
    public string VoiceMode { get; set; } = "wake";
    public List<string> WakePhrases { get; set; } = ["hey claude", "ok claude", "okay claude", "hi claude"];
    public string PushToTalkKey { get; set; } = "F9";
    public string Hotkey { get; set; } = "Ctrl+Alt+Space";
    /// <summary>auto | sherpa | windows</summary>
    public string SttEngine { get; set; } = "auto";
    public string? SpeechModelDir { get; set; }
    /// <summary>The microphone's name, as Windows lists it. Empty means the Windows default microphone.</summary>
    public string? Microphone { get; set; }
    public bool SpeakReplies { get; set; }
    /// <summary>Show Claude's short replies as a toast near the bottom of the screen.</summary>
    public bool ShowToasts { get; set; } = true;
    /// <summary>How long a toast stays in Do mode, 0.5 to 5 seconds. It stays longer while the mouse rests on it.</summary>
    public double ToastDo { get; set; } = 1.0;
    /// <summary>How long a toast stays in Teach mode, 0.5 to 5 seconds, or 0 for "until the next toast".</summary>
    public double ToastTeach { get; set; } = 5.0;
    /// <summary>How long a toast stays in Ask mode, 0.5 to 5 seconds, or 0 for "until the next toast".</summary>
    public double ToastAsk { get; set; } = 3.0;

    public const double UntilNextToast = 0;

    /// <summary>The toast time for a mode, in seconds; 0 means it stays until the next toast or a close.</summary>
    public double ToastSecondsFor(string mode) => mode switch { "teach" => ToastTeach, "ask" => ToastAsk, _ => ToastDo };

    /// <summary>A toast time as the settings allow it: half-second steps from 0.5 to 5, or 0 where allowed.</summary>
    public static double CleanToastTime(double v, double fallback, bool allowUntilNext) =>
        !double.IsFinite(v) ? fallback
        : v <= 0 ? (allowUntilNext ? UntilNextToast : fallback)
        : Math.Round(Math.Clamp(v, 0.5, 5) * 2) / 2;
    /// <summary>Show the words of a sentence while it is still being spoken (local speech model only).</summary>
    public bool LiveText { get; set; } = true;
    public int WakeFollowUpSeconds { get; set; } = 8;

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
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts));
    }

    private AppSettings Normalize()
    {
        WorkMode = OneOf(WorkMode, "do", "do", "teach", "ask");
        Model = string.IsNullOrWhiteSpace(Model) ? "claude-sonnet-5-5" : Model.Trim();
        Effort = OneOf(Effort, "low", [.. Efforts]);
        VoiceMode = OneOf(VoiceMode, "wake", "off", "push", "wake", "continuous");
        SttEngine = OneOf(SttEngine, "auto", "auto", "sherpa", "windows");
        ScreenshotMaxEdge = Math.Clamp(ScreenshotMaxEdge, 640, 2560);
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
