using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace Claudive.Core.Brain;

/// <summary>Finds the installed claude program and checks its sign-in. Claudive never reads the stored login itself.</summary>
public static class ClaudeCli
{
    /// <summary>Path of the claude program, from settings, PATH, or its usual install folder. Null when not found.</summary>
    public static string? Locate(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.ClaudePath) && File.Exists(settings.ClaudePath)) return settings.ClaudePath;

        string[] names = ["claude.exe", "claude.cmd", "claude.bat"];
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), name);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string fallback = Path.Combine(home, ".local", "bin", "claude.exe");
        return File.Exists(fallback) ? fallback : null;
    }

    /// <summary>
    /// Claudive's own Claude folder. Its sign-in is kept there, apart from Claude Code's, so signing
    /// out or switching accounts in Claudive never touches the user's other Claude sessions.
    /// CLAUDIVE_SHARED_LOGIN=1 uses the shared sign-in instead (for tests on a signed-in PC).
    /// </summary>
    public static string? OwnConfigDir =>
        Environment.GetEnvironmentVariable("CLAUDIVE_SHARED_LOGIN") == "1" ? null : Path.Combine(AppPaths.DataDir, "claude");

    /// <summary>
    /// Makes the child process start from a clean slate: settings left by a parent Claude session
    /// are dropped, and API keys are dropped too unless the user allowed them, so the subscription login is used.
    /// The process uses Claudive's own Claude folder.
    /// </summary>
    public static void CleanEnvironment(ProcessStartInfo psi, bool allowApiKey)
    {
        foreach (var key in psi.Environment.Keys.ToList())
        {
            bool claudeVar = key.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase);
            bool anthropicVar = key.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase);
            if (claudeVar || (anthropicVar && !allowApiKey)) psi.Environment.Remove(key);
        }
        if (OwnConfigDir is { } dir)
        {
            Directory.CreateDirectory(dir);
            psi.Environment["CLAUDE_CONFIG_DIR"] = dir;
        }
    }

    /// <summary>The sign-in as "claude auth status" reports it. Email and plan are shown only on the user's own screen.</summary>
    public sealed record AuthStatus(bool LoggedIn, string Detail, string? Email = null, string? Plan = null, string? Org = null);

    /// <summary>Opens a terminal running "claude auth login" for Claudive's own folder. The user signs in there; Claudive never sees the password.</summary>
    public static void StartLogin(string claudePath, bool allowApiKey)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = AppPaths.WorkDir,
            Arguments = $"/k \"title Sign in to Claude for Claudive && \"{claudePath}\" auth login\"",
        };
        CleanEnvironment(psi, allowApiKey);
        Process.Start(psi)?.Dispose();
    }

    /// <summary>Signs Claudive's own folder out ("claude auth logout"). True when the CLI finished without an error.</summary>
    public static async Task<bool> LogoutAsync(string claudePath, bool allowApiKey, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(claudePath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppPaths.WorkDir,
            };
            psi.ArgumentList.Add("auth");
            psi.ArgumentList.Add("logout");
            CleanEnvironment(psi, allowApiKey);
            using var p = Process.Start(psi)!;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            _ = p.StandardOutput.ReadToEndAsync(limit.Token);
            _ = p.StandardError.ReadToEndAsync(limit.Token);
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>"team" becomes "Team plan", "max" becomes "Max plan".</summary>
    public static string? PlanName(string? subscription) =>
        string.IsNullOrWhiteSpace(subscription) ? null : char.ToUpperInvariant(subscription[0]) + subscription[1..].ToLowerInvariant() + " plan";

    /// <summary>Asks the CLI whether it is signed in ("claude auth status").</summary>
    public static async Task<AuthStatus> GetAuthStatusAsync(string claudePath, bool allowApiKey, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(claudePath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppPaths.WorkDir,
            };
            psi.ArgumentList.Add("auth");
            psi.ArgumentList.Add("status");
            CleanEnvironment(psi, allowApiKey);

            using var p = Process.Start(psi)!;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            string output = await p.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);

            if (JsonNode.Parse(output) is JsonObject o)
            {
                bool loggedIn = o["loggedIn"] is JsonValue v && v.TryGetValue(out bool b) && b;
                string method = (string?)o["authMethod"] ?? "";
                static string? Str(JsonNode? n) => n is JsonValue jv && jv.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;
                return new AuthStatus(loggedIn, loggedIn ? $"signed in ({method})" : "not signed in",
                    loggedIn ? Str(o["email"]) : null, loggedIn ? PlanName(Str(o["subscriptionType"])) : null, loggedIn ? Str(o["orgName"]) : null);
            }
            return new AuthStatus(false, "could not read the sign-in state");
        }
        catch (Exception ex)
        {
            return new AuthStatus(false, "could not run claude: " + ex.Message);
        }
    }
}
