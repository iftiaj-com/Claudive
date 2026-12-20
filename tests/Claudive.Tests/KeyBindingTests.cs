using Claudive.Core;
using Claudive.Core.Input;

namespace Claudive.Tests;

public class KeyBindingTests
{
    const ushort LS = KeyBinding.LShift, RS = KeyBinding.RShift, LC = KeyBinding.LCtrl, LA = KeyBinding.LAlt, H = 0x48, F9 = 0x78, Space = 0x20, Del = 0x2E;

    [Theory]
    [InlineData("Left Shift or Right Shift", "Left Shift or Right Shift")]
    [InlineData("Ctrl+Alt+Space", "Ctrl + Alt + Space")]
    [InlineData("space + ctrl", "Ctrl + Space")]
    [InlineData("F9 | Left Ctrl + F10", "F9 or Left Ctrl + F10")]
    [InlineData("LShift", "Left Shift")]
    public void Text_is_read_and_written_back_tidily(string text, string tidy) =>
        Assert.Equal(tidy, KeyBinding.Parse(text).ToString());

    [Fact]
    public void Both_shift_keys_read_as_shift_in_labels() =>
        Assert.Equal("Shift", KeyBinding.Parse("Left Shift or Right Shift").Short());

    [Theory]
    [InlineData("A")]
    [InlineData("Space")]
    [InlineData("Win")]
    [InlineData("Ctrl + A + B")]
    public void Keys_that_would_break_typing_are_refused(string text) =>
        Assert.NotNull(KeyBinding.Parse(text).Problem());

    [Theory]
    [InlineData("F9")]
    [InlineData("Left Shift")]
    [InlineData("Ctrl + Alt + Space")]
    [InlineData("Ctrl + Alt")]
    public void Usual_shortcuts_are_fine(string text) => Assert.Null(KeyBinding.Parse(text).Problem());

    private static HotkeyMatcher Hold(string text) => new(KeyBinding.Parse(text), HotkeyKind.Hold, 250);
    private static HotkeyMatcher Press(string text) => new(KeyBinding.Parse(text), HotkeyKind.Press);

    [Fact]
    public void Holding_shift_alone_starts_push_to_talk_after_a_short_hold_and_ends_on_release()
    {
        var m = Hold("Left Shift or Right Shift");
        Assert.Equal((HotkeySignal.None, false), m.OnKey(RS, true, 0));   // shift is never hidden from other apps
        Assert.Equal(HotkeySignal.None, m.Tick(100));
        Assert.Equal(HotkeySignal.HoldStart, m.Tick(260));
        Assert.Equal(HotkeySignal.HoldEnd, m.OnKey(RS, false, 3000).Signal);
    }

    [Fact]
    public void Typing_a_capital_never_starts_push_to_talk()
    {
        var m = Hold("Left Shift or Right Shift");
        m.OnKey(LS, true, 0);
        Assert.Equal((HotkeySignal.None, false), m.OnKey(H, true, 80));
        Assert.Equal(HotkeySignal.None, m.Tick(400));
        m.OnKey(H, false, 120);
        Assert.Equal(HotkeySignal.None, m.Tick(800));                   // still held, but a letter came between
        Assert.Equal(HotkeySignal.None, m.OnKey(LS, false, 900).Signal);
    }

    [Fact]
    public void A_letter_while_talking_with_shift_cancels_what_was_heard()
    {
        var m = Hold("Left Shift");
        m.OnKey(LS, true, 0);
        Assert.Equal(HotkeySignal.HoldStart, m.Tick(300));
        Assert.Equal(HotkeySignal.HoldCancel, m.OnKey(H, true, 900).Signal);
        Assert.Equal(HotkeySignal.None, m.OnKey(LS, false, 1000).Signal);
    }

    [Fact]
    public void F9_starts_at_once_and_is_kept_from_other_apps()
    {
        var m = Hold("F9");
        Assert.Equal((HotkeySignal.HoldStart, true), m.OnKey(F9, true, 0));
        Assert.Equal((HotkeySignal.None, true), m.OnKey(F9, true, 30));    // auto-repeat
        Assert.Equal((HotkeySignal.HoldEnd, true), m.OnKey(F9, false, 900));
    }

    [Fact]
    public void A_chord_fires_on_its_last_key_and_only_that_key_is_hidden()
    {
        var m = Press("Ctrl + Alt + Space or F9");
        Assert.Equal((HotkeySignal.None, false), m.OnKey(LC, true, 0));
        Assert.Equal((HotkeySignal.None, false), m.OnKey(LA, true, 10));
        Assert.Equal((HotkeySignal.Pressed, true), m.OnKey(Space, true, 20));
        Assert.Equal((HotkeySignal.None, true), m.OnKey(Space, false, 60));
        m.OnKey(LA, false, 70); m.OnKey(LC, false, 80);
        Assert.Equal((HotkeySignal.Pressed, true), m.OnKey(F9, true, 200));  // the "or" choice
    }

    [Fact]
    public void Extra_keys_mean_it_is_not_the_shortcut()
    {
        var m = Press("Ctrl + Space");
        m.OnKey(LC, true, 0); m.OnKey(LS, true, 5);
        Assert.Equal((HotkeySignal.None, false), m.OnKey(Space, true, 10));   // Ctrl + Shift + Space is something else
    }

    [Fact]
    public void A_modifier_only_hotkey_fires_on_release_but_not_for_ctrl_alt_delete()
    {
        var m = Press("Ctrl + Alt");
        m.OnKey(LC, true, 0); m.OnKey(LA, true, 10);
        Assert.Equal(HotkeySignal.Pressed, m.OnKey(LA, false, 200).Signal);
        m.OnKey(LC, false, 210);

        m.OnKey(LC, true, 300); m.OnKey(LA, true, 310); m.OnKey(Del, true, 320);
        Assert.Equal(HotkeySignal.None, m.OnKey(Del, false, 400).Signal);
        Assert.Equal(HotkeySignal.None, m.OnKey(LA, false, 410).Signal);
    }

    [Fact]
    public void Plain_shift_in_a_shortcut_means_either_shift()
    {
        var m = Press("Shift + F9");
        m.OnKey(RS, true, 0);
        Assert.Equal(HotkeySignal.Pressed, m.OnKey(F9, true, 10).Signal);
    }

    [Theory]
    [InlineData("F9", "Left Shift or Right Shift")]       // the old default moves to the new one, once
    [InlineData("Shift", "Left Shift or Right Shift")]
    [InlineData("Ctrl+F12", "Ctrl + F12")]               // a key the user chose is kept
    [InlineData("nonsense key", "Left Shift or Right Shift")]
    public void Old_settings_move_to_the_new_shortcuts(string saved, string expected)
    {
        var dir = Path.Combine(Path.GetTempPath(), "claudive-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "settings.json");
            File.WriteAllText(file, $$"""{ "pushToTalkKey": "{{saved}}", "hotkey": "Ctrl+Alt+Space" }""");
            var s = AppSettings.Load(file);
            Assert.Equal(expected, s.PushToTalkKey);
            Assert.Equal("Ctrl + Alt + Space", s.Hotkey);
            Assert.Equal(1, s.KeysVersion);
        }
        finally { Directory.Delete(dir, true); }
    }
}
