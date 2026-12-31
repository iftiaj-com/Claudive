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
    private string _lastText = "";
    private long _lastEndTicks;
    /// <summary>True while speaking, so the microphone can tell Claudive's own voice from the user's.</summary>
    public volatile bool IsSpeaking;

    /// <summary>The Windows voice to use, by name, or null for the default.</summary>
    public string? VoiceName { get; set; }
    /// <summary>-10 (slowest) to 10 (fastest).</summary>
    public int Rate { get; set; } = 1;

    /// <summary>The voices installed for Windows speech (SAPI).</summary>
    public static List<string> InstalledVoices()
    {
        try
        {
            using var s = new SpeechSynthesizer();
            return s.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList();
        }
        catch { return []; }
    }

    /// <summary>What is being said now, or was said in the last moment. Null when quiet.</summary>
    public string? SpokenText => IsSpeaking || Environment.TickCount64 - Volatile.Read(ref _lastEndTicks) < 1500 ? _lastText : null;

    public void Speak(string text)
    {
        try
        {
            if (_synth == null)
            {
                _synth = new SpeechSynthesizer();
                _synth.SetOutputToDefaultAudioDevice();
                _synth.SpeakStarted += (_, _) => IsSpeaking = true;
                _synth.SpeakCompleted += (_, _) => { IsSpeaking = false; Volatile.Write(ref _lastEndTicks, Environment.TickCount64); };
            }
            _synth.SpeakAsyncCancelAll();
            _synth.Rate = Math.Clamp(Rate, -10, 10);
            if (!string.IsNullOrWhiteSpace(VoiceName))
            {
                try { _synth.SelectVoice(VoiceName); } catch (ArgumentException) { } // not installed any more: keep the current one
            }
            _lastText = text;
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
        Volatile.Write(ref _lastEndTicks, Environment.TickCount64);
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
    /// <summary>The user said "go to sleep" (or the like): the wake phrase is needed again.</summary>
    public event Action? Slept;
    /// <summary>Loudness from 0 to 1, a few times a second, for the level meter.</summary>
    public event Action<float>? Level;
    /// <summary>True from the start of a sentence until it has been turned into text.</summary>
    public event Action<bool>? Capturing;
    public event Action<string>? Status;
    /// <summary>The user cut in while Claudive was talking: the voice should stop.</summary>
    public event Action? CutIn;
    /// <summary>
    /// The speaker paused mid-phrase (about 300 ms) and the live text so far is given. The final
    /// text follows once the pause is long enough. Lets a plain "open X" start before then.
    /// </summary>
    public event Action<string>? Settling;
    private const int SettleSilenceMs = 300;
    private bool _settleArmed;
    private volatile int _settleWanted = -1;

    public Func<bool> IsBusy { get; set; } = () => false;
    public Func<bool> IsConfirmPending { get; set; } = () => false;
    public Func<bool> IsPaused { get; set; } = () => false;
    /// <summary>True while Claudive is talking. What is heard meanwhile must cut in to count.</summary>
    public Func<bool> IsMuted { get; set; } = () => false;
    /// <summary>What Claudive is saying now or just said, to tell its own voice from the user's. Null when quiet.</summary>
    public Func<string?> SpokenText { get; set; } = () => null;

    public string Mode { get; private set; } = "off";
    public string EngineName => _stt?.Name ?? "none";
    public VoiceRouter Router { get; private set; }

    private readonly AppSettings _settings;
    private readonly MicCapture _mic = new();
    private readonly EnergyVad _vad = new();
    /// <summary>A finished phrase; DuringTalk when part of it was heard while Claudive was talking.</summary>
    private sealed record Clip(float[] Samples, bool DuringTalk);
    private readonly BlockingCollection<Clip> _queue = new(new ConcurrentQueue<Clip>(), 8);
    private volatile bool _talkInPhrase;
    private readonly List<float> _pushBuffer = [];
    private readonly object _lock = new();
    private ISpeechToText? _stt;
    private string? _sttKey;                    // the settings the engine was made with
    private readonly object _sttLock = new();   // held while the engine reads or is swapped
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
        Router = new VoiceRouter(settings.WakePhrases, settings.AwakeMinutes * 60);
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
            Router = new VoiceRouter(_settings.WakePhrases, _settings.AwakeMinutes * 60);
        }

        if (mode == "off")
        {
            _mic.Stop();
            Status?.Invoke("Voice is off.");
            return true;
        }

        try
        {
            string key = EngineKey();
            if (_stt == null || key != _sttKey) // first use, or another model or language was chosen
            {
                Status?.Invoke("Loading the speech engine…");
                string note;
                lock (_sttLock)
                {
                    _stt?.Dispose();
                    _stt = null;
                    _stt = SpeechToTextFactory.Create(_settings, out note);
                    _sttKey = key;
                }
                Status?.Invoke(note);
                if (_stt == null) { Mode = "off"; _mic.Stop(); return false; }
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

    private string EngineKey() => string.Join('|', _settings.SttEngine, _settings.SpeechModelDir, _settings.SpeechLanguage, _settings.DetectLanguage);

    /// <summary>Reads a clip with the engine in use. The language is the one it was heard in.</summary>
    private string Read(float[] samples, bool live, out string language)
    {
        lock (_sttLock)
        {
            string text = (live ? _stt?.TranscribeLive(samples) : _stt?.Transcribe(samples)) ?? "";
            language = _stt?.Language ?? VoiceLanguages.Default;
            return text;
        }
    }

    private void ReportFallback()
    {
        if (_mic.FellBack) Status?.Invoke($"The microphone \"{_settings.Microphone}\" was not found, so the Windows default is used.");
    }

    /// <summary>Push-to-talk key state. Speech is taken from key down to key up.</summary>
    /// <summary>Push to talk was spoiled (Shift held to type a capital): what was heard is dropped.</summary>
    public void CancelPushToTalk()
    {
        if (Mode != "push") return;
        bool was;
        lock (_lock) { was = _pushDown; _pushDown = false; _pushBuffer.Clear(); }
        if (!was) return;
        if (_useMic) _mic.Stop();
        Partial?.Invoke("");
        Capturing?.Invoke(false);
    }

    public void SetPushToTalk(bool down)
    {
        if (Mode != "push") return;
        if (down) CutIn?.Invoke(); // holding the key to speak silences Claudive's voice at once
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
        if (clip != null) _queue.TryAdd(new Clip(clip, false));
    }

    private void OnFrame(float[] frame)
    {
        long now = Environment.TickCount64;
        if (now - _lastLevelTicks > 80)
        {
            _lastLevelTicks = now;
            Level?.Invoke(Math.Min(1f, EnergyVad.Rms(frame) * 12f));
        }
        bool talking = IsMuted();
        if (talking && Mode == "push") return; // the key press already silenced the voice; this is its tail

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
            // A pause mid-phrase: the worker reads the whole phrase so far once, for an early start.
            // Each pause counts once ("Hey Claude ... open Notepad" has two).
            if (!inSpeech || _vad.TrailingSilenceMs < SettleSilenceMs) _settleArmed = inSpeech;
            else if (_settleArmed && !talking && Settling != null)
            {
                _settleArmed = false;
                _settleWanted = _vad.PhraseId;
            }
        }

        if (talking && inSpeech) _talkInPhrase = true;
        if (inSpeech != _wasInSpeech)
        {
            _wasInSpeech = inSpeech;
            if (inSpeech) Capturing?.Invoke(true);
            else if (clip == null) { Capturing?.Invoke(false); Partial?.Invoke(""); } // too short to be speech
        }
        if (clip != null)
        {
            bool duringTalk = _talkInPhrase || talking;
            _talkInPhrase = false;
            if (!_queue.TryAdd(new Clip(clip, duringTalk))) Capturing?.Invoke(false); // backlog full: drop it
        }
        else if (!inSpeech) _talkInPhrase = talking;
    }

    private void WorkLoop()
    {
        while (!_disposed)
        {
            Clip? clip;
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

            string text = "", language = VoiceLanguages.Default;
            try { SpeechEnded?.Invoke(); } catch (Exception) { }
            try { text = VoiceRouter.CollapseRepeats(Read(clip.Samples, live: false, out language)); }
            catch (Exception ex) { Status?.Invoke("Speech could not be read: " + ex.Message); }
            finally { Capturing?.Invoke(false); }

            if (string.IsNullOrWhiteSpace(text)) { Partial?.Invoke(""); continue; }
            // "Hey Claude", stop, go on, yes and no in the user's language act like the English ones.
            string meant = LocalPhrases.ToEnglish(text, language, control: clip.DuringTalk || IsBusy() || IsPaused() || Router.Dictating, answer: IsConfirmPending());
            if (clip.DuringTalk)
            {
                // Heard over Claudive's own voice: its own words heard back are dropped, and the user's
                // words count only when they cut in on purpose.
                if (BargeIn.IsEcho(text, SpokenText()) || !BargeIn.CutsIn(Router, meant, IsConfirmPending())) { Partial?.Invoke(""); continue; }
                CutIn?.Invoke();
                if (BargeIn.IsQuiet(meant) && !IsBusy() && !IsConfirmPending() && !IsPaused()) { Heard?.Invoke(text); continue; } // just "be quiet"
            }
            Heard?.Invoke(text);

            var action = Router.Route(meant, Mode, IsBusy(), IsConfirmPending(), IsPaused());
            switch (action.Kind)
            {
                case VoiceActionKind.Command: Command?.Invoke(action.Text); break;
                case VoiceActionKind.Stop: StopRequested?.Invoke(); break;
                case VoiceActionKind.Resume: ResumeRequested?.Invoke(); break;
                case VoiceActionKind.ConfirmYes: ConfirmAnswered?.Invoke(true); break;
                case VoiceActionKind.ConfirmNo: ConfirmAnswered?.Invoke(false); break;
                case VoiceActionKind.WakeOnly: Woke?.Invoke(); break;
                case VoiceActionKind.Sleep: Slept?.Invoke(); break;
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
        SettlePass();
        var stt = _stt;
        if (Partial == null || !_settings.LiveText || stt is not { SupportsLive: true } || IsMuted()) return;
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
        try { text = Read(samples, live: true, out _); }
        catch (Exception) { _nextLiveTicks = start + 5000; return; }
        long took = Environment.TickCount64 - start;
        _nextLiveTicks = start + Math.Max(LiveEveryMs, took * 3 / 2); // slower PCs refresh less often

        bool current;
        lock (_lock) current = Mode == "push" ? _pushDown && -_pushId == id : _vad.InSpeech && _vad.PhraseId == id;
        if (current && _queue.Count == 0 && !string.IsNullOrWhiteSpace(text)) Partial?.Invoke(text.Trim());
    }

    /// <summary>
    /// After a pause mid-phrase: reads all of the phrase so far (the live guess may miss the last
    /// word) and reports it through <see cref="Settling"/>, while the final text still waits.
    /// </summary>
    private void SettlePass()
    {
        int want = _settleWanted;
        if (want < 0 || _stt is not { SupportsLive: true }) return; // engines that cannot read part of a phrase wait for the final text
        _settleWanted = -1;
        float[] samples;
        lock (_lock)
        {
            if (Mode is "off" or "push" || !_vad.InSpeech || _vad.PhraseId != want) return;
            samples = _vad.LiveSamples();
        }
        if (samples.Length < LiveMinSamples / 2 || samples.Length > LiveMaxSamples) return;
        string text;
        try { text = VoiceRouter.CollapseRepeats(Read(samples, live: true, out _)).Trim(); }
        catch (Exception) { return; }
        bool current;
        lock (_lock) current = _vad.InSpeech && _vad.PhraseId == want;
        if (!current || _queue.Count > 0 || text.Length == 0) return;
        if (_settings.LiveText) Partial?.Invoke(text);
        try { Settling?.Invoke(text); } catch (Exception) { }
    }

    /// <summary>
    /// The request a phrase so far would make, or null when it would not go to Claude as a request:
    /// while dictating, or in wake mode without the wake phrase or an open follow-up.
    /// </summary>
    public string? RequestSoFar(string partial)
    {
        if (string.IsNullOrWhiteSpace(partial) || Router.Dictating || Mode is "off" or "push") return null;
        partial = LocalPhrases.ToEnglish(partial, _stt?.Language ?? VoiceLanguages.Default, control: false, answer: false);
        if (Router.TryStripWake(partial, out var rest)) return rest.Length > 0 ? rest : null;
        return Mode == "wake" && !Router.FollowUpOpen ? null : partial.Trim();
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
