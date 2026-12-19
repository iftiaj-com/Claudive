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
    /// Makes the child process start from a clean slate: settings left by a parent Claude session
    /// are dropped, and API keys are dropped too unless the user allowed them, so the subscription login is used.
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
    }

    public sealed record AuthStatus(bool LoggedIn, string Detail);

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
                return new AuthStatus(loggedIn, loggedIn ? $"signed in ({method})" : "not signed in");
            }
            return new AuthStatus(false, "could not read the sign-in state");
        }
        catch (Exception ex)
        {
            return new AuthStatus(false, "could not run claude: " + ex.Message);
        }
    }
}
