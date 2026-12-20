using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Claudive.Core.Tools;

/// <summary>
/// Finds the Chrome profile signed in as an email address, so a task that must send from one
/// account opens Chrome as that account. Reads only Chrome's list of profiles (the "Local State"
/// file: folder, name and account email of each). It never reads cookies, passwords or tokens.
/// </summary>
public static class ChromeProfiles
{
    public sealed record Profile(string Folder, string Name, string Email);

    public static string LocalStatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data", "Local State");

    /// <summary>The profiles in a Local State file's text. Empty when it cannot be read.</summary>
    public static List<Profile> Parse(string localStateJson)
    {
        var list = new List<Profile>();
        try
        {
            if (JsonNode.Parse(localStateJson)?["profile"]?["info_cache"] is not JsonObject cache) return list;
            foreach (var (folder, node) in cache)
            {
                string email = node?["user_name"]?.GetValue<string>() ?? "";
                string name = node?["name"]?.GetValue<string>() ?? folder;
                list.Add(new Profile(folder, name, email));
            }
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { }
        return list;
    }

    public static List<Profile> Read()
    {
        try { return File.Exists(LocalStatePath) ? Parse(File.ReadAllText(LocalStatePath)) : []; }
        catch (IOException) { return []; }
    }

    public static Profile? ForEmail(string email, IEnumerable<Profile>? profiles = null) =>
        (profiles ?? Read()).FirstOrDefault(p => p.Email.Equals(email.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>chrome.exe, from the Windows app list or the usual folders. Null when Chrome is not installed.</summary>
    public static string? ChromePath()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe");
                if (key?.GetValue(null) is string p && File.Exists(p)) return p;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        }
        foreach (var dir in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
        {
            string p = Path.Combine(Environment.GetFolderPath(dir), "Google", "Chrome", "Application", "chrome.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// A Google address with the account to use added (authuser), so Gmail opens as that account
    /// when it is signed in. Other addresses are left as they are.
    /// </summary>
    public static string WithAccount(string url, string email)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !u.Host.EndsWith("google.com", StringComparison.OrdinalIgnoreCase)) return url;
        if (u.Query.Contains("authuser=", StringComparison.OrdinalIgnoreCase)) return url;
        string sep = u.Query.Length > 0 ? "&" : "?";
        return u.GetLeftPart(UriPartial.Path) + u.Query + sep + "authuser=" + Uri.EscapeDataString(email.Trim()) + u.Fragment;
    }
}
