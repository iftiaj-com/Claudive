using System.Globalization;
using System.IO;
using System.Text;

namespace Claudive.Core.Tools;

/// <summary>
/// The day files of the action log ("actions-yyyyMMdd.log", one "HH:mm:ss text" line per step):
/// removing old ones, reading a period back, and writing it as CSV.
/// </summary>
public static class LogFiles
{
    public sealed record Line(DateTime When, string Text);

    private static DateTime? DayOf(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        return name.StartsWith("actions-", StringComparison.Ordinal)
               && DateTime.TryParseExact(name[8..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    /// <summary>Deletes day files older than keepDays (today counts as day 1). 0 keeps them all.</summary>
    public static int Prune(string dir, int keepDays, DateTime now)
    {
        if (keepDays <= 0 || !Directory.Exists(dir)) return 0;
        var oldest = now.Date.AddDays(1 - keepDays);
        int removed = 0;
        foreach (var f in Directory.GetFiles(dir, "actions-*.log"))
            if (DayOf(f) is { } d && d < oldest)
            {
                try { File.Delete(f); removed++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        return removed;
    }

    /// <summary>The lines of the last <paramref name="days"/> days, oldest first. 0 reads every file kept.</summary>
    public static List<Line> Read(string dir, int days, DateTime now)
    {
        var list = new List<Line>();
        if (!Directory.Exists(dir)) return list;
        var from = days <= 0 ? DateTime.MinValue : now.Date.AddDays(1 - days);
        foreach (var (file, day) in Directory.GetFiles(dir, "actions-*.log").Select(f => (f, DayOf(f))).Where(x => x.Item2 >= from).OrderBy(x => x.Item2))
        {
            string[] lines;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var r = new StreamReader(fs);
                lines = r.ReadToEnd().Split('\n');
            }
            catch (IOException) { continue; }
            foreach (var raw in lines)
            {
                string l = raw.TrimEnd('\r');
                if (l.Length == 0) continue;
                if (l.Length >= 9 && TimeSpan.TryParseExact(l[..8], @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var t))
                    list.Add(new Line(day!.Value + t, l[9..]));
                else if (list.Count > 0)
                    list[^1] = list[^1] with { Text = list[^1].Text + " " + l };
            }
        }
        return list;
    }

    /// <summary>CSV with Date, Time and Action columns, safe to open in Excel.</summary>
    public static string ToCsv(IEnumerable<Line> lines)
    {
        var sb = new StringBuilder("Date,Time,Action\r\n");
        foreach (var l in lines)
            sb.Append(l.When.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
              .Append(l.When.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
              .Append(Cell(l.Text)).Append("\r\n");
        return sb.ToString();
    }

    private static string Cell(string text)
    {
        // Text from the screen could start like a formula; Excel would run it. A leading ' keeps it text.
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 || text != text.Trim() ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
