using Claudive.Core.Memory;

namespace Claudive.App;

/// <summary>What the Settings window needs for About you, Custom Instructions, memory and Tasks.</summary>
public sealed class PersonalLink
{
    public required PersonalInfo Personal { get; init; }
    /// <summary>Where About you is saved; null for the usual place.</summary>
    public string? PersonalPath { get; init; }
    public required TaskStore Tasks { get; init; }
    public required ConversationMemory Memory { get; init; }
    /// <summary>Runs a task now (the Run button). Null hides the button.</summary>
    public Action<string>? Run { get; init; }
}
