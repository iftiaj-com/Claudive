using System.Collections.Concurrent;
using System.Speech.Synthesis;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Claudive.Core.Voice;

/// <summary>Microphone input as 16 kHz mono float frames. Audio stays in memory and is never written to disk.</summary>
public sealed class MicCapture : IDisposable
{
    public event Action<float[]>? Frame;
    private WaveIn? _wave;
    private string? _openName;

    public bool IsRunning => _wave != null;

    /// <summary>The microphone to use, by name. Null or empty means the Windows default.</summary>
    public string? DeviceName { get; set; }

    /// <summary>The name of the microphone in use, or null for the Windows default.</summary>
    public string? OpenName => _openName;

    /// <summary>
    /// The microphones Windows offers, by full name. The old Windows sound API cuts names at 31
    /// characters, so the full name is taken from the newer one where the start matches.
    /// </summary>
    public static List<string> ListDevices()
    {
        var full = new List<string>();
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) full.Add(d.FriendlyName);
        }
        catch { }
        var list = new List<string>();
        for (int i = 0; i < WaveIn.DeviceCount; i++)
        {
            string shortName = WaveIn.GetCapabilities(i).ProductName;
            string name = full.FirstOrDefault(f => f.StartsWith(shortName, StringComparison.OrdinalIgnoreCase)) ?? shortName;
            if (list.Contains(name)) name = $"{name} ({i + 1})";
            list.Add(name);
        }
        return list;
    }

    /// <summary>The device number for a name, or -1 (the Windows default) when it is empty or not found.</summary>
    public static int DeviceNumber(string? name, out bool found)
    {
        found = string.IsNullOrWhiteSpace(name);
        if (found) return -1;
        var names = ListDevices();
        int i = names.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        found = i >= 0;
        return i;
    }

    /// <summary>True when the chosen microphone was not found and the Windows default was used in its place.</summary>
    public bool FellBack { get; private set; }

    public void Start()
    {
        string? want = string.IsNullOrWhiteSpace(DeviceName) ? null : DeviceName;
        if (_wave != null && want == _openName) return;
        if (_wave != null) Stop(); // a different microphone was chosen
        if (WaveIn.DeviceCount == 0) throw new InvalidOperationException("No microphone was found.");
        int number = DeviceNumber(want, out bool found);
        FellBack = !found;
        var wave = new WaveIn { DeviceNumber = number, WaveFormat = new WaveFormat(EnergyVad.SampleRate, 16, 1), BufferMilliseconds = 30 };
        wave.DataAvailable += (_, e) =>
        {
            int n = e.BytesRecorded / 2;
            if (n == 0) return;
            var frame = new float[n];
            for (int i = 0; i < n; i++) frame[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            Frame?.Invoke(frame);
        };
        wave.StartRecording();
        _wave = wave;
        _openName = want;
    }

    public void Stop()
    {
        var wave = _wave;
        _wave = null;
        _openName = null;
        if (wave == null) return;
        try { wave.StopRecording(); } catch { }
        wave.Dispose();
    }

    public void Dispose() => Stop();
}

/// <summary>Reads Claude's replies aloud with a Windows voice. Optional and off by default.</summary>
public sealed class Speaker : IDisposable
{
    private SpeechSynthesizer? _synth;
    /// <summary>True while speaking, so the microphone can ignore Claudive's own voice.</summary>
    public volatile bool IsSpeaking;

    public void Speak(string text)
    {
        try
        {
            if (_synth == null)
            {
                _synth = new SpeechSynthesizer();
                _synth.SetOutputToDefaultAudioDevice();
                _synth.Rate = 1;
                _synth.SpeakStarted += (_, _) => IsSpeaking = true;
                _synth.SpeakCompleted += (_, _) => IsSpeaking = false;
            }
            _synth.SpeakAsyncCancelAll();
            _synth.SpeakAsync(text);
        }
        catch
        {
            // No voice installed or no audio device. Captions still work.
            IsSpeaking = false;
        }
    }

    public void Silence()
    {
        try { _synth?.SpeakAsyncCancelAll(); } catch { }
        IsSpeaking = false;
    }

    public void Dispose() => _synth?.Dispose();
}

/// <summary>
/// The listening side of Claudive. Three modes:
/// push (hold a key), wake (say "Hey Claude"), continuous (open microphone).
/// Speech is found and turned into text on this PC. Only finished sentences meant for
/// Claude leave this class.
/// </summary>
public sealed class VoiceController : IDisposable
{
    /// <summary>Text that was recognised, shown to the user whatever it leads to.</summary>
    public event Action<string>? Heard;
    /// <summary>
    /// The sentence so far, while it is still being spoken. It is a first guess and may change;
    /// <see cref="Heard"/> follows with the final text. An empty string means the guess is void.
    /// </summary>
    public event Action<string>? Partial;
    public event Action<string>? Command;
    public event Action? StopRequested;
    /// <summary>A phrase has ended and is about to be turned into text. Lets other work start meanwhile.</summary>
    public event Action? SpeechEnded;
    public event Action? ResumeRequested;
    public event Action<bool>? ConfirmAnswered;
    /// <summary>A command for Claudive itself (see <see cref="VoiceRouter.AppCommands"/>).</summary>
    public event Action<string>? AppCommand;
    /// <summary>Dictation started (true) or ended (false).</summary>
    public event Action<bool>? DictationChanged;
    /// <summary>Text to type into the app in front, while dictating.</summary>
    public event Action<string>? Dictate;
    /// <summary>"send", "newline" or "undo", while dictating.</summary>
    public event Action<string>? DictateKey;
    /// <summary>The wake word was said on its own. The app can show that it is listening.</summary>
    public event Action? Woke;
    /// <summary>Loudness from 0 to 1, a few times a second, for the level meter.</summary>
    public event Action<float>? Level;
    /// <summary>True from the start of a sentence until it has been turned into text.</summary>
    public event Action<bool>? Capturing;
    public event Action<string>? Status;

    public Func<bool> IsBusy { get; set; } = () => false;
    public Func<bool> IsConfirmPending { get; set; } = () => false;
    public Func<bool> IsPaused { get; set; } = () => false;
    /// <summary>When true, sound is ignored (Claudive is talking).</summary>
    public Func<bool> IsMuted { get; set; } = () => false;

    public string Mode { get; private set; } = "off";
    public string EngineName => _stt?.Name ?? "none";
    public VoiceRouter Router { get; private set; }

    private readonly AppSettings _settings;
    private readonly MicCapture _mic = new();
    private readonly EnergyVad _vad = new();
    private readonly BlockingCollection<float[]> _queue = new(new ConcurrentQueue<float[]>(), 8);
    private readonly List<float> _pushBuffer = [];
    private readonly object _lock = new();
    private ISpeechToText? _stt;
    private Thread? _worker;
    private volatile bool _pushDown;
    private bool _useMic = true;

    // Live text: the phrase in progress is read again every so often while no finished phrase waits.
    private const int LiveEveryMs = 450;
    private const int LiveMinSamples = EnergyVad.SampleRate / 2;   // half a second of speech before the first guess
    private const int LiveMaxSamples = EnergyVad.SampleRate * 15;  // very long phrases are not re-read
    private long _nextLiveTicks;
    private (int Id, int Length) _lastLive;
    private int _pushId;
    private bool _wasInSpeech;
    private long _lastLevelTicks;
    private volatile bool _disposed;

    public VoiceController(AppSettings settings)
    {
        _settings = settings;
        Router = new VoiceRouter(settings.WakePhrases, settings.WakeFollowUpSeconds);
        _mic.Frame += OnFrame;
    }

    /// <summary>Switches mode: off, push, wake or continuous. Returns false when listening could not start.</summary>
    public bool SetMode(string mode) => SetMode(mode, openMic: true);

    /// <summary>For tests: same as the real thing, but sound comes from <see cref="FeedForTest"/> and no microphone is opened.</summary>
    internal bool StartForTest(string mode) => SetMode(mode, openMic: false);

    internal void FeedForTest(float[] frame) => OnFrame(frame);

    private bool SetMode(string mode, bool openMic)
    {
        mode = mode is "push" or "wake" or "continuous" ? mode : "off";
        lock (_lock)
        {
            Mode = mode;
            _vad.Reset();
            _pushBuffer.Clear();
            _pushDown = false;
            Router = new VoiceRouter(_settings.WakePhrases, _settings.WakeFollowUpSeconds);
        }

        if (mode == "off")
        {
            _mic.Stop();
            Status?.Invoke("Voice is off.");
            return true;
        }

        try
        {
            if (_stt == null)
            {
                Status?.Invoke("Loading the speech engine…");
                _stt = SpeechToTextFactory.Create(_settings, out string note);
                Status?.Invoke(note);
                if (_stt == null) { Mode = "off"; return false; }
            }
            if (_worker == null)
            {
                _worker = new Thread(WorkLoop) { IsBackground = true, Name = "Claudive speech" };
                _worker.Start();
            }
            // In push mode the microphone is opened only while the key is held, so Windows shows
            // "microphone in use" only then.
            _useMic = openMic;
            _mic.DeviceName = _settings.Microphone;
            if (mode == "push") _mic.Stop();
            else if (openMic) { _mic.Start(); ReportFallback(); }
            return true;
        }
        catch (Exception ex)
        {
            Mode = "off";
            _mic.Stop();
            Status?.Invoke("The microphone could not be opened: " + ex.Message);
            return false;
        }
    }

    private void ReportFallback()
    {
        if (_mic.FellBack) Status?.Invoke($"The microphone \"{_settings.Microphone}\" was not found, so the Windows default is used.");
    }

    /// <summary>Push-to-talk key state. Speech is taken from key down to key up.</summary>
    public void SetPushToTalk(bool down)
    {
        if (Mode != "push") return;
        if (_useMic)
        {
            if (down)
            {
                _mic.DeviceName = _settings.Microphone;
                try { _mic.Start(); ReportFallback(); }
                catch (Exception ex) { Status?.Invoke("The microphone could not be opened: " + ex.Message); return; }
            }
            else
            {
                Thread.Sleep(150); // keep the tail of the last word when the key is let go a little early
            }
        }
        float[]? clip = null;
        lock (_lock)
        {
            if (down && !_pushDown) { _pushBuffer.Clear(); _pushDown = true; _pushId++; }
            else if (!down && _pushDown)
            {
                _pushDown = false;
                if (_pushBuffer.Count > EnergyVad.SampleRate / 4) clip = EnergyVad.TrimQuiet(_pushBuffer.ToArray()); // a quarter second at least
                _pushBuffer.Clear();
            }
        }
        if (!down && _useMic) _mic.Stop();
        if (!down && clip == null) Partial?.Invoke("");
        Capturing?.Invoke(down || clip != null);
        if (clip != null) _queue.TryAdd(clip);
    }

    private void OnFrame(float[] frame)
    {
        long now = Environment.TickCount64;
        if (now - _lastLevelTicks > 80)
        {
            _lastLevelTicks = now;
            Level?.Invoke(Math.Min(1f, EnergyVad.Rms(frame) * 12f));
        }
        if (IsMuted()) { if (Mode != "push") _vad.Reset(); return; }

        float[]? clip = null;
        bool inSpeech;
        lock (_lock)
        {
            if (Mode == "push")
            {
                if (_pushDown && _pushBuffer.Count < EnergyVad.SampleRate * 60) _pushBuffer.AddRange(frame);
                return;
            }
            if (Mode == "off") return;
            clip = _vad.Push(frame);
            inSpeech = _vad.InSpeech;
        }

        if (inSpeech != _wasInSpeech)
        {
            _wasInSpeech = inSpeech;
            if (inSpeech) Capturing?.Invoke(true);
            else if (clip == null) { Capturing?.Invoke(false); Partial?.Invoke(""); } // too short to be speech
        }
        if (clip != null && !_queue.TryAdd(clip)) Capturing?.Invoke(false); // backlog full: drop it
    }

    private void WorkLoop()
    {
        while (!_disposed)
        {
            float[]? clip;
            try
            {
                if (!_queue.TryTake(out clip, 60))
                {
                    if (_queue.IsCompleted) break;
                    LivePass(); // only when no finished phrase is waiting
                    continue;
                }
            }
            catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { break; }

            string text = "";
            try { SpeechEnded?.Invoke(); } catch (Exception) { }
            try { text = VoiceRouter.CollapseRepeats(_stt?.Transcribe(clip)); }
            catch (Exception ex) { Status?.Invoke("Speech could not be read: " + ex.Message); }
            finally { Capturing?.Invoke(false); }

            if (string.IsNullOrWhiteSpace(text)) { Partial?.Invoke(""); continue; }
            Heard?.Invoke(text);

            var action = Router.Route(text, Mode, IsBusy(), IsConfirmPending(), IsPaused());
            switch (action.Kind)
            {
                case VoiceActionKind.Command: Command?.Invoke(action.Text); break;
                case VoiceActionKind.Stop: StopRequested?.Invoke(); break;
                case VoiceActionKind.Resume: ResumeRequested?.Invoke(); break;
                case VoiceActionKind.ConfirmYes: ConfirmAnswered?.Invoke(true); break;
                case VoiceActionKind.ConfirmNo: ConfirmAnswered?.Invoke(false); break;
                case VoiceActionKind.WakeOnly: Woke?.Invoke(); break;
                case VoiceActionKind.AppCommand: AppCommand?.Invoke(action.Text); break;
                case VoiceActionKind.DictationStart: DictationChanged?.Invoke(true); break;
                case VoiceActionKind.DictationEnd: DictationChanged?.Invoke(false); break;
                case VoiceActionKind.Dictate: Dictate?.Invoke(action.Text); break;
                case VoiceActionKind.DictateKey:
                    DictateKey?.Invoke(action.Text);
                    if (action.Text == "send") DictationChanged?.Invoke(false);
                    break;
            }
        }
    }

    /// <summary>
    /// Reads the phrase in progress and reports it as a first guess. This is the same method
    /// Whisper dictation tools use: not true streaming, but a fresh pass over the words so far.
    /// </summary>
    private void LivePass()
    {
        var stt = _stt;
        if (Partial == null || !_settings.LiveText || stt is not { SupportsLive: true }) return;
        if (Environment.TickCount64 < _nextLiveTicks) return;

        float[] samples;
        int id;
        lock (_lock)
        {
            if (Mode == "push")
            {
                if (!_pushDown) return;
                samples = _pushBuffer.ToArray();
                id = -_pushId;
            }
            else if (Mode != "off" && _vad.InSpeech && _vad.TrailingSilenceMs < 240) // a pause means the final text is near
            {
                samples = _vad.LiveSamples();
                id = _vad.PhraseId;
            }
            else return;
        }
        if (samples.Length < LiveMinSamples || samples.Length > LiveMaxSamples || (id, samples.Length) == _lastLive) return;
        _lastLive = (id, samples.Length);

        long start = Environment.TickCount64;
        string text;
        try { text = stt.Transcribe(samples); }
        catch (Exception) { _nextLiveTicks = start + 5000; return; }
        long took = Environment.TickCount64 - start;
        _nextLiveTicks = start + Math.Max(LiveEveryMs, took * 3 / 2); // slower PCs refresh less often

        bool current;
        lock (_lock) current = Mode == "push" ? _pushDown && -_pushId == id : _vad.InSpeech && _vad.PhraseId == id;
        if (current && _queue.Count == 0 && !string.IsNullOrWhiteSpace(text)) Partial?.Invoke(text.Trim());
    }

    /// <summary>Runs recorded audio through the same path as the microphone. Used by tests.</summary>
    public string? TranscribeForTest(float[] samples)
    {
        _stt ??= SpeechToTextFactory.Create(_settings, out _);
        return _stt?.Transcribe(samples);
    }

    public void Dispose()
    {
        _disposed = true;
        _mic.Dispose();
        _queue.CompleteAdding();
        _stt?.Dispose();
    }
}
