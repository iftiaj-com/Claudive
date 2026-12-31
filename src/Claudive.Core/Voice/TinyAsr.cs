using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Claudive.Core.Voice;

/// <summary>The folder of TinyASR model packs (*.tzf.gz), with its voice detector and language detector.</summary>
public sealed record TinyAsrModels(string Dir)
{
    public const string FolderName = "tinyasr";
    public string VadFile => Path.Combine(Dir, "silero_vad.onnx.gz");
    public string LanguageFile => Path.Combine(Dir, "tinylid.bin.gz");
    public string PackFile(string pack) => Path.Combine(Dir, pack + ".tzf.gz");

    /// <summary>The languages whose pack is in the folder.</summary>
    public IReadOnlyList<VoiceLanguage> Languages => [.. VoiceLanguages.All.Where(l => File.Exists(PackFile(l.Pack)))];

    /// <summary>Looks in a folder and in its "tinyasr" subfolder.</summary>
    public static TinyAsrModels? Find(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        foreach (var dir in new[] { Path.Combine(root, FolderName), root })
        {
            var m = new TinyAsrModels(dir);
            if (File.Exists(m.VadFile) && m.Languages.Count > 0) return m;
        }
        return null;
    }

    /// <summary>Looks for a "models" folder beside the program, then in the folders above it (a few levels).</summary>
    public static TinyAsrModels? FindNearApp()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int level = 0; level < 6 && dir != null; level++, dir = dir.Parent)
                if (Find(Path.Combine(dir.FullName, "models")) is { } m) return m;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }
}

/// <summary>
/// Speech recognition with TinyASR (https://github.com/dkaraush/tinyasr, Apache 2.0). It hears one
/// language at a time: the one chosen in Settings, or, when detection is on, the one found in each
/// finished phrase. Models are loaded when first needed, and at most <see cref="MaxLoaded"/> stay in memory.
/// </summary>
public sealed class TinyAsrStt : ISpeechToText
{
    private const int Threads = 2, MaxLoaded = 2, SampleRate = 16000;
    /// <summary>A phrase shorter than this holds too little sound to tell its language.</summary>
    internal const double MinDetectSeconds = 1.6;
    /// <summary>How sure detection must be to leave the current language. Short phrases are guessed wrong more often.</summary>
    internal static float SwitchAt(double seconds) => seconds >= 2.5 ? 0.5f : 0.7f;

    /// <summary>
    /// Quiet put before and after a short phrase, in seconds, for each further try. The model now and
    /// then returns nothing for one or two words ("Deny."), depending on where they fall in the clip.
    /// English is in two packs that miss different phrases, so the second one is asked last.
    /// </summary>
    private static readonly (double Before, double After)[] Retries = [(0.5, 0.5), (0.25, 0.8)];
    private const string SecondEnglishPack = "en-ru-uk";
    private const double RetryBelowSeconds = 6;

    private readonly TinyAsrModels _models;
    private readonly byte[] _vad;
    private readonly List<(string Pack, IntPtr Handle)> _loaded = []; // most recently used last
    private readonly object _lock = new();
    private readonly string _candidates;
    private readonly HashSet<string> _codes;
    private IntPtr _lid;
    private bool _disposed;

    public string Name { get; }
    public bool SupportsLive => true;
    public string Language { get; private set; }

    public TinyAsrStt(TinyAsrModels models, string language, bool autoDetect)
    {
        _models = models;
        var have = models.Languages;
        var start = have.FirstOrDefault(l => l.Code == language) ?? have.FirstOrDefault(l => l.Code == VoiceLanguages.Default) ?? have[0];
        Language = start.Code;
        _codes = [.. have.Select(l => l.Code)];
        _candidates = string.Join(',', have.Select(l => l.Code));
        _vad = Unzip(models.VadFile);
        try
        {
            Pack(start);
            if (autoDetect && File.Exists(models.LanguageFile))
            {
                var bytes = Unzip(models.LanguageFile);
                _lid = Native.tinylid_load(bytes, (nuint)bytes.Length);
                if (_lid == IntPtr.Zero || Native.tinylid_set_vad(_lid, _vad, (nuint)_vad.Length) != 0)
                    throw new InvalidDataException("the language detector could not be loaded");
                Native.tinylid_set_threads(_lid, Threads);
            }
            // The first pass is slower. It is spent here on silence, not on the user's first words.
            Run(new float[SampleRate / 2], beam: 0);
        }
        catch { Dispose(); throw; }
        Name = "TinyASR, " + (_lid != IntPtr.Zero ? "language found by itself" : start.Name);
    }

    public string Transcribe(float[] samples)
    {
        lock (_lock)
        {
            if (_disposed) return "";
            Detect(samples);
            string text = Run(samples, beam: 0); // 0: the library's own choice, the most accurate
            if (samples.Length < RetryBelowSeconds * SampleRate)
                foreach (var pack in SecondPack() is { } second ? new[] { null, second } : [null])
                    foreach (var (before, after) in Retries)
                    {
                        if (text.Length > 0) return text;
                        text = Run(Pad(samples, before, after), beam: 0, pack);
                    }
            return text;
        }
    }

    /// <summary>A quick guess at a phrase still being spoken, in the language heard last.</summary>
    public string TranscribeLive(float[] samples)
    {
        lock (_lock) return _disposed ? "" : Run(samples, beam: 1);
    }

    private void Detect(float[] samples)
    {
        if (_lid == IntPtr.Zero || samples.Length < MinDetectSeconds * SampleRate) return;
        var code = new byte[32];
        if (Native.tinylid_detect(_lid, samples, (nuint)samples.Length, _candidates, code, (nuint)code.Length, out float p) != 1) return;
        string found = Encoding.UTF8.GetString(code, 0, Math.Max(0, Array.IndexOf(code, (byte)0)));
        if (p >= SwitchAt(samples.Length / (double)SampleRate) && _codes.Contains(found)) Language = found;
    }

    private string? SecondPack() =>
        Language == "en" && File.Exists(_models.PackFile(SecondEnglishPack)) ? SecondEnglishPack : null;

    internal static float[] Pad(float[] samples, double before, double after)
    {
        int start = (int)(before * SampleRate);
        var padded = new float[start + samples.Length + (int)(after * SampleRate)];
        samples.CopyTo(padded, start);
        return padded;
    }

    private string Run(float[] samples, uint beam, string? pack = null)
    {
        if (samples.Length == 0) return "";
        var models = Pack(VoiceLanguages.Find(Language)! is var l && pack != null ? l with { Pack = pack } : l);
        var err = new byte[512];
        IntPtr file = Native.tinyasr_file_new(models, Language, beam, err, (nuint)err.Length);
        if (file == IntPtr.Zero) throw new InvalidOperationException(Text(err));
        try
        {
            var sb = new StringBuilder();
            Native.tinyasr_file_push(file, samples, (nuint)samples.Length);
            Drain(file, sb);
            Native.tinyasr_file_finish(file);
            Drain(file, sb);
            string text = sb.ToString().Trim();
            return Language == "en" ? RepairEnglish(text) : text;
        }
        finally { Native.tinyasr_file_free(file); }
    }

    /// <summary>Two steady slips of the English model: "nodepad" for Notepad, and "OpenNotepad." as one word.</summary>
    internal static string RepairEnglish(string text)
    {
        text = Regex.Replace(text, @"node ?pad\b", "Notepad", RegexOptions.IgnoreCase);
        return Regex.Replace(text, "^(Open|Close)(?=[A-Z][a-z])", "$1 ");
    }

    private static void Drain(IntPtr file, StringBuilder sb)
    {
        for (IntPtr p; (p = Native.tinyasr_file_next(file)) != IntPtr.Zero;) AppendWords(Marshal.PtrToStringUTF8(p) ?? "[]", sb);
    }

    /// <summary>Adds the words of one JSON piece. "join" marks a word written without a space before it (Cantonese).</summary>
    internal static void AppendWords(string json, StringBuilder sb)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var w in doc.RootElement.EnumerateArray())
        {
            bool join = w.TryGetProperty("join", out var j) && j.ValueKind == JsonValueKind.True;
            if (sb.Length > 0 && !join) sb.Append(' ');
            sb.Append(w.GetProperty("text").GetString());
        }
    }

    /// <summary>The loaded model pack for a language, loading it (and letting the oldest go) when needed.</summary>
    private IntPtr Pack(VoiceLanguage language)
    {
        int i = _loaded.FindIndex(p => p.Pack == language.Pack);
        if (i >= 0)
        {
            var hit = _loaded[i];
            _loaded.RemoveAt(i);
            _loaded.Add(hit);
            return hit.Handle;
        }
        var bytes = Unzip(_models.PackFile(language.Pack));
        var err = new byte[512];
        IntPtr h = Native.tinyasr_load(bytes, (nuint)bytes.Length, _vad, (nuint)_vad.Length, err, (nuint)err.Length);
        if (h == IntPtr.Zero) throw new InvalidDataException($"{language.Name}: {Text(err)}");
        Native.tinyasr_set_threads(h, (uint)Math.Min(Threads, Environment.ProcessorCount));
        while (_loaded.Count >= MaxLoaded)
        {
            Native.tinyasr_free(_loaded[0].Handle);
            _loaded.RemoveAt(0);
        }
        _loaded.Add((language.Pack, h));
        return h;
    }

    private static byte[] Unzip(string path)
    {
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }

    private static string Text(byte[] z) => Encoding.UTF8.GetString(z, 0, Math.Max(0, Array.IndexOf(z, (byte)0)));

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var (_, h) in _loaded) Native.tinyasr_free(h);
            _loaded.Clear();
            if (_lid != IntPtr.Zero) Native.tinylid_free(_lid);
            _lid = IntPtr.Zero;
        }
    }

    /// <summary>tinyasr.h and tinylid.h. The DLL is built by native\tinyasr\build.ps1.</summary>
    private static class Native
    {
        private const string Dll = "tinyasr";
        [DllImport(Dll)] public static extern IntPtr tinyasr_load(byte[] asr, nuint asrLen, byte[] vad, nuint vadLen, byte[] err, nuint errLen);
        [DllImport(Dll)] public static extern void tinyasr_free(IntPtr m);
        [DllImport(Dll)] public static extern void tinyasr_set_threads(IntPtr m, uint threads);
        [DllImport(Dll)] public static extern IntPtr tinyasr_file_new(IntPtr m, [MarshalAs(UnmanagedType.LPUTF8Str)] string lang, uint beam, byte[] err, nuint errLen);
        [DllImport(Dll)] public static extern void tinyasr_file_push(IntPtr f, float[] pcm, nuint n);
        [DllImport(Dll)] public static extern void tinyasr_file_finish(IntPtr f);
        [DllImport(Dll)] public static extern IntPtr tinyasr_file_next(IntPtr f);
        [DllImport(Dll)] public static extern void tinyasr_file_free(IntPtr f);
        [DllImport(Dll)] public static extern IntPtr tinylid_load(byte[] model, nuint len);
        [DllImport(Dll)] public static extern void tinylid_free(IntPtr m);
        [DllImport(Dll)] public static extern int tinylid_set_vad(IntPtr m, byte[] vad, nuint len);
        [DllImport(Dll)] public static extern void tinylid_set_threads(IntPtr m, uint threads);
        [DllImport(Dll)] public static extern int tinylid_detect(IntPtr m, float[] audio, nuint n, [MarshalAs(UnmanagedType.LPUTF8Str)] string candidates, byte[] lang, nuint langLen, out float p);
    }
}
