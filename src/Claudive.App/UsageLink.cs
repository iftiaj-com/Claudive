using Claudive.Core.Brain;

namespace Claudive.App;

/// <summary>What the Settings window shows about usage and the action log.</summary>
public sealed class UsageLink
{
    public required PlanUsage Plan { get; init; }
    public required UsageMeter Meter { get; init; }
    /// <summary>The folder of the action log's day files.</summary>
    public required string LogsDir { get; init; }
}
