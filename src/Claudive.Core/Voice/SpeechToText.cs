using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using SherpaOnnx;

namespace Claudive.Core.Voice;

/// <summary>Turns a clip of 16 kHz mono audio into text, on this PC.</summary>
public interface ISpeechToText : IDisposable
{
    string Name { get; }
    /// <summary>True when a pass is quick enough to re-read a phrase while it is still being spoken.</summary>
    bool SupportsLive { get; }
    string Transcribe(float[] samples);
    /// <summary>A quick pass over a phrase still being spoken.</summary>
    string TranscribeLive(float[] samples) => Transcribe(samples);
    /// <summary>The language of the last phrase, as a <see cref="VoiceLanguages"/> code.</summary>
    string Language => VoiceLanguages.Default;
}

public static class SpeechToTextFactory
{
    /// <summary>
    /// Picks the engine from settings. "auto" and "tinyasr" use TinyASR; without it, a sherpa-onnx
    /// model (Moonshine) when one is present, then the recognizer built into Windows.
    /// </summary>
    public static ISpeechToText? Create(AppSettings settings, out string note)
    {
        string engine = settings.SttEngine;
        string problem = "";
        if (engine is "auto" or "tinyasr")
        {
            var tiny = TinyAsrModels.Find(settings.SpeechModelDir) ?? TinyAsrModels.Find(AppPaths.ModelsDir) ?? TinyAsrModels.FindNearApp();
            if (tiny == null) problem = "The TinyASR models were not found. ";
            else
            {
                try
                {
                    var stt = new TinyAsrStt(tiny, settings.SpeechLanguage, settings.DetectLanguage);
                    note = $"Speech engine: {stt.Name}";
                    if (!settings.DetectLanguage && stt.Language != settings.SpeechLanguage)
                        note += $". The model for {VoiceLanguages.Find(settings.SpeechLanguage)?.Name ?? settings.SpeechLanguage} was not found.";
                    return stt;
                }
                catch (Exception ex) { problem = "TinyASR could not be loaded: " + ex.Message + ". "; }
            }
        }
        if (engine is "auto" or "tinyasr" or "sherpa")
        {
            var model = SherpaModel.Find(settings.SpeechModelDir) ?? SherpaModel.Find(AppPaths.ModelsDir) ?? SherpaModel.FindNearApp();
            if (model != null)
            {
                try
                {
                    var stt = new SherpaStt(model);
                    note = $"{problem}Speech engine: {stt.Name}";
                    return stt;
                }
                catch (Exception ex)
                {
                    if (engine == "sherpa") { note = "The speech model could not be loaded: " + ex.Message; return null; }
                }
            }
            else if (engine == "sherpa")
            {
                note = $"No speech model was found in {AppPaths.ModelsDir}.";
                return null;
            }
        }

        try
        {
            var stt = new WindowsStt(settings.WakePhrases);
            note = problem + (engine is "auto" or "tinyasr"
                ? "Speech engine: Windows built-in (basic). A local model in the models folder gives better results."
                : "Speech engine: Windows built-in");
            return stt;
        }
        catch (Exception ex)
        {
            note = "No speech engine is available: " + ex.Message;
            return null;
        }
    }
}

/// <summary>A sherpa-onnx model folder and the kind of model in it, worked out from the file names.</summary>
public sealed record SherpaModel(string Kind, string Dir, string Tokens, string? Encoder, string? Decoder, string? Joiner, string? Preprocessor, string? UncachedDecoder, string? CachedDecoder, string? Model)
{
    /// <summary>Looks in a folder and its direct subfolders for a model it knows how to load.</summary>
    public static SherpaModel? Find(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
        foreach (var dir in new[] { root }.Concat(Directory.GetDirectories(root).OrderBy(d => d)))
        {
            var m = Inspect(dir);
            if (m != null) return m;
        }
        return null;
    }

    /// <summary>
    /// Looks for a "models" folder beside the program, then in the folders above it (a few levels).
    /// This lets a copied app folder carry its own model.
    /// </summary>
    public static SherpaModel? FindNearApp()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int level = 0; level < 6 && dir != null; level++, dir = dir.Parent)
            {
                var m = Find(Path.Combine(dir.FullName, "models"));
                if (m != null) return m;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    public static SherpaModel? Inspect(string dir)
    {
        string[] onnx;
        try { onnx = Directory.GetFiles(dir, "*.onnx"); }
        catch { return null; }
        if (onnx.Length == 0) return null;

        // Quantized (int8) files are smaller and faster on a CPU, so they win when both exist.
        string? Pick(Func<string, bool> match) => onnx
            .Where(f => match(Path.GetFileName(f).ToLowerInvariant()))
            .OrderByDescending(f => f.Contains("int8", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();

        string? tokens = Directory.GetFiles(dir, "*tokens.txt").FirstOrDefault();
        if (tokens == null) return null;

        string? pre = Pick(n => n.StartsWith("preprocess"));
        string? uncached = Pick(n => n.StartsWith("uncached_decode"));
        string? cached = Pick(n => n.StartsWith("cached_decode"));
        string? enc = Pick(n => n.Contains("encode") && !n.Contains("decode"));
        if (pre != null && uncached != null && cached != null && enc != null)
            return new SherpaModel("moonshine", dir, tokens, enc, null, null, pre, uncached, cached, null);

        string? joiner = Pick(n => n.Contains("joiner"));
        string? encoder = Pick(n => n.Contains("encoder"));
        string? decoder = Pick(n => n.Contains("decoder"));
        if (encoder != null && decoder != null && joiner != null)
            return new SherpaModel("transducer", dir, tokens, encoder, decoder, joiner, null, null, null, null);
        if (encoder != null && decoder != null)
            return new SherpaModel("whisper", dir, tokens, encoder, decoder, null, null, null, null, null);

        string? single = Pick(n => n.StartsWith("model"));
        if (single != null)
            return new SherpaModel("sensevoice", dir, tokens, null, null, null, null, null, null, single);
        return null;
    }
}

/// <summary>Speech recognition with a local sherpa-onnx model (Whisper, Moonshine, Parakeet or SenseVoice).</summary>
public sealed class SherpaStt : ISpeechToText
{
    private readonly OfflineRecognizer _recognizer;
    private readonly object _lock = new();

    public string Name { get; }
    public bool SupportsLive => true;

    public SherpaStt(SherpaModel m)
    {
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Tokens = m.Tokens;
        // Two threads measured fastest for these short clips on a 4-core, 8-thread CPU: 1,700 ms in total
        // for 7 clips against 1,950 ms with 4 threads and 3,950 ms with 8. Threads beyond two spend
        // more time on setup and syncing than they save on such short sound.
        config.ModelConfig.NumThreads = Math.Min(2, Environment.ProcessorCount);
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";

        switch (m.Kind)
        {
            case "moonshine":
                config.ModelConfig.Moonshine.Preprocessor = m.Preprocessor!;
                config.ModelConfig.Moonshine.Encoder = m.Encoder!;
                config.ModelConfig.Moonshine.UncachedDecoder = m.UncachedDecoder!;
                config.ModelConfig.Moonshine.CachedDecoder = m.CachedDecoder!;
                break;
            case "whisper":
                config.ModelConfig.Whisper.Encoder = m.Encoder!;
                config.ModelConfig.Whisper.Decoder = m.Decoder!;
                config.ModelConfig.Whisper.Language = "en";
                config.ModelConfig.Whisper.Task = "transcribe";
                config.ModelConfig.Whisper.TailPaddings = -1;
                break;
            case "transducer":
                config.ModelConfig.Transducer.Encoder = m.Encoder!;
                config.ModelConfig.Transducer.Decoder = m.Decoder!;
                config.ModelConfig.Transducer.Joiner = m.Joiner!;
                // Parakeet models are NeMo transducers and need this hint; plain zipformers do not.
                if (Path.GetFileName(m.Dir).Contains("nemo", StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileName(m.Dir).Contains("parakeet", StringComparison.OrdinalIgnoreCase))
                    config.ModelConfig.ModelType = "nemo_transducer";
                break;
            case "sensevoice":
                config.ModelConfig.SenseVoice.Model = m.Model!;
                config.ModelConfig.SenseVoice.Language = "auto";
                config.ModelConfig.SenseVoice.UseInverseTextNormalization = 1;
                break;
            default:
                throw new NotSupportedException("Unknown model kind: " + m.Kind);
        }

        _recognizer = new OfflineRecognizer(config);
        Name = $"local {m.Kind} model ({Path.GetFileName(m.Dir)})";
        // The first pass is slow (several seconds). It is spent here on silence, not on the user's first words.
        try { Transcribe(new float[8000]); } catch (Exception) { }
    }

    public string Transcribe(float[] samples)
    {
        lock (_lock)
        {
            using var stream = _recognizer.CreateStream();
            stream.AcceptWaveform(16000, samples);
            _recognizer.Decode(stream);
            return (stream.Result.Text ?? "").Trim();
        }
    }

    public void Dispose() => _recognizer.Dispose();
}

/// <summary>The recognizer that ships with Windows. Needs no download; accuracy is modest.</summary>
public sealed class WindowsStt : ISpeechToText
{
    private readonly SpeechRecognitionEngine _engine;
    private readonly object _lock = new();

    public string Name => "Windows built-in";
    public bool SupportsLive => false;

    public WindowsStt(IEnumerable<string>? wakePhrases = null)
    {
        _engine = new SpeechRecognitionEngine();
        _engine.LoadGrammar(new DictationGrammar { Name = "dictation" });

        // Free dictation often misses short words such as "stop", and mishears the wake phrase.
        // These small grammars tell the engine which short phrases to expect.
        var culture = _engine.RecognizerInfo.Culture;
        try
        {
            var control = new GrammarBuilder(new Choices(VoiceRouter.ControlPhrases.ToArray())) { Culture = culture };
            _engine.LoadGrammar(new Grammar(control) { Name = "control", Priority = 100 });

            var wake = (wakePhrases ?? []).Select(VoiceRouter.Normalize).Where(p => p.Length > 0).Distinct().ToArray();
            if (wake.Length > 0)
            {
                var alone = new GrammarBuilder(new Choices(wake)) { Culture = culture };
                _engine.LoadGrammar(new Grammar(alone) { Name = "wake", Priority = 100 });

                var thenRequest = new GrammarBuilder { Culture = culture };
                thenRequest.Append(new Choices(wake));
                thenRequest.AppendDictation();
                _engine.LoadGrammar(new Grammar(thenRequest) { Name = "wake and request", Priority = 90 });
            }
        }
        catch (Exception)
        {
            // A phrase the installed language cannot pronounce. Dictation alone still works.
        }
        _engine.InitialSilenceTimeout = TimeSpan.FromSeconds(2);
        _engine.BabbleTimeout = TimeSpan.FromSeconds(0);
        _engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(400);
    }

    public string Transcribe(float[] samples)
    {
        lock (_lock)
        {
            var pcm = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                short s = (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue);
                pcm[i * 2] = (byte)s;
                pcm[i * 2 + 1] = (byte)(s >> 8);
            }
            using var ms = new MemoryStream(pcm);
            _engine.SetInputToAudioStream(ms, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));

            var parts = new List<string>();
            for (int i = 0; i < 20; i++)
            {
                RecognitionResult? result;
                try { result = _engine.Recognize(TimeSpan.FromSeconds(4)); }
                catch (InvalidOperationException) { break; }
                if (result == null) break;
                if (result.Confidence >= 0.25f && !string.IsNullOrWhiteSpace(result.Text)) parts.Add(result.Text);
            }
            _engine.SetInputToNull();
            return string.Join(' ', parts).Trim();
        }
    }

    public void Dispose() => _engine.Dispose();
}
