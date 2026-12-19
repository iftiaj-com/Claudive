using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Claudive.App;

/// <summary>One picture for the orb, in 2D and 3D.</summary>
public sealed record Avatar(string Id, string Name);

/// <summary>
/// The avatars built into Claudive: Claudive itself, then the heroes of the Amaze game, each drawn
/// in 2D and 3D by that game's own code and saved as pictures (see Avatars/avatars.json).
/// </summary>
public static class Avatars
{
    private static IReadOnlyList<Avatar>? _all;
    private static readonly Dictionary<string, ImageSource> Cache = [];

    public static IReadOnlyList<Avatar> All => _all ??= Load();

    private static IReadOnlyList<Avatar> Load()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Avatars/avatars.json"));
            using var stream = info!.Stream;
            var list = JsonSerializer.Deserialize<List<Avatar>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            return list.Count > 0 ? list : [new Avatar("claudive", "Claudive")];
        }
        catch (Exception) { return [new Avatar("claudive", "Claudive")]; }
    }

    public static Avatar Find(string id) => All.FirstOrDefault(a => a.Id == id) ?? All[0];

    /// <summary>
    /// The picture for an avatar in "2d" or "3d", or null if it is missing. A 3D avatar is drawn at
    /// five turns: 0 faces left, 2 faces the front, 4 faces right.
    /// </summary>
    public static ImageSource? Image(string id, string style, int turn = 2)
    {
        string key = style == "3d" ? $"{Find(id).Id}-3d-{Math.Clamp(turn, 0, 4)}" : $"{Find(id).Id}-2d";
        if (Cache.TryGetValue(key, out var hit)) return hit;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/Avatars/{key}.png");
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return Cache[key] = bmp;
        }
        catch (IOException) { return null; }
    }
}
