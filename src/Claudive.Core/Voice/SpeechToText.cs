using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;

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
    /// Picks the engine from settings. "tinyasr" uses TinyASR and, when it is missing or
    /// cannot be loaded, the recognizer built into Windows.
    /// </summary>
    public static ISpeechToText? Create(AppSettings settings, out string note)
    {
        string engine = settings.SttEngine;
        string problem = "";
        if (engine == "tinyasr")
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

        try
        {
            var stt = new WindowsStt(settings.WakePhrases);
            note = problem + (engine == "tinyasr"
                ? "Speech engine: Windows built-in (basic). TinyASR gives better results."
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
