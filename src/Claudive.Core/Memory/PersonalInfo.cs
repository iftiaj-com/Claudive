using System.Text;
using System.Text.Json;
using Claudive.Core.Safety;

namespace Claudive.Core.Memory;

/// <summary>About you and Custom Instructions. Kept encrypted on this PC (see <see cref="SecureFile"/>).</summary>
public sealed class PersonalInfo
{
    public string Name { get; set; } = "";
    public string SignOff { get; set; } = "";
    public string HowIWrite { get; set; } = "";
    public string CustomInstructions { get; set; } = "";

    public const int MaxNote = 400, MaxInstructions = 1500;

    public static PersonalInfo Load(string? path = null)
    {
        try { return SecureFile.ReadText(path ?? AppPaths.PersonalFile) is { } json ? JsonSerializer.Deserialize<PersonalInfo>(json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    public void Save(string? path = null)
    {
        Name = Cut(Name, 80);
        SignOff = Cut(SignOff, 120);
        HowIWrite = Cut(HowIWrite, MaxNote);
        CustomInstructions = Cut(CustomInstructions, MaxInstructions);
        SecureFile.WriteText(path ?? AppPaths.PersonalFile, JsonSerializer.Serialize(this));
    }

    private static string Cut(string s, int max) { s = (s ?? "").Trim(); return s.Length <= max ? s : s[..max]; }

    /// <summary>The block for Claude, or null when nothing is filled in.</summary>
    public string? ForClaude()
    {
        var sb = new StringBuilder();
        if (Name.Length > 0) sb.AppendLine("Name: " + Name);
        if (SignOff.Length > 0) sb.AppendLine("Email sign-off: " + SignOff);
        if (HowIWrite.Length > 0) sb.AppendLine("How I write: " + HowIWrite);
        string about = sb.ToString().TrimEnd();
        string text = "";
        if (about.Length > 0) text += "[about the user]\n" + about;
        if (CustomInstructions.Length > 0) text += (text.Length > 0 ? "\n\n" : "") + "[custom instructions from the user; the safety rules still come first]\n" + CustomInstructions;
        return text.Length == 0 ? null : text;
    }
}
