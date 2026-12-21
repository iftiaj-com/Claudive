using Claudive.Core.Input;

namespace Claudive.App;

/// <summary>Reading the shortcut text kept in settings.</summary>
internal static class Keys
{
    public static KeyBinding? Read(string text) => KeyBinding.TryParse(text, out var b) && b.Problem() == null ? b : null;

    /// <summary>A short label: "Left Shift or Right Shift" reads as "Shift".</summary>
    public static string Short(string text) => Read(text)?.Short() ?? text;
}
