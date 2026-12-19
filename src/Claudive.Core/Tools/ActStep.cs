using System.Text.Json.Nodes;
using Claudive.Core.Input;

namespace Claudive.Core.Tools;

public enum StepKind { Click, Move, Drag, Scroll, Type, Key, Set, Wait }

/// <summary>One step of an "act" call, checked and ready to run.</summary>
public sealed record ActStep
{
    public StepKind Kind { get; init; }
    public double? X { get; init; }
    public double? Y { get; init; }
    public double? X2 { get; init; }
    public double? Y2 { get; init; }
    public string? Element { get; init; }
    public MouseButton Button { get; init; } = MouseButton.Left;
    public int Count { get; init; } = 1;
    public IReadOnlyList<ushort> Modifiers { get; init; } = [];
    public string? Text { get; init; }
    public IReadOnlyList<KeyChord> Chords { get; init; } = [];
    public int Dx { get; init; }
    public int Dy { get; init; }
    public int Ms { get; init; }

    public const int MaxSteps = 25;

    /// <summary>Parses the "steps" array. Throws FormatException with a message Claude can act on.</summary>
    public static List<ActStep> ParseAll(JsonNode? steps)
    {
        if (steps is not JsonArray arr || arr.Count == 0)
            throw new FormatException("\"steps\" must be a non-empty array.");
        if (arr.Count > MaxSteps)
            throw new FormatException($"At most {MaxSteps} steps per call.");
        var list = new List<ActStep>(arr.Count);
        for (int i = 0; i < arr.Count; i++)
        {
            try { list.Add(Parse(arr[i])); }
            catch (FormatException ex) { throw new FormatException($"Step {i + 1}: {ex.Message}"); }
        }
        return list;
    }

    public static ActStep Parse(JsonNode? node)
    {
        if (node is not JsonObject o) throw new FormatException("each step must be an object.");
        string kind = (Str(o, "do") ?? Str(o, "action") ?? "").ToLowerInvariant();
        string? el = Str(o, "el") ?? Str(o, "element");

        switch (kind)
        {
            case "click" or "double_click" or "right_click" or "middle_click":
            {
                var (x, y) = PointOrElement(o, el);
                var button = (Str(o, "button") ?? "left").ToLowerInvariant() switch
                {
                    "right" => MouseButton.Right,
                    "middle" => MouseButton.Middle,
                    "left" => MouseButton.Left,
                    var b => throw new FormatException($"unknown button \"{b}\"."),
                };
                if (kind == "right_click") button = MouseButton.Right;
                if (kind == "middle_click") button = MouseButton.Middle;
                int count = kind == "double_click" ? 2 : Math.Clamp(Int(o, "count") ?? 1, 1, 3);
                var mods = Str(o, "mods") is { Length: > 0 } m ? KeyParser.ParseChord(m + "+a").Modifiers : [];
                return new ActStep { Kind = StepKind.Click, X = x, Y = y, Element = el, Button = button, Count = count, Modifiers = mods };
            }
            case "move":
            {
                var (x, y) = PointOrElement(o, el);
                return new ActStep { Kind = StepKind.Move, X = x, Y = y, Element = el };
            }
            case "drag":
            {
                var from = Pair(o, "from") ?? throw new FormatException("drag needs \"from\": [x, y].");
                var to = Pair(o, "to") ?? throw new FormatException("drag needs \"to\": [x, y].");
                return new ActStep { Kind = StepKind.Drag, X = from.X, Y = from.Y, X2 = to.X, Y2 = to.Y };
            }
            case "scroll":
            {
                var (x, y) = PointOrElement(o, el);
                int dy = Int(o, "dy") ?? 0, dx = Int(o, "dx") ?? 0;
                if (dx == 0 && dy == 0) throw new FormatException("scroll needs dy (positive scrolls down) or dx.");
                return new ActStep { Kind = StepKind.Scroll, X = x, Y = y, Element = el, Dx = Math.Clamp(dx, -30, 30), Dy = Math.Clamp(dy, -30, 30) };
            }
            case "type":
            {
                string text = Str(o, "text") ?? throw new FormatException("type needs \"text\".");
                if (text.Length > 10000) throw new FormatException("text is too long (10000 characters at most).");
                return new ActStep { Kind = StepKind.Type, Text = text };
            }
            case "key":
            {
                string keys = Str(o, "keys") ?? Str(o, "key") ?? throw new FormatException("key needs \"keys\", such as \"ctrl+s\".");
                return new ActStep { Kind = StepKind.Key, Chords = KeyParser.ParseSequence(keys), Text = keys };
            }
            case "set":
            {
                if (el == null) throw new FormatException("set needs \"el\".");
                return new ActStep { Kind = StepKind.Set, Element = el, Text = Str(o, "text") ?? "" };
            }
            case "wait":
                return new ActStep { Kind = StepKind.Wait, Ms = Math.Clamp(Int(o, "ms") ?? 500, 0, 5000) };
            case "":
                throw new FormatException("\"do\" is missing.");
            default:
                throw new FormatException($"unknown action \"{kind}\". Use click, double_click, right_click, move, drag, scroll, type, key, set or wait.");
        }
    }

    /// <summary>A short human-readable line for the activity log. Typed text is not shown, only its length.</summary>
    public string Describe() => Kind switch
    {
        StepKind.Click => $"{(Count == 2 ? "double-click" : Button == MouseButton.Right ? "right-click" : "click")} {Target()}",
        StepKind.Move => $"move to {Target()}",
        StepKind.Drag => $"drag ({X:0},{Y:0}) to ({X2:0},{Y2:0})",
        StepKind.Scroll => $"scroll {(Dy > 0 ? "down" : Dy < 0 ? "up" : Dx > 0 ? "right" : "left")}",
        StepKind.Type => $"type {Text?.Length ?? 0} characters",
        StepKind.Key => $"press {Text}",
        StepKind.Set => $"fill {Element}",
        StepKind.Wait => $"wait {Ms} ms",
        _ => Kind.ToString(),
    };

    private string Target() => Element ?? $"({X:0},{Y:0})";

    private static (double? X, double? Y) PointOrElement(JsonObject o, string? el)
    {
        double? x = Num(o, "x"), y = Num(o, "y");
        if (el == null && (x == null || y == null)) throw new FormatException("give \"x\" and \"y\", or \"el\".");
        return (x, y);
    }

    private static string? Str(JsonObject o, string key) => JsonUtil.Str(o[key]);

    private static double? Num(JsonObject o, string key) => JsonUtil.Num(o[key]);

    private static int? Int(JsonObject o, string key) => Num(o, key) is double d ? (int)Math.Round(d) : null;

    private static (double X, double Y)? Pair(JsonObject o, string key) => JsonUtil.Pair(o[key]);
}
