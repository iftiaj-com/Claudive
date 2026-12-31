using System.Text;

namespace Claudive.Core.Voice;

/// <summary>A language Claudive can listen in. Code is TinyASR's own; Pack is the model file that holds it.</summary>
public sealed record VoiceLanguage(string Code, string Name, string Pack);

public static class VoiceLanguages
{
    public const string Default = "en";

    public static IReadOnlyList<VoiceLanguage> All { get; } =
    [
        new("en", "English", "en-es-it-pt"),
        new("bn", "Bengali", "bn"),
        new("ms", "Malay", "id-ms"),
        new("my", "Burmese", "my"),
        new("hi", "Hindi", "hi-mr-ur"),
        new("ta", "Tamil", "ta-te-kn-ml"),
        new("yue", "Cantonese", "yue"),
        new("id", "Indonesian", "id-ms"),
        new("ur", "Urdu", "hi-mr-ur"),
        new("fr", "French", "fr-de"),
        new("it", "Italian", "en-es-it-pt"),
        new("pt", "Portuguese", "en-es-it-pt"),
        new("ru", "Russian", "en-ru-uk"),
    ];

    public static VoiceLanguage? Find(string? code) =>
        All.FirstOrDefault(l => l.Code.Equals(code?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The few words that must work at once in every language: "Hey Claude", stop, go on, yes and no.
/// They are turned into their English form, so the router and the yes/no reader stay the single
/// place that decides what they do. Only a whole sentence that is exactly one of these counts: a
/// wrong yes could send or delete something.
/// </summary>
public static class LocalPhrases
{
    private sealed record Words(string[] Stop, string[] Resume, string[] Yes, string[] No);

    // "Claude" as each script writes it.
    private static readonly HashSet<string> ClaudeNames = Set(
        "क्लॉड", "क्लाउड", "क्लोड", "क्लौड", "क्लाड", "کلاڈ", "کلاؤڈ", "کلوڈ", "کلاوڈ", "ক্লড", "ক্লাউড", "ক্লোড", "ক্লদ",
        "கிளாட்", "க்ளாட்", "கிளவுட்", "க்ளவுட்", "கிளாடு", "கிளாட", "клод", "клауд", "клоуд", "клот",
        "ကလော့ဒ်", "ကလောဒ်", "ကလောက်ဒ်", "ကလော့");

    // Written without spaces, so the name is looked for at the start of the sentence.
    private static readonly string[] JoinedWakes =
        ["嘿克勞德", "喂克勞德", "hey克勞德", "克勞德", "ဟေးကလော့ဒ်", "ဟေးကလောဒ်", "ဟေ့ကလော့ဒ်", "ဟေးကလော့"];

    private static readonly Dictionary<string, Words> Table = new()
    {
        ["fr"] = new(["arrête", "arrêtez", "arrêter", "stop", "annule", "annulez", "annuler", "attends", "attendez", "ça suffit"],
            ["continue", "continuez", "continuer", "reprends", "vas y"], ["oui", "d'accord", "vas y", "allez y", "je confirme", "oui vas y"], ["non", "non merci", "surtout pas"]),
        ["it"] = new(["ferma", "fermati", "fermo", "stop", "basta", "annulla", "aspetta"],
            ["continua", "vai avanti", "riprendi"], ["sì", "si", "va bene", "conferma", "certo", "d'accordo"], ["no", "no grazie"]),
        ["pt"] = new(["para", "pare", "parar", "cancela", "cancelar", "espera", "espere", "chega", "stop"],
            ["continua", "continue", "continuar", "pode continuar"], ["sim", "confirmo", "claro", "está bem", "pode ser"], ["não", "nao", "não obrigado", "não obrigada"]),
        ["ru"] = new(["стоп", "остановись", "остановитесь", "хватит", "отмена", "отмени", "подожди", "стой"],
            ["продолжай", "продолжайте", "продолжить", "продолжи"], ["да", "хорошо", "подтверждаю", "разрешаю", "конечно", "согласен", "согласна"], ["нет", "не надо", "нельзя"]),
        ["hi"] = new(["रुको", "रुक जाओ", "रुकिए", "रुकें", "बंद करो", "रद्द करो", "स्टॉप", "बस करो", "stop"],
            ["जारी रखो", "जारी रखें", "आगे बढ़ो"], ["हाँ", "हां", "जी हाँ", "जी हां", "ठीक है"], ["नहीं", "जी नहीं", "मत करो", "नहीं मत करो"]),
        ["ur"] = new(["رکو", "رک جاؤ", "رکیں", "بند کرو", "منسوخ کرو", "سٹاپ", "اسٹاپ", "بس کرو", "stop"],
            ["جاری رکھو", "جاری رکھیں", "آگے بڑھو"], ["ہاں", "جی ہاں", "ٹھیک ہے"], ["نہیں", "جی نہیں", "مت کرو"]),
        ["bn"] = new(["থামো", "থামুন", "থাম", "বন্ধ করো", "বাতিল", "বাতিল করো", "স্টপ", "stop"],
            ["চালিয়ে যাও", "চালিয়ে যান"], ["হ্যাঁ", "হ্যা", "হাঁ", "জি হ্যাঁ", "ঠিক আছে"], ["না", "না না", "করো না"]),
        ["ta"] = new(["நிறுத்து", "நிறுத்துங்கள்", "நில்", "ரத்து செய்", "ஸ்டாப்", "stop"],
            ["தொடரு", "தொடர்", "தொடரவும்", "தொடருங்கள்"], ["ஆம்", "ஆமா", "ஆமாம்", "சரி"], ["இல்லை", "வேண்டாம்"]),
        ["ms"] = new(["berhenti", "henti", "hentikan", "batal", "batalkan", "tunggu", "stop"],
            ["teruskan", "sambung"], ["ya", "boleh", "setuju"], ["tidak", "tak", "jangan", "tak nak"]),
        ["id"] = new(["berhenti", "hentikan", "batal", "batalkan", "tunggu", "stop"],
            ["lanjutkan", "lanjut", "teruskan"], ["ya", "iya", "boleh", "setuju"], ["tidak", "nggak", "enggak", "jangan"]),
        ["my"] = new(["ရပ်", "ရပ်ပါ", "ရပ်တော့", "ရပ်လိုက်", "stop"],
            ["ဆက်လုပ်", "ဆက်လုပ်ပါ"], ["ဟုတ်ကဲ့", "ဟုတ်တယ်"], ["မဟုတ်ဘူး", "မလုပ်နဲ့"]),
        ["yue"] = new(["停", "停低", "停止", "取消", "等陣", "等等", "stop"],
            ["繼續", "繼續做"], ["係", "係呀", "好", "好呀", "可以", "確定"], ["唔好", "唔係", "唔得", "唔可以", "唔要"]),
    };

    private static readonly Dictionary<string, Dictionary<string, (string English, bool Answer)>> Lookup = Build();

    private static Dictionary<string, Dictionary<string, (string, bool)>> Build()
    {
        var all = new Dictionary<string, Dictionary<string, (string, bool)>>();
        foreach (var (code, w) in Table)
        {
            var d = all[code] = [];
            foreach (var p in w.Resume) d["c:" + VoiceRouter.Normalize(p)] = ("continue", false);
            foreach (var p in w.Stop) d["c:" + VoiceRouter.Normalize(p)] = ("stop", false);
            foreach (var p in w.Yes) d["a:" + VoiceRouter.Normalize(p)] = ("yes", true);
            foreach (var p in w.No) d["a:" + VoiceRouter.Normalize(p)] = ("no", true);
        }
        return all;
    }

    private static HashSet<string> Set(params string[] words) => words.Select(VoiceRouter.Normalize).ToHashSet();

    /// <summary>The sentence with a wake phrase, stop, go on, yes or no in English. Anything else comes back as heard.</summary>
    /// <param name="language">The language it was heard in.</param>
    /// <param name="control">Claude is working, paused or talking, or dictation is on: "stop" and "go on" mean something.</param>
    /// <param name="answer">A yes-or-no question is waiting.</param>
    public static string ToEnglish(string heard, string language, bool control, bool answer)
    {
        if (language == "en" || !Lookup.TryGetValue(language, out var words)) return heard;
        bool wake = TryStripWake(heard, out string rest);
        string norm = VoiceRouter.Normalize(rest);
        if (answer && words.TryGetValue("a:" + norm, out var a)) rest = a.English;
        else if ((control || answer) && words.TryGetValue("c:" + norm, out var c)) rest = c.English;
        return wake ? ("Hey Claude, " + rest).TrimEnd(' ', ',') : rest;
    }

    private static bool TryStripWake(string heard, out string rest)
    {
        rest = heard;
        var parts = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < Math.Min(2, parts.Length); i++)
        {
            string w = VoiceRouter.Normalize(parts[i]);
            if (ClaudeNames.Contains(w))
            {
                rest = string.Join(' ', parts.Skip(i + 1)).TrimStart(' ', ',', '.', '،', '、', '，', '!', '।', '။', '၊');
                return true;
            }
            if (w.Length > 5) break; // only a short greeting may stand before the name
        }
        string joined = heard.TrimStart().Normalize(NormalizationForm.FormC);
        // Punctuation between the greeting and the name is skipped: "嘿，克勞德，".
        foreach (var name in JoinedWakes)
        {
            int at = 0, n = 0;
            while (at < joined.Length && n < name.Length)
            {
                if (char.ToLowerInvariant(joined[at]) == name[n]) { at++; n++; }
                else if (char.IsPunctuation(joined[at]) || joined[at] == ' ') at++;
                else break;
            }
            if (n < name.Length) continue;
            rest = joined[at..].TrimStart(' ', ',', '.', '，', '、', '。', '！', '၊', '။');
            return true;
        }
        return false;
    }
}
