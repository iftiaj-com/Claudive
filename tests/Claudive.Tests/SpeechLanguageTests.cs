using System.Text;
using Claudive.Core;
using Claudive.Core.Voice;

namespace Claudive.Tests;

public class SpeechLanguageTests
{
    private static AppSettings LoadText(string json)
    {
        string file = Path.Combine(Path.GetTempPath(), "claudive-lang-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, json);
        try { return AppSettings.Load(file); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void TinyAsrInEnglishIsTheDefault()
    {
        var s = new AppSettings();
        Assert.Equal(("tinyasr", "en", false), (s.SttEngine, s.SpeechLanguage, s.DetectLanguage));
    }

    [Theory]
    [InlineData("{\"sttEngine\":\"auto\"}", "tinyasr", "en")]            // saved by an older version
    [InlineData("{\"sttEngine\":\"sherpa\"}", "tinyasr", "en")]          // Moonshine, no longer included
    [InlineData("{\"sttEngine\":\"windows\"}", "windows", "en")]         // a choice is kept
    [InlineData("{\"speechLanguage\":\"YUE\"}", "tinyasr", "yue")]
    [InlineData("{\"speechLanguage\":\"klingon\"}", "tinyasr", "en")]
    public void SavedSpeechSettingsAreCleaned(string json, string engine, string language)
    {
        var s = LoadText(json);
        Assert.Equal((engine, language), (s.SttEngine, s.SpeechLanguage));
    }

    [Fact]
    public void AllThirteenLanguagesAreOffered() =>
        Assert.Equal(["Bengali", "Burmese", "Cantonese", "English", "French", "Hindi", "Indonesian", "Italian", "Malay", "Portuguese", "Russian", "Tamil", "Urdu"],
            VoiceLanguages.All.Select(l => l.Name).Order());

    [Fact]
    public void WordsAreJoinedTheWayTheLanguageWritesThem()
    {
        var sb = new StringBuilder();
        TinyAsrStt.AppendWords("[{\"text\":\"open\",\"start\":0,\"end\":1},{\"text\":\"it\",\"start\":1,\"end\":2}]", sb);
        Assert.Equal("open it", sb.ToString());
        sb.Clear();
        TinyAsrStt.AppendWords("[{\"text\":\"你\"},{\"text\":\"好\",\"join\":true}]", sb);
        Assert.Equal("你好", sb.ToString());
    }

    [Theory]
    [InlineData("हिन्दी में लिखो", "हिन्दी में लिखो")]   // vowel signs stay in the word
    [InlineData("থামো!", "থামো")]
    [InlineData("Hey, Claude!", "hey claude")]
    public void NormalizeKeepsWordsWhole(string heard, string norm) =>
        Assert.Equal(norm.Normalize(NormalizationForm.FormC), VoiceRouter.Normalize(heard));

    [Theory]
    [InlineData("fr", "Arrête.", "stop")]
    [InlineData("ru", "Стоп!", "stop")]
    [InlineData("hi", "रुको", "stop")]
    [InlineData("bn", "থামো", "stop")]
    [InlineData("yue", "停", "stop")]
    [InlineData("pt", "continua", "continue")]
    [InlineData("en", "arrête", "arrête")]
    public void StopAndGoOnWorkWhileClaudeWorks(string lang, string heard, string meant) =>
        Assert.Equal(meant, LocalPhrases.ToEnglish(heard, lang, control: true, answer: false));

    [Theory]
    [InlineData("fr", "Oui.", Intent.Yes)]
    [InlineData("it", "Sì!", Intent.Yes)]
    [InlineData("ru", "нет", Intent.No)]
    [InlineData("ta", "இல்லை", Intent.No)]
    [InlineData("ur", "جی ہاں", Intent.Yes)]
    public void AnswersCountOnlyWhenAQuestionWaits(string lang, string heard, Intent intent)
    {
        Assert.Equal(intent, ConfirmIntent.Classify(LocalPhrases.ToEnglish(heard, lang, control: false, answer: true)));
        Assert.Equal(heard, LocalPhrases.ToEnglish(heard, lang, control: true, answer: false)); // dictated or said in passing: left as heard
    }

    [Theory]
    [InlineData("fr", "Oui, mais pas celui-là")]
    [InlineData("ru", "да, но не сейчас")]
    public void AYesWithAConditionIsNeverAYes(string lang, string heard) =>
        Assert.NotEqual(Intent.Yes, ConfirmIntent.Classify(LocalPhrases.ToEnglish(heard, lang, control: true, answer: true)));

    [Theory]
    [InlineData("hi", "हे क्लॉड, कैलकुलेटर खोलो", "कैलकुलेटर खोलो")]
    [InlineData("ru", "Эй, Клод, открой калькулятор", "открой калькулятор")]
    [InlineData("yue", "嘿，克勞德，打開計算機", "打開計算機")]
    [InlineData("fr", "Hey Claude, ouvre la calculatrice", "ouvre la calculatrice")]
    public void TheWakePhraseIsHeardInEachScript(string lang, string heard, string request)
    {
        var a = new VoiceRouter(["hey claude"], 120).Route(LocalPhrases.ToEnglish(heard, lang, false, false), "wake", false, false);
        Assert.Equal((VoiceActionKind.Command, request), (a.Kind, a.Text));
    }

    [Theory]
    [InlineData("打開計算機", VoiceActionKind.Command)]   // one run of letters, but several words
    [InlineData("好", VoiceActionKind.None)]
    [InlineData("chair", VoiceActionKind.None)]
    public void SentencesWithoutSpacesAreNotTakenForNoise(string heard, VoiceActionKind kind) =>
        Assert.Equal(kind, new VoiceRouter(["hey claude"], 120).Route(heard, "continuous", false, false).Kind);

    [Fact]
    public void QuietIsPutAroundAShortPhraseWithoutChangingIt()
    {
        var p = TinyAsrStt.Pad([0.1f, 0.2f], before: 0.5, after: 0.25);
        Assert.Equal(8000 + 2 + 4000, p.Length);
        Assert.Equal([0f, 0.1f, 0.2f, 0f], p[7999..8003]);
    }

    [Fact]
    public void DetectionMustBeSurerForAShortPhrase() =>
        Assert.True(TinyAsrStt.SwitchAt(1.6) > TinyAsrStt.SwitchAt(5));

    /// <summary>Runs where the models are on this PC (they are not in git). Each pack loads, and silence gives no words.</summary>
    [Fact]
    public void EveryLanguageLoadsWhenItsModelIsHere()
    {
        if (TinyAsrModels.FindNearApp() is not { } models) return;
        foreach (var l in models.Languages)
        {
            using var stt = new TinyAsrStt(models, l.Code, autoDetect: false);
            Assert.Equal(l.Code, stt.Language);
            Assert.Equal("", stt.TranscribeLive(new float[16000]));
        }
    }

    [Theory]
    [InlineData("OpenNodepad.", "Open Notepad.")]
    [InlineData("Close node Pad.", "Close Notepad.")]
    [InlineData("Open the node panel.", "Open the node panel.")]
    [InlineData("OpenAI has a new page.", "OpenAI has a new page.")]
    public void SteadySlipsInEnglishAreRepaired(string heard, string text) =>
        Assert.Equal(text, TinyAsrStt.RepairEnglish(heard));
}
