using System.Text.RegularExpressions;

namespace Claudive.Core.Safety;

/// <summary>What kind of hard-to-undo step a question is about.</summary>
public enum RiskKind { Other, Send, Delete, Buy, Install }

/// <summary>
/// Decides how a risky step is checked with the user: the confirm window, or a short countdown
/// that goes ahead unless stopped. Only sending can use the countdown, and deleting when the user
/// allows it. Buying, paying, installing and anything else always ask.
/// </summary>
public static partial class ConfirmPolicy
{
    [GeneratedRegex(@"\b(send|submit|post|publish|reply|forward|share)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SendWords();

    [GeneratedRegex(@"\b(delete|erase|remove|wipe|empty recycle bin|trash|discard)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DeleteWords();

    [GeneratedRegex(@"\b(pay|buy|purchase|place order|order now|checkout|check out|transfer|subscribe)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BuyWords();

    [GeneratedRegex(@"\b(install|uninstall|update now|restart now|shut down|factory reset|format)\b", RegexOptions.IgnoreCase)]
    private static partial Regex InstallWords();

    /// <summary>The kind Claude named for a confirm call. Anything unknown is Other, which always asks.</summary>
    public static RiskKind Parse(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "send" => RiskKind.Send,
        "delete" => RiskKind.Delete,
        "buy" or "pay" => RiskKind.Buy,
        "install" => RiskKind.Install,
        _ => RiskKind.Other,
    };

    /// <summary>The kind a button's label points to. Money and installs win over sending, so "Pay and send" asks.</summary>
    public static RiskKind OfLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return RiskKind.Other;
        if (BuyWords().IsMatch(label)) return RiskKind.Buy;
        if (InstallWords().IsMatch(label)) return RiskKind.Install;
        if (DeleteWords().IsMatch(label)) return RiskKind.Delete;
        if (SendWords().IsMatch(label)) return RiskKind.Send;
        return RiskKind.Other;
    }

    /// <summary>True when this step gets the countdown instead of the confirm window.</summary>
    public static bool UseCountdown(AppSettings s, RiskKind kind) =>
        s.BeforeSending == "countdown" && (kind == RiskKind.Send || (kind == RiskKind.Delete && !s.AlwaysAskDelete));
}
