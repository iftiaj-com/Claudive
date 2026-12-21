using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Claudive.Core.Screen;

namespace Claudive.Core.Camera;

/// <summary>One picture from the camera, as 32-bit BGRA rows (no padding).</summary>
public sealed record CameraFrame(byte[] Bgra, int Width, int Height, long Number);

/// <summary>Something that gives camera pictures: the webcam, or a stand-in in tests.</summary>
public interface ICameraSource
{
    /// <summary>Starts the camera. Throws <see cref="CameraException"/> with words for the user.</summary>
    Task StartAsync(string? device, CancellationToken ct);
    Task StopAsync();
    CameraFrame? Latest { get; }
    event Action? FrameArrived;
}

public sealed class CameraException(string message) : Exception(message);

/// <summary>The source until the app sets the real one.</summary>
public sealed class NoCamera : ICameraSource
{
    public Task StartAsync(string? device, CancellationToken ct) => throw new CameraException("No camera is set up in this copy of Claudive.");
    public Task StopAsync() => Task.CompletedTask;
    public CameraFrame? Latest => null;
    public event Action? FrameArrived { add { } remove { } }
}

public enum CameraMode { Off, Open, KeptOn }

/// <summary>
/// Claudive's own camera. "Open" turns itself off after a quiet time; "kept on" stays until
/// turned off. Pictures stay in memory only: nothing is written to disk, and only one picture
/// goes to Claude for each request about seeing, or each time Claude's camera tool asks.
/// </summary>
public sealed class CameraHub : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Func<DateTime> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Timer _timer;
    private DateTime _lastUse;

    public ICameraSource Source { get; set; }
    public CameraMode Mode { get; private set; }
    public bool WindowShown { get; private set; }
    public bool IsOn => Mode != CameraMode.Off;
    /// <summary>Why the camera did not start last time, for the user.</summary>
    public string? Problem { get; private set; }

    /// <summary>Mode, window or problem changed.</summary>
    public event Action? Changed;
    /// <summary>A line for the activity log (text only).</summary>
    public event Action<string>? Activity;

    public CameraHub(AppSettings settings, ICameraSource source, Func<DateTime>? now = null, bool autoTimer = true)
    {
        _settings = settings;
        Source = source;
        _now = now ?? (() => DateTime.Now);
        _timer = new Timer(_ => CheckIdle(), null, autoTimer ? 1000 : Timeout.Infinite, autoTimer ? 1000 : Timeout.Infinite);
    }

    /// <summary>Seconds left before an "open" camera turns itself off; null when it stays on or is off.</summary>
    public int? SecondsLeft => Mode == CameraMode.Open ? Math.Max(0, (int)Math.Ceiling(_settings.CameraOffSeconds - (_now() - _lastUse).TotalSeconds)) : null;

    /// <summary>Turns the camera on (or changes how long it stays) and shows the window.</summary>
    public async Task<bool> OpenAsync(bool keepOn, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool wasOff = Mode == CameraMode.Off;
            if (Mode == CameraMode.Off)
            {
                try { await Source.StartAsync(_settings.CameraDevice.Length > 0 ? _settings.CameraDevice : null, ct).ConfigureAwait(false); }
                catch (CameraException ex)
                {
                    Problem = ex.Message;
                    Activity?.Invoke("camera: could not start: " + ex.Message);
                    Changed?.Invoke();
                    return false;
                }
                Activity?.Invoke("camera: on" + (keepOn ? ", kept on" : ""));
            }
            else if (keepOn && Mode != CameraMode.KeptOn) Activity?.Invoke("camera: kept on");
            Problem = null;
            Mode = keepOn || Mode == CameraMode.KeptOn ? CameraMode.KeptOn : CameraMode.Open;
            WindowShown = wasOff ? _settings.CameraShowWindow : true;
            _lastUse = _now();
            Changed?.Invoke();
            return true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>"Keep on" back to "open": it turns itself off after the quiet time again.</summary>
    public void LetTurnOff()
    {
        if (Mode != CameraMode.KeptOn) return;
        Mode = CameraMode.Open;
        _lastUse = _now();
        Changed?.Invoke();
    }

    public void SetWindow(bool shown)
    {
        if (!IsOn || WindowShown == shown) return;
        WindowShown = shown;
        _lastUse = _now();
        Activity?.Invoke(shown ? "camera: window shown" : "camera: window hidden");
        Changed?.Invoke();
    }

    public async Task TurnOffAsync(string why = "turned off")
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Mode == CameraMode.Off) return;
            Mode = CameraMode.Off;
            WindowShown = false;
            try { await Source.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            Activity?.Invoke("camera: " + why);
            Changed?.Invoke();
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// After the camera choice changed: a camera that is on moves to the new one and keeps its mode.
    /// If the new one does not start, the camera turns off and Problem says why.
    /// </summary>
    public async Task SwitchDeviceAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Mode == CameraMode.Off) return;
            try { await Source.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            try
            {
                await Source.StartAsync(_settings.CameraDevice.Length > 0 ? _settings.CameraDevice : null, ct).ConfigureAwait(false);
                Problem = null;
                _lastUse = _now();
                Activity?.Invoke("camera: switched to the chosen camera");
            }
            catch (CameraException ex)
            {
                Mode = CameraMode.Off;
                WindowShown = false;
                Problem = ex.Message;
                Activity?.Invoke("camera: could not switch: " + ex.Message);
            }
            Changed?.Invoke();
        }
        finally { _gate.Release(); }
    }

    private void CheckIdle()
    {
        if (Mode == CameraMode.Open && (_now() - _lastUse).TotalSeconds >= _settings.CameraOffSeconds)
            _ = TurnOffAsync($"off after {_settings.CameraOffSeconds} s unused");
        else if (Mode == CameraMode.Open) Changed?.Invoke(); // the window's count-down
    }

    /// <summary>For tests: the timer's check, on demand.</summary>
    internal void Tick() => CheckIdle();

    /// <summary>
    /// A picture for Claude. When the camera is off and <paramref name="openIfOff"/> is set, it is
    /// turned on (as "open") and given time to settle: the first frames are often dark.
    /// </summary>
    public async Task<byte[]?> PictureAsync(bool openIfOff, CancellationToken ct = default)
    {
        bool started = false;
        if (!IsOn)
        {
            if (!openIfOff || !await OpenAsync(keepOn: false, ct).ConfigureAwait(false)) return null;
            started = true;
        }
        _lastUse = _now();
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (Source.Latest == null && wait.ElapsedMilliseconds < 6000) await Task.Delay(50, ct).ConfigureAwait(false);
        if (Source.Latest == null)
        {
            Problem = "The camera sent no picture.";
            Changed?.Invoke();
            return null;
        }
        if (started)
        {
            // Light and focus settle during the first second.
            long first = Source.Latest.Number;
            await Task.Delay(SettleMs, ct).ConfigureAwait(false);
            while (Source.Latest!.Number < first + 3 && wait.ElapsedMilliseconds < 6000) await Task.Delay(50, ct).ConfigureAwait(false);
        }
        var frame = Source.Latest!;
        var jpeg = ToJpeg(frame, _settings.CameraPictureWidth, mirror: false);
        Activity?.Invoke($"camera: picture sent ({frame.Width}x{frame.Height} as {jpeg.Length / 1024} KB)");
        return jpeg;
    }

    /// <summary>How long a just-started camera is given before the picture.</summary>
    public int SettleMs { get; set; } = 1000;

    /// <summary>A JPEG no wider than maxWidth. Claude gets the real (not mirrored) view.</summary>
    public static byte[] ToJpeg(CameraFrame f, int maxWidth, bool mirror)
    {
        using var full = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppRgb);
        var data = full.LockBits(new Rectangle(0, 0, f.Width, f.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < f.Height; y++)
                Marshal.Copy(f.Bgra, y * f.Width * 4, data.Scan0 + y * data.Stride, f.Width * 4);
        }
        finally { full.UnlockBits(data); }
        if (mirror) full.RotateFlip(RotateFlipType.RotateNoneFlipX);
        if (f.Width <= maxWidth) return ScreenCapture.ToJpeg(full, 80);
        int h = (int)Math.Round(f.Height * (double)maxWidth / f.Width);
        using var small = new Bitmap(maxWidth, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(full, 0, 0, maxWidth, h);
        }
        return ScreenCapture.ToJpeg(small, 80);
    }

    public void Dispose()
    {
        _timer.Dispose();
        try { Source.StopAsync().Wait(2000); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }
}

/// <summary>Whether a request is about what the camera sees.</summary>
public static partial class CameraIntent
{
    // Always about the camera: it names the camera or the user's body or hands.
    [GeneratedRegex(@"\b(camera|cam|webcam|web cam|in my hands?|i'?m holding|i am holding|holding up|what am i holding|see me|look at me|how do i look|my face|my outfit|what i'?m wearing|what i am wearing|show(ing)? you (this|something|it)|hold(ing)? (this|it) up)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Explicit();

    // Only when the camera is already on: short "this" questions with no screen words.
    [GeneratedRegex(@"^\W*(hey claude\W*)?(can you |could you |do you )?(look at|see|check|what'?s|what is|what are|identify|read|describe) (this|these|that|it)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Deictic();

    [GeneratedRegex(@"\b(screen|page|window|tab|site|website|email|mail|file|document|folder|app|desktop|monitor|browser|chat|message|text box|button|menu|link|video|picture on|photo on)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ScreenWords();

    // The camera's own commands are not questions about what it sees.
    [GeneratedRegex(@"^\W*(open|close|start|stop|hide|show|turn( on| off)?|keep|leave|switch)\b.*\b(camera|webcam|cam)\b\W*(on|off|open|window)?\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex Command();

    private const string Noun = @"(?:(?:the|my|your|claudive's|claudives|claudive|claude's|claude) )?(?:camera|cam|webcam|web cam|camra|camara|kamera|camera's)(?: (?:window|feed|view|preview|app))?";

    [GeneratedRegex(@"^(?:(?:close|turn off|switch off|shut|shut off|shut down|stop|exit|kill|end|disable|quit|turn of) " + Noun + @"|(?:turn|switch|shut) " + Noun + @" (?:off|down|of)|" + Noun + @" off)$")]
    private static partial Regex OffWords();
    [GeneratedRegex(@"^(?:(?:keep|leave) " + Noun + @" (?:on|open|running|going)|" + Noun + @" (?:always on|stay on|stays on)|keep " + Noun + ")$")]
    private static partial Regex KeepWords();
    [GeneratedRegex(@"^(?:open|turn on|switch on|start|enable|launch|use|bring up) " + Noun + @"$|^(?:turn|switch) " + Noun + @" on$|^" + Noun + @" on$")]
    private static partial Regex OnWords();
    [GeneratedRegex(@"^(?:hide|minimize|minimise|tuck away) " + Noun + "$")]
    private static partial Regex HideWords();
    [GeneratedRegex(@"^(?:show|unhide|bring back|restore|show me) " + Noun + "$")]
    private static partial Regex ShowWords();

    /// <summary>
    /// The camera command in a normalized line with filler words already let go ("close the
    /// camera window", "turn the webcam off"), as an app command key, or null.
    /// </summary>
    public static string? CommandFor(string core)
    {
        if (core.Length == 0 || core.Split(' ').Length > 8) return null;
        if (KeepWords().IsMatch(core)) return "camera:keep";
        if (OffWords().IsMatch(core)) return "camera:off";
        if (HideWords().IsMatch(core)) return "camera:hide";
        if (ShowWords().IsMatch(core)) return "camera:show";
        if (OnWords().IsMatch(core)) return "camera:open";
        return null;
    }

    public static bool WantsSight(string text, bool cameraOn)
    {
        if (string.IsNullOrWhiteSpace(text) || Command().IsMatch(text)) return false;
        // "Perfect, close the camera" is a command, not a question about the picture.
        if (Claudive.Core.Voice.VoiceRouter.AppCommandFor(text) is { } key && key.StartsWith("camera:", StringComparison.Ordinal)) return false;
        if (Explicit().IsMatch(text)) return !Regex.IsMatch(text, @"\b(screen|monitor)\b.*\bcamera\b|\bcamera (app|settings)\b", RegexOptions.IgnoreCase);
        return cameraOn && Deictic().IsMatch(text) && !ScreenWords().IsMatch(text) && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 10;
    }
}
