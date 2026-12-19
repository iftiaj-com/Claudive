namespace Claudive.Core.Voice;

/// <summary>
/// Finds where speech starts and ends in the microphone signal, by loudness against the
/// room's own noise level. It runs on this PC and costs nothing: silence never reaches Claude.
/// Feed it 16 kHz mono frames of any length.
///
/// The noise level is learned in two ways. Between sentences it follows the quiet frames.
/// At all times it is at least the quietest tenth of the last three seconds, times 1.5: sound
/// that stays at one level is noise, however loud. Without that second rule a room louder than
/// a fixed threshold (a fan, a boosted laptop microphone) would count as one endless sentence.
/// </summary>
public sealed class EnergyVad
{
    public const int SampleRate = 16000;
    private const int FrameSize = 480; // 30 ms

    /// <summary>Silence this long ends a sentence.</summary>
    public int EndSilenceMs { get; set; } = 750;
    /// <summary>Sound shorter than this is dropped as a click or a cough.</summary>
    public int MinSpeechMs { get; set; } = 180; // one short word ("yes", "deny") in a noisy room stands out for about 200 ms
    public int MaxSpeechMs { get; set; } = 25000;
    /// <summary>Audio kept from before speech was noticed, so first syllables are not cut.</summary>
    public int PreRollMs { get; set; } = 300;
    /// <summary>The quietest level that can count as speech.</summary>
    public float MinLevel { get; set; } = 0.008f;

    public bool InSpeech { get; private set; }
    /// <summary>Goes up by one each time speech starts, so a caller can tell phrases apart.</summary>
    public int PhraseId { get; private set; }
    /// <summary>How long the phrase in progress has been quiet at its end.</summary>
    public int TrailingSilenceMs => InSpeech ? _silenceFrames * 30 : 0;

    /// <summary>A copy of the phrase in progress, from its first sound to now. Empty between phrases.</summary>
    public float[] LiveSamples() => InSpeech ? _segment.ToArray() : [];
    public float NoiseFloor { get; private set; } = 0.003f;
    /// <summary>Speech starts when sound is this many times louder than the room noise.</summary>
    public float StartRatio { get; set; } = 2.6f;
    /// <summary>Inside a sentence, sound under this many times the room noise counts as a pause.</summary>
    public float KeepRatio { get; set; } = 1.8f;

    private const int RecentFrames = 100; // 3 s of frame levels
    private const int WarmUpFrames = 12;  // listen this long before the first sentence can start

    private readonly List<float> _pending = [];
    private readonly Queue<float[]> _preRoll = new();
    private readonly List<float> _segment = [];
    private readonly Queue<float> _recent = new();
    private readonly List<float> _segmentLevels = [];
    private readonly float[] _last3 = new float[3];
    private float _quietAverage = 0.003f;
    private long _frames;
    private int _speechFrames, _silenceFrames, _loudRun;

    /// <summary>Adds audio. Returns a finished speech segment when one has just ended, otherwise null.</summary>
    public float[]? Push(ReadOnlySpan<float> samples)
    {
        _pending.AddRange(samples);
        float[]? finished = null;
        int offset = 0;
        while (_pending.Count - offset >= FrameSize)
        {
            var frame = _pending.GetRange(offset, FrameSize).ToArray();
            offset += FrameSize;
            var done = PushFrame(frame);
            if (done != null) finished = finished == null ? done : [.. finished, .. done];
        }
        if (offset > 0) _pending.RemoveRange(0, offset);
        return finished;
    }

    private float[]? PushFrame(float[] frame)
    {
        float level = Rms(frame);
        _last3[_frames++ % 3] = level;
        bool warm = _recent.Count >= WarmUpFrames;
        // A microphone gives pure zeros for a moment when it opens. They say nothing about the room.
        if (level > 0.00002f || warm)
        {
            _recent.Enqueue(level);
            if (_recent.Count > RecentFrames) _recent.Dequeue();
        }

        bool loud = level > Math.Max(MinLevel, NoiseFloor * StartRatio);
        // While warming up, everything heard is taken as the room. After that, between sentences, the
        // average follows quiet sound quickly and loud sound slowly, so speech does not raise it much.
        if (!warm) { if (level > 0.00002f) _quietAverage = _recent.Count == 1 ? level : _quietAverage * 0.7f + level * 0.3f; }
        else if (!InSpeech) _quietAverage = loud ? _quietAverage * 0.999f + level * 0.001f : _quietAverage * 0.95f + level * 0.05f;
        NoiseFloor = warm ? Math.Max(_quietAverage, QuietestTenth() * 1.5f) : _quietAverage;
        loud = level > Math.Max(MinLevel, NoiseFloor * StartRatio);

        if (!InSpeech)
        {
            _preRoll.Enqueue(frame);
            while (_preRoll.Count * 30 > PreRollMs) _preRoll.Dequeue();

            _loudRun = loud && warm ? _loudRun + 1 : 0;
            if (_loudRun >= 3) // 90 ms of sound in a row
            {
                InSpeech = true;
                PhraseId++;
                _segment.Clear();
                _segmentLevels.Clear();
                foreach (var f in _preRoll) { _segment.AddRange(f); _segmentLevels.Add(Rms(f)); }
                _preRoll.Clear();
                _speechFrames = _loudRun;
                _silenceFrames = 0;
                _loudRun = 0;
            }
            return null;
        }

        _segment.AddRange(frame);
        _segmentLevels.Add(level);
        // The pause test uses the mean of three frames, so one noisy frame does not restart the count.
        float keep = Math.Max(MinLevel * 0.75f, NoiseFloor * KeepRatio);
        float smooth = (_last3[0] + _last3[1] + _last3[2]) / 3;
        if (smooth > keep)
        {
            _silenceFrames = 0;
            if (level > keep) _speechFrames++;
        }
        else _silenceFrames++;

        bool ended = _silenceFrames * 30 >= EndSilenceMs;
        bool tooLong = _segment.Count * 1000L / SampleRate >= MaxSpeechMs;
        if (!ended && !tooLong) return null;

        InSpeech = false;
        // Counted again with what is now known about the room: a "sentence" that was a new, steady
        // noise (a fan starting) has few frames that stand out from it, and is dropped.
        float standOut = Math.Max(MinLevel, NoiseFloor * StartRatio);
        int loudNow = _segmentLevels.Count(l => l > standOut);
        bool longEnough = Math.Min(_speechFrames, loudNow) * 30 >= MinSpeechMs;
        // Most of the closing pause is cut off. Speech models tend to repeat themselves over a long noisy tail.
        int keepTail = Math.Min(_silenceFrames, 8);
        int length = Math.Max(0, _segment.Count - (_silenceFrames - keepTail) * FrameSize);
        var result = longEnough ? _segment.GetRange(0, length).ToArray() : null;
        _segment.Clear();
        _segmentLevels.Clear();
        _speechFrames = _silenceFrames = 0;
        return result;
    }

    private float QuietestTenth()
    {
        var sorted = _recent.ToArray();
        Array.Sort(sorted);
        return sorted[sorted.Length / 10];
    }

    /// <summary>Drops the sentence in progress and what was learned about the room, and listens afresh.</summary>
    public void Reset()
    {
        InSpeech = false;
        _pending.Clear();
        _preRoll.Clear();
        _segment.Clear();
        _segmentLevels.Clear();
        _recent.Clear();
        _speechFrames = _silenceFrames = _loudRun = 0;
    }

    /// <summary>
    /// Cuts the quiet before the first sound and after the last one, keeping a short margin.
    /// A push-to-talk clip is often mostly silence around one short word, and speech models can
    /// return nothing at all for that.
    /// </summary>
    public static float[] TrimQuiet(float[] samples, int marginMs = 240)
    {
        int frames = samples.Length / FrameSize;
        if (frames < 4) return samples;
        var levels = new float[frames];
        for (int i = 0; i < frames; i++) levels[i] = Rms(samples.AsSpan(i * FrameSize, FrameSize));
        var sorted = (float[])levels.Clone();
        Array.Sort(sorted);
        float threshold = Math.Max(0.006f, sorted[frames / 10] * 2.6f);
        int first = Array.FindIndex(levels, l => l > threshold);
        int last = Array.FindLastIndex(levels, l => l > threshold);
        if (first < 0) return samples;
        int margin = marginMs / 30;
        int start = Math.Max(0, first - margin) * FrameSize;
        int end = Math.Min(samples.Length, (last + 1 + margin) * FrameSize);
        return samples[start..end];
    }

    public static float Rms(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (float s in samples) sum += s * s;
        return (float)Math.Sqrt(sum / samples.Length);
    }
}
