using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Claudive.Core.Tools;
using Claudive.Core.Voice;

namespace Claudive.Tests;

public class VoiceRouterTests
{
    private static VoiceRouter Router(Func<DateTime>? clock = null) =>
        new(["hey claude", "ok claude", "okay claude", "hi claude"], 8, clock);

    [Theory]
    [InlineData("Hey Claude, open Notepad.", "open Notepad")]
    [InlineData("hey cloud open the calculator", "open the calculator")]   // a common mishearing
    [InlineData("Okay, Claude: what is on my screen?", "what is on my screen")]
    [InlineData("Claude, scroll down", "scroll down")]
    public void Wake_mode_takes_the_request_after_the_wake_word(string heard, string expected)
    {
        var a = Router().Route(heard, "wake", busy: false, confirmPending: false);
        Assert.Equal(VoiceActionKind.Command, a.Kind);
        Assert.Equal(expected, a.Text);
    }

    [Theory]
    [InlineData("open notepad")]
    [InlineData("the cloud is grey today")]
    [InlineData("we should stop for lunch")]
    public void Wake_mode_ignores_talk_without_the_wake_word(string heard) =>
        Assert.Equal(VoiceActionKind.None, Router().Route(heard, "wake", false, false).Kind);

    [Fact]
    public void Once_woken_claudive_keeps_listening_until_the_time_runs_out()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var r = new VoiceRouter(["hey claude"], 120, () => now);
        Assert.Equal(VoiceActionKind.WakeOnly, r.Route("Hey Claude", "wake", false, false).Kind);
        Assert.Equal(VoiceActionKind.Command, r.Route("open notepad", "wake", false, false).Kind);
        now = now.AddSeconds(100);
        Assert.Equal(VoiceActionKind.Command, r.Route("open paint", "wake", false, false).Kind);   // many requests, no wake word
        now = now.AddSeconds(100);                                                                   // each request starts the time again
        Assert.Equal(VoiceActionKind.Command, r.Route("type hello world", "wake", false, false).Kind);
        Assert.Equal(VoiceActionKind.None, r.Route("hmm", "wake", false, false).Kind);               // room noise is not a request
        now = now.AddSeconds(121);
        Assert.Equal(VoiceActionKind.None, r.Route("open notepad", "wake", false, false).Kind);      // asleep again
    }

    [Fact]
    public void A_wake_phrase_with_a_request_also_opens_the_window()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var r = new VoiceRouter(["hey claude"], 120, () => now);
        Assert.Equal(VoiceActionKind.Command, r.Route("Hey Claude, open notepad", "wake", false, false).Kind);
        now = now.AddSeconds(60);
        Assert.Equal(VoiceActionKind.Command, r.Route("now open paint", "wake", false, false).Kind);
    }

    [Theory]
    [InlineData("Go to sleep.")]
    [InlineData("That's all.")]
    [InlineData("Hey Claude, go to sleep.")]
    public void Go_to_sleep_closes_the_window(string heard)
    {
        var r = new VoiceRouter(["hey claude"], 120);
        r.Route("Hey Claude", "wake", false, false);
        Assert.Equal(VoiceActionKind.Sleep, r.Route(heard, "wake", false, false).Kind);
        Assert.Equal(VoiceActionKind.None, r.Route("open notepad", "wake", false, false).Kind);
    }

    [Theory]
    [InlineData("Stop!")]
    [InlineData("cancel that")]
    [InlineData("Hey Claude, stop")]
    [InlineData("wait")]
    public void Stop_words_stop_a_running_task_in_every_mode(string heard)
    {
        foreach (var mode in new[] { "push", "wake", "continuous" })
            Assert.Equal(VoiceActionKind.Stop, Router().Route(heard, mode, busy: true, confirmPending: false).Kind);
    }

    [Fact]
    public void Stop_words_do_nothing_when_no_task_runs()
    {
        Assert.Equal(VoiceActionKind.None, Router().Route("stop", "continuous", busy: false, confirmPending: false).Kind);
        Assert.Equal(VoiceActionKind.None, Router().Route("stop", "wake", busy: false, confirmPending: false).Kind);
    }

    [Fact]
    public void Yes_and_no_answer_a_confirm_prompt()
    {
        Assert.Equal(VoiceActionKind.ConfirmYes, Router().Route("Yes, go ahead.".Replace(", go ahead", ""), "wake", true, confirmPending: true).Kind);
        Assert.Equal(VoiceActionKind.ConfirmYes, Router().Route("go ahead", "continuous", true, confirmPending: true).Kind);
        Assert.Equal(VoiceActionKind.ConfirmNo, Router().Route("No.", "push", true, confirmPending: true).Kind);
        // Without a prompt on screen, "yes" is not an answer to anything.
        Assert.NotEqual(VoiceActionKind.ConfirmYes, Router().Route("yes", "wake", true, confirmPending: false).Kind);
    }

    [Fact]
    public void Continuous_mode_sends_sentences_and_drops_noise()
    {
        var r = Router();
        Assert.Equal(VoiceActionKind.Command, r.Route("open the downloads folder", "continuous", false, false).Kind);
        Assert.Equal(VoiceActionKind.None, r.Route("Thank you.", "continuous", false, false).Kind);
        Assert.Equal(VoiceActionKind.None, r.Route("[BLANK_AUDIO]", "continuous", false, false).Kind);
        Assert.Equal(VoiceActionKind.None, r.Route("um", "continuous", false, false).Kind);
        Assert.Equal(VoiceActionKind.None, r.Route("notepad", "continuous", false, false).Kind); // one stray word
    }

    [Fact]
    public void Push_mode_sends_whatever_was_said_while_the_key_was_held()
    {
        var a = Router().Route("make this bold", "push", false, false);
        Assert.Equal(new VoiceAction(VoiceActionKind.Command, "make this bold"), a);
    }

    [Fact]
    public void Continue_resumes_a_paused_task()
    {
        Assert.Equal(VoiceActionKind.Resume, Router().Route("continue", "wake", busy: false, confirmPending: false, paused: true).Kind);
        Assert.Equal(VoiceActionKind.Stop, Router().Route("stop", "wake", busy: false, confirmPending: false, paused: true).Kind);
    }
}

public class QuickOpenTests
{
    [Theory]
    [InlineData("Open Notepad", "notepad")]
    [InlineData("open notepad.", "notepad")]
    [InlineData("Please launch the calculator", "calc")]
    [InlineData("Start Chrome please", "chrome")]
    [InlineData("Open File Explorer.", "explorer")]
    [InlineData("open the settings app", "ms-settings:")]
    [InlineData("Open Excel", "excel")]
    public void Plain_open_requests_for_known_apps_are_matched(string request, string target) =>
        Assert.Equal(target, Claudive.Core.Agent.QuickOpen.Match(request)?.Target);

    [Theory]
    [InlineData("Open Notepad and type hello")]
    [InlineData("Open my budget spreadsheet in Excel")]
    [InlineData("Open Spotify")]
    [InlineData("open the last email from Sam")]
    [InlineData("Notepad")]
    public void Anything_else_goes_to_claude(string request) =>
        Assert.Null(Claudive.Core.Agent.QuickOpen.Match(request));
}

public class LocalVoiceCommandTests
{
    private static VoiceAction Route(VoiceRouter r, string heard, string mode = "continuous", bool busy = false, bool confirm = false) =>
        r.Route(heard, mode, busy, confirm);

    [Theory]
    [InlineData("Use Opus.", "model:claude-opus-5-6")]
    [InlineData("Switch to Haiku please", "model:claude-haiku-5-5")]
    [InlineData("Use on it.", "model:claude-sonnet-5-6")]
    [InlineData("Effort high.", "effort:high")]
    [InlineData("Set effort to extra high", "effort:xhigh")]
    [InlineData("Minimize Claudive.", "shrink")]
    [InlineData("Minimize claw dive.", "shrink")]
    [InlineData("Shrink", "shrink")]
    [InlineData("Expand", "expand")]
    [InlineData("New session.", "newsession")]
    [InlineData("Voice off", "voice:off")]
    [InlineData("Push to talk", "voice:push")]
    public void Commands_for_claudive_are_handled_here(string heard, string key)
    {
        var a = Route(new VoiceRouter(["hey claude"]), heard);
        Assert.Equal(VoiceActionKind.AppCommand, a.Kind);
        Assert.Equal(key, a.Text);
    }

    [Theory]
    [InlineData("Minimize this window")]
    [InlineData("Use Opus to write a poem in Notepad")]
    [InlineData("Open the settings window please")]
    public void Longer_requests_still_go_to_claude(string heard) =>
        Assert.Equal(VoiceActionKind.Command, Route(new VoiceRouter(["hey claude"]), heard).Kind);

    [Fact]
    public void In_wake_mode_a_command_needs_the_wake_word()
    {
        var r = new VoiceRouter(["hey claude"]);
        Assert.Equal(VoiceActionKind.None, Route(r, "Use Opus.", "wake").Kind);
        var a = Route(r, "Hey Claude, use Opus.", "wake");
        Assert.Equal(VoiceActionKind.AppCommand, a.Kind);
        Assert.Equal("model:claude-opus-5-6", a.Text);
    }

    [Fact]
    public void In_push_mode_a_command_said_alone_is_handled_here() =>
        Assert.Equal(VoiceActionKind.AppCommand, Route(new VoiceRouter(["hey claude"]), "Shrink.", "push").Kind);

    [Fact]
    public void While_a_question_waits_commands_are_not_run() =>
        Assert.Equal(VoiceActionKind.None, Route(new VoiceRouter(["hey claude"]), "Use Opus.", confirm: true, busy: true).Kind);

    [Fact]
    public void Dictation_types_every_sentence_until_it_is_ended()
    {
        var r = new VoiceRouter(["hey claude"]);
        Assert.Equal(VoiceActionKind.DictationStart, Route(r, "Dictate.").Kind);
        Assert.True(r.Dictating);

        var t = Route(r, "Hello there, how are you?");
        Assert.Equal(VoiceActionKind.Dictate, t.Kind);
        Assert.Equal("Hello there, how are you?", t.Text);
        Assert.Equal(VoiceActionKind.Dictate, Route(r, "Use Opus.").Kind);            // typed, not a command
        Assert.Equal("newline", Route(r, "New line.").Text);
        Assert.Equal("undo", Route(r, "Delete that.").Text);
        var send = Route(r, "Send.");
        Assert.Equal(VoiceActionKind.DictateKey, send.Kind);
        Assert.Equal("send", send.Text);
        Assert.False(r.Dictating);                                                     // send ends it
        Assert.Equal(VoiceActionKind.Command, Route(r, "Open the calculator please").Kind);
    }

    [Fact]
    public void Stop_dictating_ends_it_and_in_wake_mode_no_wake_word_is_needed_while_dictating()
    {
        var r = new VoiceRouter(["hey claude"]);
        Assert.Equal(VoiceActionKind.DictationStart, Route(r, "Hey Claude, start dictating.", "wake").Kind);
        Assert.Equal(VoiceActionKind.Dictate, Route(r, "This goes in the box.", "wake").Kind);
        Assert.Equal(VoiceActionKind.DictationEnd, Route(r, "Stop dictating.", "wake").Kind);
        Assert.False(r.Dictating);
    }

    [Fact]
    public void Dictation_ends_after_a_quiet_spell()
    {
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var r = new VoiceRouter(["hey claude"], clock: () => now);
        Route(r, "Dictate.");
        now = now.AddMinutes(3);
        Assert.False(r.Dictating);
        Assert.Equal(VoiceActionKind.Command, Route(r, "Open the calculator please").Kind);
    }
}

public class ConfirmIntentTests
{
    [Theory]
    [InlineData("Allow")] [InlineData("ALLOW")] [InlineData("allow.")] [InlineData("Yes")] [InlineData("yeah")] [InlineData("Yep!")]
    [InlineData("Yup")] [InlineData("Sure")] [InlineData("Sure, go ahead.")] [InlineData("OK")] [InlineData("Okay then")]
    [InlineData("Alright")] [InlineData("All right.")] [InlineData("Go ahead")] [InlineData("Go for it")] [InlineData("Do it")]
    [InlineData("Please do")] [InlineData("Yes please")] [InlineData("Of course")] [InlineData("Absolutely")] [InlineData("Definitely")]
    [InlineData("Why not")] [InlineData("No problem")] [InlineData("No worries, go ahead")] [InlineData("Not a problem")]
    [InlineData("I don't mind")] [InlineData("Sounds good")] [InlineData("That's fine")] [InlineData("Fine")] [InlineData("Proceed")]
    [InlineData("Confirm")] [InlineData("Approved")] [InlineData("Send it")] [InlineData("Delete them")] [InlineData("Yes, send it")]
    [InlineData("Let's do it")] [InlineData("Carry on")] [InlineData("You can")] [InlineData("Correct")] [InlineData("Affirmative")]
    [InlineData("Hey Claude, yes.")] [InlineData("Uh huh")] [InlineData("Mm hmm")] [InlineData("Yeah sure, that's fine")]
    public void Any_plain_yes_is_yes(string reply) => Assert.Equal(Intent.Yes, ConfirmIntent.Classify(reply));

    [Theory]
    [InlineData("Deny")] [InlineData("DENY")] [InlineData("No")] [InlineData("Nope")] [InlineData("Nah")] [InlineData("No thanks")]
    [InlineData("Don't")] [InlineData("Don't do it")] [InlineData("Do not do that")] [InlineData("Don't send it")] [InlineData("Not now")]
    [InlineData("Not yet")] [InlineData("Never")] [InlineData("Cancel")] [InlineData("Stop")] [InlineData("Wait")] [InlineData("Hold on")]
    [InlineData("Hang on a second")] [InlineData("Forget it")] [InlineData("Never mind")] [InlineData("I don't think so")]
    [InlineData("Better not")] [InlineData("No way")] [InlineData("Absolutely not")] [InlineData("Definitely not")]
    [InlineData("Denise")] [InlineData("Denied")] [InlineData("No, go ahead")] [InlineData("Leave it")] [InlineData("Reject")]
    [InlineData("Nah, leave it for now")]
    public void Any_plain_no_is_no(string reply) => Assert.Equal(Intent.No, ConfirmIntent.Classify(reply));

    [Theory]
    [InlineData("Yes, but not that one, the other folder")]
    [InlineData("Allow? No, not yet.")]
    [InlineData("Yes, but first check the date")]
    [InlineData("Maybe")]
    [InlineData("Hmm")]
    [InlineData("A mouth")]
    [InlineData("Sure, and then open the calendar and add a meeting for Friday")]
    public void A_mixed_or_unclear_reply_is_not_taken_as_yes(string reply) =>
        Assert.NotEqual(Intent.Yes, ConfirmIntent.Classify(reply));

    [Fact]
    public void A_long_new_request_is_not_an_answer() =>
        Assert.Equal(Intent.None, ConfirmIntent.Classify("Open the calendar app and then find the meeting with the design team next week on Thursday"));
}

public class ControlIntentTests
{
    [Theory]
    [InlineData("Stop")] [InlineData("STOP!")] [InlineData("Okay stop")] [InlineData("Stop it now")] [InlineData("Stop what you're doing")]
    [InlineData("Cancel")] [InlineData("Cancel that")] [InlineData("Cancel the task")] [InlineData("Abort")] [InlineData("Wait")]
    [InlineData("Wait a second")] [InlineData("Hold on")] [InlineData("Hang on a sec")] [InlineData("That's enough")] [InlineData("Enough")]
    [InlineData("Never mind")] [InlineData("Forget it")] [InlineData("Cut it out")] [InlineData("Knock it off")] [InlineData("Whoa whoa")]
    [InlineData("Let me do it")] [InlineData("I've got it")] [InlineData("Pause")] [InlineData("Hey Claude, stop")] [InlineData("Don't do that")]
    [InlineData("Don't continue")] [InlineData("Please stop right now")] [InlineData("No no stop")] [InlineData("Quit")] [InlineData("Halt")]
    public void Any_plain_stop_stops(string said) => Assert.Equal(Control.Stop, ControlIntent.Classify(said, paused: false));

    [Theory]
    [InlineData("Continue")] [InlineData("Keep going")] [InlineData("Go on")] [InlineData("Carry on")] [InlineData("You can continue")]
    [InlineData("Don't stop")] [InlineData("Okay, I'm done")] [InlineData("All yours")] [InlineData("Go ahead")] [InlineData("Resume")]
    [InlineData("Pick up where you left off")] [InlineData("Okay you can take over")] [InlineData("Please continue")]
    public void Any_plain_go_on_resumes_when_paused(string said) => Assert.Equal(Control.Resume, ControlIntent.Classify(said, paused: true));

    [Theory]
    [InlineData("Keep going")] [InlineData("Continue")]
    public void Go_on_means_nothing_when_not_paused(string said) => Assert.Equal(Control.None, ControlIntent.Classify(said, paused: false));

    [Theory]
    [InlineData("Click the stop button")] [InlineData("Press cancel")] [InlineData("Cancel my order")] [InlineData("Find the cancel link")]
    [InlineData("Stop the music")] [InlineData("Wait for the page to load")] [InlineData("Wait until the download is done")]
    [InlineData("Open the settings and turn off the stop sign option in the menu over there")]
    public void A_request_that_names_stop_is_not_a_stop(string said) => Assert.Equal(Control.None, ControlIntent.Classify(said, paused: false));

    [Fact]
    public void Go_on_while_already_going_is_not_sent_to_claude() =>
        Assert.Equal(VoiceActionKind.None, new VoiceRouter(["hey claude"]).Route("Carry on.", "continuous", busy: true, confirmPending: false, paused: false).Kind);

    [Fact]
    public void Stop_wins_when_both_are_said() => Assert.Equal(Control.Stop, ControlIntent.Classify("Keep going, no wait, stop", paused: true));
}

public class ConfirmAnswerTests
{
    private static VoiceActionKind Answer(string heard, bool busy = true) =>
        new VoiceRouter(["hey claude"]).Route(heard, "continuous", busy, confirmPending: true).Kind;

    [Theory]
    [InlineData("Allow.")]
    [InlineData("Allow it.")]
    [InlineData("Allow that please")]
    [InlineData("Yes, go ahead.")]
    [InlineData("Hey Claude, allow.")]
    public void Allow_is_heard_as_yes(string heard) => Assert.Equal(VoiceActionKind.ConfirmYes, Answer(heard));

    [Theory]
    [InlineData("Deny.")]
    [InlineData("Denise")]
    [InlineData("Denied.")]
    [InlineData("Don't.")]
    [InlineData("No, don't do that.")]
    [InlineData("Do not.")]
    public void Deny_is_heard_as_no(string heard) => Assert.Equal(VoiceActionKind.ConfirmNo, Answer(heard));

    [Theory]
    [InlineData("Allow? No, not yet.")]
    [InlineData("Yes, but not that one, the other folder.")]
    public void A_yes_that_turns_into_no_or_a_new_request_is_not_taken_as_yes(string heard) =>
        Assert.NotEqual(VoiceActionKind.ConfirmYes, Answer(heard));

    [Theory]
    [InlineData("A mouth")]
    [InlineData("Dance")]
    public void A_misheard_short_answer_is_not_sent_to_claude(string heard) =>
        Assert.Equal(VoiceActionKind.None, Answer(heard));

    [Fact]
    public void Without_a_prompt_on_screen_allow_is_not_an_answer() =>
        Assert.NotEqual(VoiceActionKind.ConfirmYes, new VoiceRouter(["hey claude"]).Route("Allow.", "continuous", true, confirmPending: false).Kind);
}

public class VoiceTextTests
{
    [Theory]
    [InlineData("Open the settings window please open the settings window please open the settings window please open", "Open the settings window please")]
    [InlineData("Click the blue button. Click the blue button.", "Click the blue button.")]
    [InlineData("Open the calculator and add two numbers.", "Open the calculator and add two numbers.")]
    [InlineData("stop stop", "stop stop")]
    [InlineData("no no no no", "no no no no")]
    [InlineData("", "")]
    public void A_sentence_printed_several_times_is_kept_once(string heard, string expected) =>
        Assert.Equal(expected, VoiceRouter.CollapseRepeats(heard));

    [Theory]
    [InlineData("Stay clawed, open the calculator.", "open the calculator")]
    [InlineData("Hey Claude, open the calculator.", "open the calculator")]
    [InlineData("A clawd open the calculator", "open the calculator")]
    public void The_wake_word_is_found_in_its_common_mishearings(string heard, string rest)
    {
        var router = new VoiceRouter(["hey claude"]);
        Assert.True(router.TryStripWake(heard, out string got));
        Assert.Equal(rest, got);
    }

    [Theory]
    [InlineData("The cloud is slow today")]
    [InlineData("I am glad you asked")]
    [InlineData("Open the calculator")]
    public void Ordinary_sentences_are_not_taken_for_the_wake_word(string heard) =>
        Assert.False(new VoiceRouter(["hey claude"]).TryStripWake(heard, out _));
}

public class EnergyVadTests
{
    private static float[] Tone(double seconds, float amplitude)
    {
        var s = new float[(int)(seconds * EnergyVad.SampleRate)];
        for (int i = 0; i < s.Length; i++) s[i] = amplitude * MathF.Sin(2 * MathF.PI * 220 * i / EnergyVad.SampleRate);
        return s;
    }

    private static float[] Hiss(double seconds, float amplitude, int seed = 7)
    {
        var rng = new Random(seed);
        var s = new float[(int)(seconds * EnergyVad.SampleRate)];
        for (int i = 0; i < s.Length; i++) s[i] = amplitude * (float)(rng.NextDouble() * 2 - 1);
        return s;
    }

    private static List<float[]> Feed(EnergyVad vad, params float[][] parts)
    {
        var segments = new List<float[]>();
        foreach (var part in parts)
            for (int i = 0; i < part.Length; i += 480)
                if (vad.Push(part.AsSpan(i, Math.Min(480, part.Length - i))) is { } seg) segments.Add(seg);
        return segments;
    }

    [Fact]
    public void The_phrase_in_progress_can_be_read_while_it_is_spoken()
    {
        var vad = new EnergyVad();
        Feed(vad, Hiss(0.5, 0.002f));
        Assert.False(vad.InSpeech);
        Assert.Empty(vad.LiveSamples());

        Feed(vad, Tone(1.0, 0.2f));
        Assert.True(vad.InSpeech);
        int first = vad.PhraseId;
        int soFar = vad.LiveSamples().Length;
        Assert.InRange(soFar, EnergyVad.SampleRate, (int)(EnergyVad.SampleRate * 1.4)); // the second of tone plus the pre-roll

        Feed(vad, Tone(0.5, 0.2f));
        Assert.True(vad.LiveSamples().Length > soFar);   // it grows as speech goes on
        Assert.Equal(first, vad.PhraseId);

        var done = Feed(vad, Hiss(1.0, 0.002f));
        Assert.Single(done);
        Assert.Empty(vad.LiveSamples());

        Feed(vad, Tone(0.6, 0.2f));
        Assert.Equal(first + 1, vad.PhraseId);           // a new phrase gets a new number
    }

    /// <summary>
    /// Room noise as a laptop microphone gave it on 2026-12-19: frame loudness with a median of
    /// 0.014 and a 90th percentile near 0.028. That is above the old fixed threshold of 0.0096.
    /// </summary>
    private static float[] Room(double seconds, int seed = 3)
    {
        var rng = new Random(seed);
        var s = new float[(int)(seconds * EnergyVad.SampleRate)];
        float level = 0.0142f;
        for (int i = 0; i < s.Length; i++)
        {
            if (i % 480 == 0)
            {
                double gauss = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
                level = 0.0142f * (float)Math.Exp(0.5 * gauss);
            }
            s[i] = level * 1.732f * (float)(rng.NextDouble() * 2 - 1); // uniform noise with that rms
        }
        return s;
    }

    private static float[] Mix(float[] a, float[] b)
    {
        var s = new float[Math.Min(a.Length, b.Length)];
        for (int i = 0; i < s.Length; i++) s[i] = a[i] + b[i];
        return s;
    }

    [Fact]
    public void A_noisy_room_is_not_one_endless_sentence()
    {
        var vad = new EnergyVad();
        var segments = Feed(vad, Room(20));
        Assert.False(vad.InSpeech);
        Assert.InRange(vad.NoiseFloor, 0.009f, 0.03f);                                  // it learned the room
        Assert.Empty(segments);
    }

    [Fact]
    public void The_zeros_a_microphone_gives_when_it_opens_do_not_hide_the_room()
    {
        var vad = new EnergyVad();
        Assert.Empty(Feed(vad, new float[4800], Room(10)));
        Assert.False(vad.InSpeech);
    }

    [Fact]
    public void A_sentence_in_a_noisy_room_comes_out_as_one_segment()
    {
        var vad = new EnergyVad();
        var segments = Feed(vad, Room(3, 1), Mix(Tone(1.5, 0.09f), Room(1.5, 2)), Room(2, 4));
        var seg = Assert.Single(segments);
        Assert.InRange(seg.Length / (double)EnergyVad.SampleRate, 1.5, 3.0);
        Assert.False(vad.InSpeech);
    }

    [Fact]
    public void Noise_that_starts_later_is_learned_within_a_few_seconds()
    {
        var vad = new EnergyVad();
        Assert.Empty(Feed(vad, Hiss(2, 0.002f), Room(8)));   // the noise itself is not handed on as a sentence
        Assert.False(vad.InSpeech);
        var segments = Feed(vad, Mix(Tone(1.2, 0.09f), Room(1.2, 5)), Room(1.5, 6));
        Assert.Single(segments);
    }

    [Fact]
    public void Silence_gives_no_segments()
    {
        Assert.Empty(Feed(new EnergyVad(), Hiss(3, 0.002f)));
    }

    [Fact]
    public void A_sentence_between_silences_comes_out_as_one_segment()
    {
        var segments = Feed(new EnergyVad(), Hiss(1, 0.002f), Tone(1.5, 0.2f), Hiss(1.2, 0.002f));
        var seg = Assert.Single(segments);
        double seconds = seg.Length / (double)EnergyVad.SampleRate;
        Assert.InRange(seconds, 1.5, 2.8); // the speech plus pre-roll and the closing silence
    }

    [Fact]
    public void A_short_click_is_dropped()
    {
        Assert.Empty(Feed(new EnergyVad(), Hiss(1, 0.002f), Tone(0.12, 0.3f), Hiss(1.2, 0.002f)));
    }

    [Fact]
    public void Two_sentences_with_a_pause_come_out_as_two_segments()
    {
        var segments = Feed(new EnergyVad(), Hiss(0.5, 0.002f), Tone(1, 0.2f), Hiss(1.2, 0.002f), Tone(1, 0.2f), Hiss(1.2, 0.002f));
        Assert.Equal(2, segments.Count);
    }
}

public class McpServerTests
{
    private static McpServer NewServer()
    {
        var server = new McpServer();
        server.Register(new McpTool("echo", "Echoes text.",
            (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"text":{"type":"string"}}}""")!,
            (args, _) => Task.FromResult(ToolResult.Text("you said " + (string?)args["text"]))));
        server.Register(new McpTool("boom", "Always fails.", new JsonObject { ["type"] = "object" },
            (_, _) => throw new InvalidOperationException("kaput")));
        return server;
    }

    private static JsonNode Rpc(int id, string method, string paramsJson = "{}") =>
        JsonNode.Parse($$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}","params":{{paramsJson}}}""")!;

    [Fact]
    public async Task Initialize_echoes_the_protocol_version_and_offers_tools()
    {
        var reply = await NewServer().HandleAsync(Rpc(1, "initialize", """{"protocolVersion":"2025-03-26"}"""), default);
        Assert.Equal("2025-03-26", (string?)reply!["result"]!["protocolVersion"]);
        Assert.NotNull(reply["result"]!["capabilities"]!["tools"]);
    }

    [Fact]
    public async Task Tools_are_listed_and_called()
    {
        var server = NewServer();
        var list = await server.HandleAsync(Rpc(2, "tools/list"), default);
        Assert.Equal(["echo", "boom"], list!["result"]!["tools"]!.AsArray().Select(t => (string?)t!["name"]));

        var call = await server.HandleAsync(Rpc(3, "tools/call", """{"name":"echo","arguments":{"text":"hi"}}"""), default);
        Assert.Equal("you said hi", (string?)call!["result"]!["content"]![0]!["text"]);
        Assert.False((bool)call["result"]!["isError"]!);
    }

    [Fact]
    public async Task A_failing_tool_reports_an_error_instead_of_crashing()
    {
        var call = await NewServer().HandleAsync(Rpc(4, "tools/call", """{"name":"boom","arguments":{}}"""), default);
        Assert.True((bool)call!["result"]!["isError"]!);
        Assert.Contains("kaput", (string?)call["result"]!["content"]![0]!["text"]);
    }

    [Fact]
    public async Task Notifications_get_no_reply_and_unknown_methods_get_an_error()
    {
        var server = NewServer();
        Assert.Null(await server.HandleAsync(JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""), default));
        var reply = await server.HandleAsync(Rpc(5, "does/not/exist"), default);
        Assert.Equal(-32601, (int)reply!["error"]!["code"]!);
    }

    [Fact]
    public async Task Over_http_the_token_is_required()
    {
        await using var server = NewServer();
        await server.StartAsync();
        using var http = new HttpClient();
        var body = () => new StringContent(Rpc(1, "tools/list").ToJsonString(), Encoding.UTF8, "application/json");

        var denied = await http.PostAsync(server.Url, body());
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync(server.Url, body())).StatusCode);

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
        var ok = await http.PostAsync(server.Url, body());
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var json = JsonNode.Parse(await ok.Content.ReadAsStringAsync());
        Assert.Equal(2, json!["result"]!["tools"]!.AsArray().Count);

        var note = new StringContent("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Accepted, (await http.PostAsync(server.Url, note)).StatusCode);

        Assert.StartsWith("http://127.0.0.1:", server.Url); // loopback only
    }
}
