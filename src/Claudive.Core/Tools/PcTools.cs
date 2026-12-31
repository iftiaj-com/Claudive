using Claudive.Core.Agent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json.Nodes;
using Claudive.Core.Desktop;
using Claudive.Core.Input;
using Claudive.Core.Safety;
using Claudive.Core.Screen;
using Claudive.Core.Uia;
using WinForms = System.Windows.Forms;

namespace Claudive.Core.Tools;

/// <summary>
/// The tools Claude uses to see and operate the PC. Every tool passes through the safety
/// gate here, so the rules hold whatever the model was told.
/// </summary>
public sealed class PcTools(
    AppSettings settings, InputDriver input, UiaReader uia, WindowManager windows,
    SafetyGate gate, IAgentUi ui, Claudive.Core.Memory.TaskStore tasks, ActionLog log)
{
    /// <summary>Cancelled when the user presses Stop.</summary>
    public Func<CancellationToken> StopToken { get; set; } = () => CancellationToken.None;
    /// <summary>Non-null while acting is on hold (the user took over). The text is given to Claude.</summary>
    public Func<string?> HoldReason { get; set; } = () => null;
    /// <summary>A short line for the on-screen activity list.</summary>
    public event Action<string>? Activity;
    /// <summary>Claude handed over its closing words with its last action, and the action went through.</summary>
    public Action<string>? FinishOffered { get; set; }
    /// <summary>True while Claudive is sending input, false when it stops. Drives the user-first watch.</summary>
    public event Action<bool>? InputActive;

    private readonly object _lock = new();

    // ------------------------------------------------------------ dictation (the user's own words, not Claude's)

    private string _lastDictated = "";
    private nint _dictationWindow;

    /// <summary>
    /// Types the user's dictated words into the app that has the keyboard. Returns why nothing was
    /// typed, or null. The same rules hold as for Claude: not into Claudive itself, not into a
    /// blocked app, not into a password box, and nothing that looks like a card number or a key.
    /// </summary>
    public string? TypeDictation(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (DictationTargetProblem() is { } why) return why;
        if (SafetyGate.SecretReason(text) is { } secret) return secret.Replace("The user must type it.", "Type it yourself.");
        var fg = windows.Foreground();
        // A space between sentences, unless the text starts a new line or goes to a new window.
        string chunk = fg.Handle == _dictationWindow && _lastDictated.Length > 0 && !_lastDictated.EndsWith('\n') ? " " + text : text;
        lock (_lock) input.TypeText(chunk, CancellationToken.None);
        _dictationWindow = fg.Handle;
        _lastDictated = chunk;
        log.Write($"dictation: typed {chunk.Length} characters into [{fg.Process}]");
        return null;
    }

    /// <summary>"send" presses Enter, "newline" Shift+Enter, "undo" removes the last sentence typed.</summary>
    public string? DictationKey(string what)
    {
        if (DictationTargetProblem() is { } why) return why;
        switch (what)
        {
            case "send":
                lock (_lock) input.PressChord(KeyParser.ParseChord("enter"), CancellationToken.None);
                _lastDictated = "";
                log.Write("dictation: pressed Enter");
                return null;
            case "newline":
                lock (_lock) input.PressChord(KeyParser.ParseChord("shift+enter"), CancellationToken.None);
                _lastDictated = "\n";
                return null;
            case "undo":
                if (_lastDictated.Length == 0 || windows.Foreground().Handle != _dictationWindow) return "There is nothing to remove.";
                var back = KeyParser.ParseChord("backspace");
                lock (_lock) for (int i = 0; i < _lastDictated.Length; i++) input.PressChord(back, CancellationToken.None);
                _lastDictated = "";
                return null;
            default:
                return null;
        }
    }

    public void ResetDictation() { _lastDictated = ""; _dictationWindow = 0; }

    private string? DictationTargetProblem()
    {
        windows.ReturnFocusToUserApp(); // speaking to the bar must not leave the keyboard in it
        if (gate.CheckForeground() is { } why) return why.Replace("Click the target app first.", "Click where the text should go.").Replace("The user must handle it.", "Type there yourself.");
        // Asked twice: right after a click, the keyboard may not have reached the box yet.
        if (uia.IsFocusedPasswordField()) return "The cursor is in a password box. Type passwords yourself.";
        Thread.Sleep(80);
        if (uia.IsFocusedPasswordField()) return "The cursor is in a password box. Type passwords yourself.";
        return null;
    }
    private ScreenFrame? _lastFrame;
    private CancellationTokenSource? _actCts;
    private volatile bool _abortedByUser;
    // The process keystrokes are meant for: the one last seen as active, or last clicked. 0 = not known.
    private int _typingTargetPid;
    private bool _focusMovedByKeys;

    public const string TookOverMessage =
        "Paused: the user took over the mouse or keyboard. Do not act any further. Say in a few words that you paused, then wait for the user.";

    /// <summary>Cuts the running act call short because the real user touched the mouse or keyboard.</summary>
    public void AbortInputForUser()
    {
        _abortedByUser = true;
        lock (_lock) { try { _actCts?.Cancel(); } catch (ObjectDisposedException) { } }
    }

    public void RegisterAll(McpServer server)
    {
        server.Register(new McpTool("look",
            "Take a screenshot and list the controls of the active window. Each control has an id (e1, e2, ...) and its centre in screenshot pixels. " +
            "Ids are only valid until the next screenshot. Use \"zoom\" to read small text; a zoomed image is for reading only.",
            Schema("""
            {"type":"object","properties":{
              "screen":{"type":"integer","description":"Monitor number, starting at 1. Default: the monitor with the active window."},
              "elements":{"type":"boolean","description":"Include the controls list. Default true."},
              "zoom":{"type":"array","items":{"type":"number"},"minItems":4,"maxItems":4,"description":"[x1,y1,x2,y2] in screenshot pixels to magnify."}
            }}
            """), LookAsync));

        server.Register(new McpTool("camera",
            "Claudive's own camera and its floating camera window (part of Claudive, not a separate app; the windows tool cannot see it). " +
            "look: a fresh picture from the webcam (camera must be on). off: turn the camera off and close its window. hide / show: hide or show the window, the camera stays on. " +
            "on / keep_on: turn it on (keep_on stays on until turned off); allowed only when the user's own request asks for the camera. " +
            "When the user asks to close, stop, hide or open the camera or its window, do it with this tool at once, then say in a few words what you did.",
            Schema("""{"type":"object","properties":{"action":{"type":"string","enum":["look","off","hide","show","on","keep_on"],"description":"Default look."}}}"""), CameraAsync));

        server.Register(new McpTool("act",
            "Run mouse and keyboard steps in order, then return a fresh screenshot once the screen has settled. Put every step you are sure of into one call. " +
            "Steps: {\"do\":\"click\",\"el\":\"e3\"} or {\"do\":\"click\",\"x\":100,\"y\":200,\"button\":\"left|right|middle\",\"count\":1,\"mods\":\"ctrl\"}; " +
            "{\"do\":\"double_click\",...}; {\"do\":\"right_click\",...}; {\"do\":\"move\",\"x\":..,\"y\":..}; " +
            "{\"do\":\"drag\",\"from\":[x,y],\"to\":[x,y]}; {\"do\":\"scroll\",\"x\":..,\"y\":..,\"dy\":3} (positive dy scrolls down); " +
            "{\"do\":\"type\",\"text\":\"...\"} (goes to the focused control; \\n presses Enter); {\"do\":\"key\",\"keys\":\"ctrl+s\"} (several chords separated by spaces); " +
            "{\"do\":\"set\",\"el\":\"e5\",\"text\":\"...\"} (replace a field's content); {\"do\":\"wait\",\"ms\":500}. " +
            "Coordinates are pixels of the latest full screenshot. A failed step ends the batch.",
            Schema("""
            {"type":"object","required":["steps"],"properties":{
              "steps":{"type":"array","minItems":1,"maxItems":25,"items":{"type":"object","required":["do"],"properties":{
                "do":{"type":"string","enum":["click","double_click","right_click","middle_click","move","drag","scroll","type","key","set","wait"]},
                "el":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},
                "button":{"type":"string"},"count":{"type":"integer"},"mods":{"type":"string"},
                "from":{"type":"array","items":{"type":"number"}},"to":{"type":"array","items":{"type":"number"}},
                "dx":{"type":"integer"},"dy":{"type":"integer"},"text":{"type":"string"},"keys":{"type":"string"},"ms":{"type":"integer"}
              }}},
              "look_after":{"type":"boolean","description":"Return a screenshot afterwards. Default true."},
              "done":{"type":"string","description":"Only for the last step of a task whose outcome is certain once the steps run (typing, key presses, opening an app, or the one listed control the user asked you to click). Your short closing words to the user. If every step goes through, they are shown and the task ends at once, with no further turn. Leave it out when you need to see the result first."}
            }}
            """), (a, ct) => WithFinish(a, ct, ActAsync)));

        server.Register(new McpTool("open",
            "Open an app by name. If it is already running, also when minimized, its window is brought to the front instead of starting another one (set \"new\" when the user asks for a new or another window). Say the name as heard (\"notepad\", \"chrome\", \"whatsapp\"): misheard or partial names are matched to the closest installed app, and \"browser\" is the default browser. Also opens a web address, a settings page (\"ms-settings:display\") or a file or folder path. Returns a screenshot. " +
            "\"then\" takes type, key and wait steps (as in act) that run once the new window is in front, saving a separate act call: " +
            "for example open notepad with then [{\"do\":\"type\",\"text\":\"hello\"}]. Typing as the first step runs only if the place with the cursor is empty; editors that reopen earlier documents (Notepad) need a key step such as ctrl+n first.",
            Schema("""
            {"type":"object","required":["target"],"properties":{
              "target":{"type":"string"},
              "args":{"type":"string","description":"Optional arguments, for example a file to open with the app."},
              "new":{"type":"boolean","description":"True only when the user asks for a new or another window of an app that may already be open."},
              "account":{"type":"string","description":"An email address. Opens Chrome as the profile signed in with it, and Google pages (Gmail) as that account. Use it for a task's Send from account."},
              "then":{"type":"array","maxItems":25,"description":"Optional type, key and wait steps to run in the new window.","items":{"type":"object","required":["do"],"properties":{
                "do":{"type":"string","enum":["type","key","wait"]},"text":{"type":"string"},"keys":{"type":"string"},"ms":{"type":"integer"}
              }}},
              "done":{"type":"string","description":"Only for the last step of a task whose outcome is certain once the steps run (typing, key presses, opening an app, or the one listed control the user asked you to click). Your short closing words to the user. If every step goes through, they are shown and the task ends at once, with no further turn. Leave it out when you need to see the result first."}
            }}
            """), (a, ct) => WithFinish(a, ct, OpenAsync)));

        server.Register(new McpTool("wait",
            "Wait on this PC until something happens, then return a fresh screenshot. You are not called in between, so this is faster than looking again and again. " +
            "until: settled (the screen stops changing, such as a page that finished loading); change (the screen, or \"area\", changes); " +
            "text (this text shows in the window in front or in any window title); text_gone; window (a window whose title or app name holds this text is open); window_gone. " +
            "It ends early when the user stops.",
            Schema("""
            {"type":"object","required":["until"],"properties":{
              "until":{"type":"string","enum":["settled","change","text","text_gone","window","window_gone"]},
              "text":{"type":"string","description":"For text, text_gone, window and window_gone."},
              "area":{"type":"array","items":{"type":"number"},"minItems":4,"maxItems":4,"description":"[x1,y1,x2,y2] in screenshot pixels, for change. Default: the whole screen."},
              "seconds":{"type":"number","description":"Longest wait. Default 15, at most 60."}
            }}
            """), WaitAsync));

        server.Register(new McpTool("watch",
            "Keep watching in the background after your turn ends, and tell the user when something happens, for example \"tell me when the download finishes\". " +
            "Same conditions as wait, except settled. Text is looked for in the window in front now and in window titles. When it happens, \"message\" is shown and read to the user; you are not called. " +
            "One watch at a time: a new one replaces the old. It ends after \"minutes\" or when the user says stop. After starting it, end your turn with a few words saying what you watch for.",
            Schema("""
            {"type":"object","required":["until","message"],"properties":{
              "until":{"type":"string","enum":["change","text","text_gone","window","window_gone"]},
              "text":{"type":"string"},
              "area":{"type":"array","items":{"type":"number"},"minItems":4,"maxItems":4,"description":"[x1,y1,x2,y2] in screenshot pixels, for change."},
              "minutes":{"type":"number","description":"How long to keep watching. Default 30, at most 60."},
              "message":{"type":"string","description":"What to tell the user when it happens, for example: Your download has finished."}
            }}
            """), WatchAsync));

        server.Register(new McpTool("windows",
            "List or arrange top-level windows. Actions: list, focus, minimize, maximize, restore, close, move. " +
            "\"window\" is an id from the list (w2) or part of a title or app name. move takes x, y, width, height in screenshot pixels.",
            Schema("""
            {"type":"object","required":["action"],"properties":{
              "action":{"type":"string","enum":["list","focus","minimize","maximize","restore","close","move"]},
              "window":{"type":"string"},
              "x":{"type":"number"},"y":{"type":"number"},"width":{"type":"number"},"height":{"type":"number"}
            }}
            """), WindowsAsync));

        server.Register(new McpTool("clipboard",
            "Read or set the clipboard text. Reading asks the user first, since the clipboard can hold private data.",
            Schema("""
            {"type":"object","required":["action"],"properties":{
              "action":{"type":"string","enum":["get","set"]},
              "text":{"type":"string"}
            }}
            """), ClipboardAsync));

        server.Register(new McpTool("annotate",
            "Draw on the screen to show the user something, without clicking. Shapes: " +
            "{\"type\":\"circle\",\"x\":..,\"y\":..,\"r\":30} or {\"type\":\"circle\",\"el\":\"e4\"}; {\"type\":\"box\",\"x\":..,\"y\":..,\"w\":..,\"h\":..} or with \"el\"; " +
            "{\"type\":\"arrow\",\"from\":[x,y],\"to\":[x,y]}; {\"type\":\"label\",\"x\":..,\"y\":..,\"text\":\"...\"}; {\"type\":\"highlight\",...} like box; " +
            "{\"type\":\"underline\",...} like box, a line under it; {\"type\":\"number\",\"x\":..,\"y\":..,\"text\":\"2\"} or with \"el\", a numbered badge for steps. " +
            "Any shape may carry \"text\" and \"color\" (orange, red, green, blue, yellow); leave color out to use the user's chosen color. " +
            "Each drawing gets an × the user can click to remove it. Coordinates are screenshot pixels.",
            Schema("""
            {"type":"object","required":["shapes"],"properties":{
              "shapes":{"type":"array","items":{"type":"object","required":["type"],"properties":{
                "type":{"type":"string","enum":["circle","box","arrow","label","highlight","underline","number"]},
                "el":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},"w":{"type":"number"},"h":{"type":"number"},"r":{"type":"number"},
                "from":{"type":"array","items":{"type":"number"}},"to":{"type":"array","items":{"type":"number"}},
                "text":{"type":"string"},"color":{"type":"string"}
              }}},
              "seconds":{"type":"number","description":"How long the shapes stay. Leave it out to use the user's setting."},
              "clear":{"type":"boolean","description":"Remove earlier shapes first. Default true."}
            }}
            """), AnnotateAsync));

        server.Register(new McpTool("say",
            "Show a short caption to the user on screen (and read it aloud if voice replies are on). Use it for progress on long tasks and for teaching steps. Keep it to one short sentence.",
            Schema("""
            {"type":"object","required":["text"],"properties":{
              "text":{"type":"string"},
              "speak":{"type":"boolean","description":"Read it aloud when voice replies are on. Default true."}
            }}
            """), SayAsync));

        server.Register(new McpTool("confirm",
            "Ask the user to allow a step before you do it. Required before anything that sends, posts, submits, deletes, buys, pays, installs, or cannot be undone. Returns allowed or denied. " +
            "Depending on the user's settings, a send may get a short countdown instead of a question; treat its result the same way.",
            Schema("""
            {"type":"object","required":["question","kind"],"properties":{
              "question":{"type":"string","description":"One short line saying what will happen, for example: Send \"You won 20 ringgit!\" to Alma on WhatsApp?"},
              "kind":{"type":"string","enum":["send","delete","buy","install","other"],"description":"send: a message, email, post, form or reply. delete: deleting or removing. buy: paying, buying, ordering, transferring. install: installing, uninstalling, restarting. other: anything else."}
            }}
            """), ConfirmAsync));

        server.Register(new McpTool("task",
            "The user's saved tasks (Settings > Brain > Tasks). Actions: list; get (by name); save (a new task, or an update when id is given; " +
            "fill in every field you know from the conversation and the screen); note (add a dated line to what happened so far, after you run a task); delete. " +
            "A task is a follow-up with one contact on one platform, or plain steps.",
            Schema("""
            {"type":"object","required":["action"],"properties":{
              "action":{"type":"string","enum":["list","get","save","note","delete"]},
              "id":{"type":"string"},
              "name":{"type":"string","description":"Short, like the user said it: Follow up on Tabby Migration."},
              "triggers":{"type":"array","items":{"type":"string"},"description":"Phrases the user will say to start it. Include the name as said."},
              "platform":{"type":"string","enum":["whatsapp","telegram","gmail","outlook","other",""]},
              "contact":{"type":"string","description":"One person or group, and how to find them: the chat name, phone number or email address."},
              "send_from":{"type":"string","description":"The user's own email account to send from, when it is an email task."},
              "why":{"type":"string","description":"The goal, in one sentence."},
              "so_far":{"type":"string","description":"A short dated brief of what has happened: what was sent, what they replied, what is still open."},
              "steps":{"type":"string","description":"Extra steps or notes, as plain instructions."},
              "line":{"type":"string","description":"For note: one short line about this run, for example: Sent a reminder about the migration date."}
            }}
            """), TaskAsync));
    }

    private static JsonObject Schema(string json) => (JsonObject)JsonNode.Parse(json)!;

    private bool CanAct(out ToolResult refusal)
    {
        refusal = null!;
        if (settings.WorkMode != "do")
        {
            refusal = ToolResult.Error($"The mode is \"{settings.WorkMode}\", so acting is off. Use annotate and say to guide the user, or tell them to switch to Do mode.");
            return false;
        }
        if (HoldReason() is { } why) { refusal = ToolResult.Error(why); return false; }
        return true;
    }

    // ------------------------------------------------------------------ look

    private ScreenFrame FrameFor(int? screenNumber)
    {
        var monitors = ScreenCapture.MonitorBounds();
        int index;
        if (screenNumber is int n) index = Math.Clamp(n - 1, 0, monitors.Count - 1);
        else
        {
            var fg = windows.Foreground();
            index = 0;
            if (fg.Handle != 0 && !windows.IsOwnWindow(fg.Handle))
            {
                var b = WindowManager.BoundsOf(fg.Handle);
                var centre = new Point(b.Left + b.Width / 2, b.Top + b.Height / 2);
                int found = monitors.ToList().FindIndex(m => m.Contains(centre));
                if (found >= 0) index = found;
            }
            else if (_lastFrame is { } last && last.Index < monitors.Count) index = last.Index;
        }
        return ScreenFrame.Create(index, monitors[index], settings.ScreenshotMaxEdge);
    }

    /// <summary>Captures the screen and describes it. Also used to attach a view to each user request.</summary>
    public Observation Observe(int? screenNumber = null, bool withElements = true)
    {
        var observeClock = System.Diagnostics.Stopwatch.StartNew();
        var frame = FrameFor(screenNumber);
        _lastFrame = frame;
        int monitorCount = ScreenCapture.MonitorBounds().Count;

        byte[] jpeg;
        using (OwnWindows.HideForCapture())
        using (var bmp = ScreenCapture.Capture(frame))
        {
            ScreenCapture.Blackout(bmp, gate.BlockedWindowRects().Select(frame.ToImage));
            jpeg = ScreenCapture.ToJpeg(bmp, settings.JpegQuality);
        }
        Claudive.Core.Brain.TimingTrace.Write($"look: screenshot {observeClock.ElapsedMilliseconds} ms");

        var sb = new StringBuilder();
        sb.Append($"Screen {frame.Index + 1} of {monitorCount}. Image {frame.ImageWidth}x{frame.ImageHeight} px; coordinates are image pixels.");
        var fg = windows.Foreground();
        bool fgUsable = fg.Handle != 0 && !windows.IsOwnWindow(fg.Handle) && !gate.IsBlocked(fg.Process);
        if (fg.Handle != 0 && !windows.IsOwnWindow(fg.Handle)) { _typingTargetPid = fg.Pid; _focusMovedByKeys = false; }
        if (fg.Handle != 0 && !windows.IsOwnWindow(fg.Handle))
            sb.Append($"\nActive window: \"{Trim(fg.Title, 70)}\" [{fg.Process}]");
        else
            sb.Append("\nActive window: none of the user's apps (Claudive's own bar has the keyboard). The window list below runs from front to back.");
        var (cx, cy) = input.CursorPosition();
        if (frame.Bounds.Contains(cx, cy))
        {
            var c = frame.ToImage(cx, cy);
            sb.Append($"\nMouse at ({c.X},{c.Y}).");
        }

        var open = windows.List();
        if (open.Count > 0)
            sb.Append("\nWindows: " + string.Join("; ", open.Take(10).Select(w => $"{w.Id} \"{Trim(w.Title, 40)}\" [{w.Process}]{(w.Minimized ? " (minimized)" : "")}")));

        Claudive.Core.Brain.TimingTrace.Write($"look: windows listed at {observeClock.ElapsedMilliseconds} ms");
        if (withElements && fgUsable && settings.MaxElements > 0)
        {
            var elements = uia.ReadWindow(fg.Handle, frame.Bounds, settings.MaxElements, 1500, out bool timedOut);
            Claudive.Core.Brain.TimingTrace.Write($"look: {elements.Count} controls of [{fg.Process}] read at {observeClock.ElapsedMilliseconds} ms{(timedOut ? " (timed out)" : "")}");
            if (timedOut) sb.Append("\nControls: not available right now (the window is slow to answer). Use coordinates.");
            else if (elements.Count == 0) sb.Append("\nControls: none reported by this window. Use coordinates.");
            else
            {
                sb.Append("\nControls of the active window (id role \"name\" @ x,y):");
                foreach (var e in elements)
                {
                    var c = frame.ToImage(e.Center.X, e.Center.Y);
                    sb.Append($"\n{e.Id} {e.Role} \"{e.Name}\" @ {c.X},{c.Y}{(e.IsPassword ? " (password)" : "")}");
                }
            }
        }
        else if (fg.Handle != 0 && gate.IsBlocked(fg.Process))
        {
            sb.Append("\nThe active app is on the blocked list. Its window is painted over and it cannot be operated.");
        }

        return new Observation(sb.ToString(), jpeg, frame, fg.Handle);
    }

    /// <summary>Claudive's camera (Settings > Brain > Camera). Null in tests without one.</summary>
    public Claudive.Core.Camera.CameraHub? Camera { get; init; }

    /// <summary>The user's request being worked on, so the camera turns on only when they asked for it.</summary>
    public Func<string>? UserRequest { get; init; }

    private static readonly System.Text.RegularExpressions.Regex CameraWords =
        new(@"\b(camera|cam|webcam|web cam|camra|camara|see me|look at me|holding|in my hands?|show you)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private async Task<ToolResult> CameraAsync(JsonObject args, CancellationToken ct)
    {
        if (Camera == null) return ToolResult.Error("This copy of Claudive has no camera.");
        string action = JsonUtil.Str(args["action"]) ?? "look";
        var hub = Camera;
        switch (action)
        {
            case "off":
                if (!hub.IsOn) return ToolResult.Text("The camera was already off.");
                await hub.TurnOffAsync("turned off by Claude").ConfigureAwait(false);
                Activity?.Invoke("camera off");
                return ToolResult.Text("The camera is off and its window is closed.");
            case "hide":
            case "show":
                if (!hub.IsOn) return ToolResult.Text("The camera is off, so there is no window to " + action + ".");
                hub.SetWindow(action == "show");
                Activity?.Invoke("camera window " + (action == "show" ? "shown" : "hidden"));
                return ToolResult.Text(action == "show" ? "The camera window is shown." : "The camera window is hidden; the camera is still on.");
            case "on":
            case "keep_on":
                if (!CameraWords.IsMatch(UserRequest?.Invoke() ?? ""))
                    return ToolResult.Error("The camera turns on only when the user asks for it in this request. Ask them first.");
                if (!await hub.OpenAsync(keepOn: action == "keep_on", ct).ConfigureAwait(false))
                    return ToolResult.Error(hub.Problem ?? "The camera did not start.");
                Activity?.Invoke(action == "keep_on" ? "camera on, kept on" : "camera on");
                return ToolResult.Text(action == "keep_on" ? "The camera is on and stays on until it is turned off."
                                                           : $"The camera is on. It turns off after {settings.CameraOffSeconds} s unused.");
        }
        if (!hub.IsOn)
            return ToolResult.Error("The camera is off. If the user asked you to look at something they hold, turn it on with action on.");
        var cam = hub;
        var jpeg = await cam.PictureAsync(openIfOff: false, ct).ConfigureAwait(false);
        if (jpeg == null) return ToolResult.Error(cam.Problem ?? "The camera sent no picture.");
        Activity?.Invoke("camera picture");
        return ToolResult.Text("The user's webcam, now. This is the real view, not mirrored.").AddJpeg(jpeg);
    }

    private Task<ToolResult> LookAsync(JsonObject args, CancellationToken ct)
    {
        StopToken().ThrowIfCancellationRequested();
        if (JsonUtil.Numbers(args["zoom"], 4) is { } z)
        {
            var frame = _lastFrame ?? FrameFor(JsonUtil.Int(args["screen"]));
            var rect = frame.ToPhysicalRect(z[0], z[1], z[2], z[3]);
            // Small areas are enlarged up to 2x so fine print can be read.
            double scale = Math.Min(2.0, (double)settings.ScreenshotMaxEdge / Math.Max(rect.Width, rect.Height));
            var size = new Size(Math.Max(1, (int)(rect.Width * scale)), Math.Max(1, (int)(rect.Height * scale)));
            using var shield = OwnWindows.HideForCapture();
            using var bmp = ScreenCapture.CaptureScaled(rect, size);
            var zoomFrame = new ScreenFrame(frame.Index, rect.Left, rect.Top, rect.Width, rect.Height, scale);
            ScreenCapture.Blackout(bmp, gate.BlockedWindowRects().Select(zoomFrame.ToImage));
            Activity?.Invoke("zoom in");
            return Task.FromResult(ToolResult.Text(
                    $"Zoomed view of ({z[0]:0},{z[1]:0})-({z[2]:0},{z[3]:0}). For reading only: click coordinates still refer to the full screenshot.")
                .AddJpeg(ScreenCapture.ToJpeg(bmp, settings.JpegQuality)));
        }

        var obs = Observe(JsonUtil.Int(args["screen"]), JsonUtil.Bool(args["elements"]) ?? true);
        Activity?.Invoke("look at the screen");
        return Task.FromResult(ToolResult.Text(obs.Text).AddJpeg(obs.Jpeg));
    }

    // ------------------------------------------------------------------- act

    private async Task<ToolResult> ActAsync(JsonObject args, CancellationToken httpCt)
    {
        if (!CanAct(out var refusal)) return refusal;

        List<ActStep> steps;
        try { steps = ActStep.ParseAll(args["steps"]); }
        catch (FormatException ex) { return ToolResult.Error(ex.Message); }

        bool lookAfter = JsonUtil.Bool(args["look_after"]) ?? true;
        var frame = _lastFrame ?? FrameFor(null);
        var done = new List<string>();
        string? failure = null;
        bool cancelled = false;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(StopToken(), httpCt);
        lock (_lock) _actCts = cts;
        _abortedByUser = false;
        input.MoveDurationMs = settings.CursorMoveMs;
        input.TypePauseMs = settings.Speed.TypePauseMs;
        var before = lookAfter ? Snapshot(frame.Bounds) : null;

        windows.ReturnFocusToUserApp();
        InputActive?.Invoke(true);
        try
        {
            await Task.Run(async () =>
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    string? error = await RunStepAsync(steps[i], frame, cts.Token).ConfigureAwait(false);
                    if (error != null)
                    {
                        failure = $"Step {i + 1} ({steps[i].Describe()}) was not done: {error}";
                        break;
                    }
                    done.Add(steps[i].Describe());
                    await Task.Delay(40, cts.Token).ConfigureAwait(false);
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            input.ReleaseAll();
        }
        finally
        {
            InputActive?.Invoke(false);
            lock (_lock) _actCts = null;
        }

        if (done.Count > 0)
        {
            string line = string.Join(", ", done);
            Activity?.Invoke(line);
            log.Write("act: " + line);
        }

        if (cancelled)
        {
            if (_abortedByUser) { log.Write("paused: user took over"); return ToolResult.Error(TookOverMessage); }
            throw new OperationCanceledException();
        }

        var result = new ToolResult { IsError = failure != null };
        var summary = new StringBuilder();
        if (done.Count > 0) summary.Append("Done: ").Append(string.Join("; ", done)).Append('.');
        if (failure != null) summary.Append(summary.Length > 0 ? "\n" : "").Append(failure);

        if (lookAfter)
        {
            try { await ScreenCapture.WaitForSettleAsync(frame.Bounds, settings.Speed.SettleMinMs, settings.Speed.SettleMaxMs, StopToken()).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            string changes = before != null ? DescribeChanges(before, frame) : "";
            var obs = Observe(frame.Index + 1);
            if (changes.Length > 0) summary.Append('\n').Append(changes);
            summary.Append("\n\nScreen now:\n").Append(obs.Text);
            result.AddText(summary.ToString()).AddJpeg(obs.Jpeg);
        }
        else
        {
            result.AddText(summary.ToString());
        }
        return result;
    }

    /// <summary>Runs one step. Returns null on success, or the reason it was not done.</summary>
    private async Task<string?> RunStepAsync(ActStep step, ScreenFrame frame, CancellationToken ct)
    {
        UiElementInfo? el = null;
        Point? point = null;
        if (step.Element != null)
        {
            el = uia.Get(step.Element);
            if (el == null) return $"{step.Element} is not in the latest controls list. Call look again.";
            point = el.Center;
        }
        else if (step.X is double x && step.Y is double y)
        {
            point = frame.ToPhysical(x, y);
        }

        switch (step.Kind)
        {
            case StepKind.Click:
            {
                var p = point!.Value;
                // A plain click on a listed control goes to the control itself, without the mouse.
                nint owner = el != null && step.Button == MouseButton.Left && step.Count == 1 && step.Modifiers.Count == 0 && CanPressDirectly(el.Role) ? uia.WindowOfIds : 0;
                if ((owner != 0 ? gate.CheckWindow(owner) : gate.CheckPoint(p.X, p.Y)) is { } why) return why;
                if (el != null && settings.ConfirmRiskyActions && SafetyGate.IsRiskyLabel(el.Name)
                    && !UseRecentAllow(ConfirmPolicy.OfLabel(el.Name))
                    && !await AskUserAsync($"Click \"{el.Name}\"?", ct, ConfirmPolicy.OfLabel(el.Name)).ConfigureAwait(false))
                    return "the user did not allow it. Do not try another way.";
                if (owner != 0)
                {
                    if (Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT) != owner) { windows.Focus(owner); await Task.Delay(150, ct).ConfigureAwait(false); }
                    if (settings.ActionSpeed == "deliberate") input.MoveTo(p.X, p.Y, ct); // so the user can follow
                    var pressed = await uia.PressAsync(step.Element!, PressTimeoutMs, ct).ConfigureAwait(false);
                    Claudive.Core.Brain.TimingTrace.Write($"direct press: {pressed}");
                    if (pressed == PressResult.Changed) return $"{step.Element} changed or is turned off now, so it was not pressed. Call look again.";
                    if (pressed != PressResult.NotSupported)
                    {
                        input.ShowPressed(p.X, p.Y);
                        Native.GetWindowThreadProcessId(owner, out uint ownerPid);
                        if (ownerPid != 0) { _typingTargetPid = (int)ownerPid; _focusMovedByKeys = false; }
                        return null;
                    }
                    if (gate.CheckPoint(p.X, p.Y) is { } covered) return covered;
                }
                var target = windows.WindowAt(p.X, p.Y);
                int clickedPid = target.Pid;
                // Many apps (CapCut, Electron and Chromium-based ones) use the first click on a window
                // that is not in front only to come to the front, so the button never gets it. Bring
                // that window forward first, unless it is one of Claudive's own.
                if (target.Handle != 0 && !windows.IsOwnWindow(target.Handle) && Native.GetForegroundWindow() is var fgNow
                    && Native.GetAncestor(fgNow, Native.GA_ROOT) != target.Handle)
                {
                    windows.Focus(target.Handle);
                    await Task.Delay(150, ct).ConfigureAwait(false);
                }
                input.Click(p.X, p.Y, step.Button, step.Count, step.Modifiers, ct);
                if (clickedPid != 0) { _typingTargetPid = clickedPid; _focusMovedByKeys = false; }
                return null;
            }
            case StepKind.Move:
                input.MoveTo(point!.Value.X, point.Value.Y, ct);
                return null;
            case StepKind.Drag:
            {
                var from = frame.ToPhysical(step.X!.Value, step.Y!.Value);
                var to = frame.ToPhysical(step.X2!.Value, step.Y2!.Value);
                if ((gate.CheckPoint(from.X, from.Y) ?? gate.CheckPoint(to.X, to.Y)) is { } why) return why;
                input.Drag(from.X, from.Y, to.X, to.Y, ct);
                return null;
            }
            case StepKind.Scroll:
            {
                var p = point!.Value;
                if (gate.CheckPoint(p.X, p.Y) is { } why) return why;
                input.Scroll(p.X, p.Y, step.Dx, step.Dy, ct);
                return null;
            }
            case StepKind.Type:
            {
                if (gate.CheckForeground() is { } why) return why;
                if (SafetyGate.SecretReason(step.Text) is { } secret) return secret;
                if (await CheckTypingTargetAsync(ct).ConfigureAwait(false) is { } drift) return drift;
                if (uia.IsFocusedPasswordField()) return "the focused field is a password box. Ask the user to type it.";
                input.TypeText(step.Text ?? "", ct);
                return null;
            }
            case StepKind.Key:
            {
                foreach (var chord in step.Chords)
                {
                    if (KeyParser.BlockedReason(chord) is { } blocked) return blocked;
                    if (gate.CheckForeground() is { } why) return why;
                    bool switchesWindow = SwitchesWindow(chord);
                    if (!switchesWindow && await CheckTypingTargetAsync(ct).ConfigureAwait(false) is { } drift) return drift;
                    if (settings.ConfirmRiskyActions && SafetyGate.RiskyChordQuestion(chord) is { } question
                        && !await AskUserAsync(question, ct).ConfigureAwait(false))
                        return "the user did not allow it. Do not try another way.";
                    input.PressChord(chord, ct);
                    if (switchesWindow) _focusMovedByKeys = true;
                }
                return null;
            }
            case StepKind.Set:
            {
                if (el!.IsPassword) return "that field is a password box. Ask the user to type it.";
                if (SafetyGate.SecretReason(step.Text) is { } secret) return secret;
                var p = el.Center;
                if (gate.CheckPoint(p.X, p.Y) is { } why) return why;
                if (uia.TrySetValue(step.Element!, step.Text ?? "")) return null;
                // No Value pattern: click the field, select all, type over it.
                int fieldPid = windows.WindowAt(p.X, p.Y).Pid;
                input.Click(p.X, p.Y, MouseButton.Left, 1, [], ct);
                if (fieldPid != 0) { _typingTargetPid = fieldPid; _focusMovedByKeys = false; }
                await Task.Delay(60, ct).ConfigureAwait(false);
                if (await CheckTypingTargetAsync(ct).ConfigureAwait(false) is { } drift) return drift;
                input.PressChord(KeyParser.ParseChord("ctrl+a"), ct);
                input.TypeText(step.Text ?? "", ct);
                return null;
            }
            case StepKind.Wait:
                await Task.Delay(step.Ms, ct).ConfigureAwait(false);
                return null;
            default:
                return "unknown step.";
        }
    }

    // A press that takes longer than this was handed over, but the app holds the call, as when it opened a pop-up.
    private const int PressTimeoutMs = 600;

    private static bool CanPressDirectly(string role) =>
        role is "Button" or "SplitButton" or "Hyperlink" or "MenuItem" or "CheckBox" or "RadioButton" or "TabItem";

    /// <summary>Win+key, Alt+Tab, Alt+Esc and Ctrl+Esc move to another window on purpose.</summary>
    private static bool SwitchesWindow(KeyChord chord) =>
        chord.HasModifier(KeyParser.VK_LWIN) || chord.Key == KeyParser.VK_LWIN
        || (chord.HasModifier(KeyParser.VK_MENU) && chord.Key is KeyParser.VK_TAB or KeyParser.VK_ESCAPE)
        || (chord.HasModifier(KeyParser.VK_CONTROL) && chord.Key == KeyParser.VK_ESCAPE);

    /// <summary>
    /// Keystrokes go to whichever window is active, so this checks that the active window still
    /// belongs to the app Claude last saw as active or last clicked. A pop-up from another app, or
    /// a click that did not take, would otherwise get the text. Returns the reason to stop, or null.
    /// </summary>
    private async Task<string?> CheckTypingTargetAsync(CancellationToken ct)
    {
        if (_focusMovedByKeys)
        {
            // Claude switched windows with the keyboard. Give the new window a moment, then accept it.
            await Task.Delay(350, ct).ConfigureAwait(false);
            var now = windows.Foreground();
            if (now.Handle != 0 && !windows.IsOwnWindow(now.Handle)) _typingTargetPid = now.Pid;
            _focusMovedByKeys = false;
            return gate.CheckForeground();
        }

        // A clicked window can take a moment to become the active one.
        var fg = windows.Foreground();
        for (int i = 0; i < 6 && _typingTargetPid != 0 && fg.Pid != _typingTargetPid; i++)
        {
            await Task.Delay(50, ct).ConfigureAwait(false);
            fg = windows.Foreground();
        }
        if (_typingTargetPid == 0 || fg.Handle == 0)
        {
            if (fg.Handle != 0) _typingTargetPid = fg.Pid;
            return null;
        }
        if (fg.Pid == _typingTargetPid) return null;
        return $"the active window is now \"{Trim(fg.Title, 50)}\" [{fg.Process}], not the app that was last seen or clicked, so nothing was typed. Call look, then go on.";
    }

    // The last step the user allowed, so the button that carries it out is not asked about a second time.
    private (RiskKind Kind, DateTime At)? _recentAllow;

    /// <summary>True, once, when the user allowed a step of this kind in the last 30 seconds.</summary>
    private bool UseRecentAllow(RiskKind kind)
    {
        if (_recentAllow is not { } r || r.Kind != kind || kind == RiskKind.Other || DateTime.UtcNow - r.At > TimeSpan.FromSeconds(30)) return false;
        _recentAllow = null;
        log.Write("confirm: already allowed a moment ago");
        return true;
    }

    /// <summary>
    /// Asks the user, with the confirm window or, for a send when the user chose it, a countdown.
    /// The user-first watch is off meanwhile, since the user answers with the mouse.
    /// </summary>
    private async Task<bool> AskUserAsync(string question, CancellationToken ct, RiskKind kind = RiskKind.Other, bool duringAct = true)
    {
        if (duringAct) InputActive?.Invoke(false);
        try
        {
            bool countdown = ConfirmPolicy.UseCountdown(settings, kind);
            log.Write((countdown ? "countdown shown: " : "confirm asked: ") + question);
            bool ok = countdown
                ? await ui.CountdownAsync(question, settings.CountdownSeconds, ct).ConfigureAwait(false)
                : await ui.ConfirmAsync(question, ct).ConfigureAwait(false);
            log.Write(ok ? (countdown ? "countdown: went ahead" : "confirm: allowed") : (countdown ? "countdown: stopped" : "confirm: denied"));
            if (ok) { windows.ReturnFocusToUserApp(); _recentAllow = (kind, DateTime.UtcNow); }
            return ok;
        }
        finally
        {
            if (duringAct) InputActive?.Invoke(true);
        }
    }

    /// <summary>
    /// Runs act or open. When Claude put its closing words in "done" and every step went through,
    /// they are handed to the orchestrator, which ends the task without another Claude call. Then no
    /// screenshot is needed afterwards, since nobody will read it.
    /// </summary>
    private async Task<ToolResult> WithFinish(JsonObject args, CancellationToken ct, Func<JsonObject, CancellationToken, Task<ToolResult>> run)
    {
        string? done = JsonUtil.Str(args["done"])?.Trim();
        if (string.IsNullOrEmpty(done)) return await run(args, ct).ConfigureAwait(false);
        if (args.ContainsKey("steps")) args["look_after"] = false;
        var result = await run(args, ct).ConfigureAwait(false);
        if (!result.IsError && !result.Unfinished && HoldReason() == null && !ct.IsCancellationRequested && !StopToken().IsCancellationRequested)
            FinishOffered?.Invoke(done);
        return result;
    }

    // ------------------------------------------------------------ other tools

    private string? _openNote;

    private async Task<ToolResult> OpenAsync(JsonObject args, CancellationToken ct)
    {
        _openNote = null;
        var result = await OpenCoreAsync(args, ct).ConfigureAwait(false);
        return _openNote != null && !result.IsError ? result.PrependText(_openNote) : result;
    }

    private async Task<ToolResult> OpenCoreAsync(JsonObject args, CancellationToken ct)
    {
        if (!CanAct(out var refusal)) return refusal;
        string target = (JsonUtil.Str(args["target"]) ?? "").Trim().Trim('"');
        string? arguments = JsonUtil.Str(args["args"]);
        if (SafetyGate.CheckOpenTarget(target, arguments) is { } why) return ToolResult.Error(why);

        // Steps to run in the new window, checked before anything starts.
        JsonArray? then = args["then"] as JsonArray;
        if (then is { Count: > 0 })
        {
            try
            {
                var parsed = ActStep.ParseAll(then);
                if (parsed.FirstOrDefault(s => s.Kind is not (StepKind.Type or StepKind.Key or StepKind.Wait)) is { } bad)
                    return ToolResult.Error($"\"then\" takes only type, key and wait steps, not \"{bad.Describe()}\". Use act after open for that.");
            }
            catch (FormatException ex) { return ToolResult.Error("then: " + ex.Message); }
        }
        var before = windows.Foreground();
        var (startFile, startArgs, startLabel, guessNote) = ResolveOpen(target, arguments);
        _openNote = guessNote;
        if (JsonUtil.Str(args["account"]) is { Length: > 3 } account && account.Contains('@'))
        {
            // Chrome as the profile signed in with this account; Gmail as this account.
            if (ChromeProfiles.ChromePath() is not { } chrome) return ToolResult.Error("Chrome is not installed, so the account cannot be picked by profile. Open the browser and check the account shown before sending.");
            string url = target.Contains("://") ? target : target.Contains("gmail", StringComparison.OrdinalIgnoreCase) ? "https://mail.google.com/mail/" : target;
            url = ChromeProfiles.WithAccount(url, account);
            var profile = ChromeProfiles.ForEmail(account);
            startFile = chrome;
            startArgs = (profile != null ? $"--profile-directory=\"{profile.Folder}\" " : "") + (url.Contains("://") ? $"\"{url}\"" : "");
            startLabel = "Chrome";
            _openNote = profile != null
                ? $"Opened Chrome as the profile \"{profile.Name}\", which is signed in as {account}."
                : $"No Chrome profile is signed in as {account} as its main account, so Chrome opened in the last used profile with that account asked for. Check the account shown on screen; if it is not {account}, stop and ask the user to sign in to it in Chrome.";
        }

        // An app that is already running is shown, not started again.
        WindowInfo? running = null;
        if (!(JsonUtil.Bool(args["new"]) ?? false))
        {
            running = ShowRunning(startFile, startArgs, out var blocked);
            if (blocked != null) return ToolResult.Error(blocked);
        }
        bool reused = running != null;
        // The name asked for passed the check above, but it may stand for a program that does not ("terminal" is wt).
        if (!reused && SafetyGate.CheckOpenTarget(startFile, null) is { } refused) return ToolResult.Error(refused);
        if (!reused) try
        {
            using var p = Process.Start(new ProcessStartInfo(startFile) { UseShellExecute = true, Arguments = startArgs });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or System.IO.FileNotFoundException)
        {
            return ToolResult.Error($"Could not start \"{target}\": {ex.Message} Try the Start menu instead: press the win key, type the name, press enter.");
        }

        string started = reused ? $"\"{target}\" was already open, so its window was brought to the front." : $"Started \"{target}\".";
        Activity?.Invoke((reused ? "switch to " : "open ") + Trim(startLabel, 50));
        log.Write((reused ? "open, already running: " : "open: ") + Trim(target, 120) + (startLabel != target ? " -> " + startLabel : ""));
        if (then is { Count: > 0 })
        {
            // Wait for a new window of another app to come to the front, then type into it.
            var fg = reused ? windows.Foreground() : (await WaitForOpenedAsync(before, target, startLabel, 8000, sameWindowCounts: false).ConfigureAwait(false)).Front;
            if (running != null ? fg.Pid != running.Pid : fg.Handle == 0 || fg.Handle == before.Handle || windows.IsOwnWindow(fg.Handle))
            {
                var o = Observe();
                return Left($"{started} But {(reused ? "another window is in front now" : "no new window came to the front within 8 seconds")}, so the \"then\" steps were not run. Look and go on.\n\nScreen now:\n{o.Text}").AddJpeg(o.Jpeg);
            }
            // Give the new window a moment to put the cursor in its text area.
            await ScreenCapture.WaitForSettleAsync((_lastFrame ?? FrameFor(null)).Bounds, 250, 1500, StopToken()).ConfigureAwait(false);
            _typingTargetPid = windows.Foreground().Pid;
            _focusMovedByKeys = false;
            // Typing straight away is only safe into an empty place. Apps such as Notepad reopen earlier
            // documents, and the text would land in one of them.
            var steps = ActStep.ParseAll(then);
            // A window that was open before holds the user's own work, and the cursor may be anywhere in it.
            // Key presses go there only when they first open a new place to type.
            if (reused && (SafetyGate.CheckOpenTarget(startFile, null) != null
                || steps.FirstOrDefault(s => s.Kind != StepKind.Wait) is { Kind: StepKind.Key } first && !OpensNewPlace(first.Text, fg.Process)))
            {
                var o = Observe();
                return Left($"{started} The \"then\" steps were not run, since this window was in use before and it is not known where the keys would land. " +
                    "Look at the screen and go on with act, for example with a new document (ctrl+n) or tab (ctrl+t) first.\n\nScreen now:\n" + o.Text).AddJpeg(o.Jpeg);
            }
            if (steps.FirstOrDefault(s => s.Kind != StepKind.Wait) is { Kind: StepKind.Type })
            {
                int? held = uia.FocusedTextLength();
                if (held is not 0)
                {
                    var o = Observe();
                    string what = held == null ? "its text could not be read" : $"it already holds {held} characters (maybe a reopened document)";
                    return Left($"{started} (\"{Trim(fg.Title, 60)}\") But the \"then\" steps were not run: the place with the cursor is not known to be empty, since {what}. " +
                        "Look at the screen and decide where the text should go, for example a new document (ctrl+n).\n\nScreen now:\n" + o.Text).AddJpeg(o.Jpeg);
                }
            }
            var result = await ActAsync(new JsonObject { ["steps"] = then.DeepClone(), ["look_after"] = true }, ct).ConfigureAwait(false);
            return result.PrependText($"{started} In front: \"{Trim(fg.Title, 60)}\" [{fg.Process}].\n");
        }

        var (front, how) = reused ? (windows.Foreground(), "") : await WaitForOpenedAsync(before, target, startLabel, 4000, sameWindowCounts: true).ConfigureAwait(false);
        var frame = FrameFor(null);
        await ScreenCapture.WaitForSettleAsync(frame.Bounds, front.Handle != 0 ? 250 : 700, 3000, StopToken()).ConfigureAwait(false);
        var obs = Observe();
        return ToolResult.Text($"{started} {how}\n\nScreen now:\n{obs.Text}").AddJpeg(obs.Jpeg);

        static ToolResult Left(string text) { var r = ToolResult.Text(text); r.Unfinished = true; return r; }
        // Ctrl+N makes a new document or window. The others go to a new tab or the address bar, but mean something else outside a browser.
        static bool OpensNewPlace(string? keys, string process) => (keys ?? "").Trim().ToLowerInvariant().Split(' ')[0] switch
        {
            "ctrl+n" => true,
            "ctrl+t" or "ctrl+l" or "alt+d" => process.ToLowerInvariant() is "chrome" or "msedge" or "firefox" or "brave" or "opera" or "vivaldi",
            _ => false,
        };
    }

    /// <summary>
    /// Brings the window of an app that is already running to the front, also when it is minimized.
    /// Returns null when the app has no window, or when Windows does not let it be brought back (an
    /// admin window); then the app is started as usual. "blocked" is set when the user blocked the app.
    /// </summary>
    private WindowInfo? ShowRunning(string file, string arguments, out string? blocked)
    {
        blocked = null;
        if (RunningApps.Find(windows.List(), file, arguments, AppFinder.KnownApps) is not { } w) return null;
        if (gate.IsBlocked(w.Process)) { blocked = $"\"{w.Process}\" is on the blocked list."; return null; }
        windows.Focus(w.Handle);
        for (int i = 0; i < 10 && (Native.IsIconic(w.Handle) || Native.GetForegroundWindow() != w.Handle); i++) Thread.Sleep(30);
        if (Native.IsIconic(w.Handle)) return null;
        _typingTargetPid = w.Pid;
        _focusMovedByKeys = false;
        _lastQuickWindow = w.Handle; // what "it" means next
        return w;
    }

    /// <summary>
    /// Opens an app for a plain "open X" request, without Claude: the window it already has, or else a
    /// new start. Returns null when that worked, or why it did not (then the request goes to Claude as usual).
    /// </summary>
    public string? QuickOpen(string target, string label, string arguments, bool newWindow, out bool wasOpen)
    {
        wasOpen = false;
        if (!CanAct(out var refusal)) return refusal.AllText();
        if (!newWindow && !gate.IsBlocked(label))
        {
            if (ShowRunning(target, arguments, out var blocked) != null)
            {
                wasOpen = true;
                Activity?.Invoke("switch to " + label);
                log.Write("quick open, already running: " + target);
                return null;
            }
            if (blocked != null) return blocked;
        }
        if (SafetyGate.CheckOpenTarget(target, null) is { } why) return why;
        if (gate.IsBlocked(target) || gate.IsBlocked(label)) return $"\"{label}\" is on the blocked list.";
        try
        {
            using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Arguments = arguments });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or System.IO.FileNotFoundException)
        {
            return $"\"{label}\" could not be started here: {ex.Message}";
        }
        Activity?.Invoke("open " + label);
        log.Write("quick open: " + target);
        return null;
    }

    /// <summary>
    /// Carries out a quick command on the window in front or a named one. Returns the words to show
    /// the user, or null when it should go to Claude instead (nothing matched the name).
    /// </summary>
    public async Task<string?> RunQuickAsync(QuickCommand cmd, CancellationToken ct)
    {
        if (!CanAct(out var refusal)) return refusal.AllText();
        if (cmd.Kind == QuickKind.Press) return await PressNamedAsync(cmd.Target!, ct).ConfigureAwait(false);
        WindowInfo? w = PickWindow(cmd);
        if (w == null)
        {
            if (cmd.Target != null) return null; // a name nothing matched: Claude may know better
            if (cmd.Kind is QuickKind.Keys or QuickKind.Scroll) return null;
            return "There's no window open" + (cmd.Kind == QuickKind.Close ? " to close." : ".");
        }
        if (gate.IsBlocked(w.Process)) return $"\"{w.Process}\" is on the blocked list, so I left it alone.";
        string name = Friendly(w);
        if (cmd.Kind != QuickKind.Close) _lastQuickWindow = w.Handle;
        log.Write($"quick {cmd.Kind}{(cmd.Keys != null ? " " + cmd.Keys : "")}: {w.Process}");

        switch (cmd.Kind)
        {
            case QuickKind.Close:
                windows.Close(w.Handle);
                Activity?.Invoke("close " + name);
                // An app with unsaved work asks first. Wait a moment to tell the two apart.
                for (int i = 0; i < 15 && Native.IsWindow(w.Handle) && Native.IsWindowVisible(w.Handle); i++) await Task.Delay(100, ct).ConfigureAwait(false);
                if (Native.IsWindow(w.Handle) && Native.IsWindowVisible(w.Handle))
                    return $"I asked {name} to close. It's waiting for an answer first, maybe about saving.";
                return $"Closed {name}.";
            case QuickKind.Minimize:
                windows.Minimize(w.Handle); Activity?.Invoke("minimize " + name); return $"Minimized {name}.";
            case QuickKind.Maximize:
                windows.Maximize(w.Handle); Activity?.Invoke("maximize " + name); return $"Maximized {name}.";
            case QuickKind.Restore:
                windows.Restore(w.Handle); Activity?.Invoke("restore " + name); return $"Restored {name}.";
            case QuickKind.Focus:
                if (w.Minimized) windows.Restore(w.Handle);
                windows.Focus(w.Handle); _typingTargetPid = w.Pid; _focusMovedByKeys = false;
                Activity?.Invoke("switch to " + name); return $"Switched to {name}.";
            case QuickKind.Keys:
            {
                var chord = KeyParser.ParseChord(cmd.Keys!);
                if (KeyParser.BlockedReason(chord) is { } no) return no;
                bool global = cmd.Keys!.StartsWith("win+", StringComparison.Ordinal) || cmd.Keys == "alt+tab";
                if (!global) { windows.Focus(w.Handle); await Task.Delay(60, ct).ConfigureAwait(false); }
                InputActive?.Invoke(false);
                try { input.PressChord(chord, ct); }
                finally { InputActive?.Invoke(true); }
                Activity?.Invoke("press " + cmd.Keys + (global ? "" : " in " + name));
                return cmd.Label;
            }
            case QuickKind.Scroll:
            {
                windows.Focus(w.Handle);
                var b = w.Bounds;
                InputActive?.Invoke(false);
                try { input.Scroll(b.X + b.Width / 2, b.Y + b.Height / 2, 0, cmd.Scroll, ct); }
                finally { InputActive?.Invoke(true); }
                Activity?.Invoke((cmd.Scroll > 0 ? "scroll down" : "scroll up") + " in " + name);
                return cmd.Label;
            }
        }
        return null;
    }

    /// <summary>
    /// "Click Save": presses the one control of that name in the window in front, with no Claude step.
    /// Returns what to tell the user, or null when Claude should look: no match or several, a name
    /// whose meaning depends on the screen, or a window that does not answer. Null always means that
    /// nothing was pressed, so Claude never presses something a second time.
    /// </summary>
    private async Task<string?> PressNamedAsync(string said, CancellationToken ct)
    {
        string? ToClaude(string why) { log.Write("quick press left to Claude: " + why); return null; }

        var w = windows.FrontWindow();
        if (w == null) return ToClaude("no window in front");
        if (gate.IsBlocked(w.Process)) return $"\"{w.Process}\" is on the blocked list, so I left it alone.";
        if (Native.GetForegroundWindow() != w.Handle) return ToClaude("the window is not in front");

        UiElementInfo? hit = null;
        FlaUI.Core.AutomationElements.AutomationElement? element = null;
        foreach (bool fresh in new[] { false, true })
        {
            var rows = await Task.Run(() => uia.ReadAll(w.Handle, w.Bounds, 1200, fresh), ct).ConfigureAwait(false);
            if (rows == null) continue;
            hit = PressByName.Pick(said, rows.Select(r => r.Info).ToList());
            if (hit != null) { element = rows.First(r => ReferenceEquals(r.Info, hit)).Element; break; }
        }
        ct.ThrowIfCancellationRequested(); // stopped while the window was being read
        if (hit == null || element == null) return ToClaude("not one clear match");

        var rule = PressByName.RuleFor(hit.Name);
        if (rule == PressRule.LeaveToClaude) return ToClaude("the name needs a look at the screen");
        if (rule == PressRule.AskFirst)
        {
            // With the check turned off, Claude still reads the screen and asks in its own words.
            if (!settings.ConfirmRiskyActions) return ToClaude("a risky name, and Claudive's own check is off");
            bool ok = await AskUserAsync($"Click \"{hit.Name}\"?", ct, ConfirmPolicy.OfLabel(hit.Name), duringAct: false).ConfigureAwait(false);
            _recentAllow = null; // this yes was for this press only
            if (!ok) return $"Okay, I didn't press {hit.Name}.";
        }

        if (gate.CheckWindow(w.Handle) is { } refused) return refused;
        if (Native.GetForegroundWindow() != w.Handle) return ToClaude("another window came to the front");
        log.Write($"quick press: {hit.Role} \"{hit.Name}\" in {w.Process}");
        input.MoveDurationMs = settings.CursorMoveMs;
        InputActive?.Invoke(true);
        try
        {
            var result = PressResult.NotSupported;
            if (CanPressDirectly(hit.Role))
            {
                if (settings.ActionSpeed == "deliberate") input.MoveTo(hit.Center.X, hit.Center.Y, ct); // so the user can follow
                ct.ThrowIfCancellationRequested();
                result = await uia.PressAsync(hit, element, PressTimeoutMs, CancellationToken.None).ConfigureAwait(false);
            }
            if (result == PressResult.Changed) return ToClaude("the control changed");
            if (result == PressResult.NotSupported)
            {
                // The mouse stands in, but only where this window is what lies under the pointer.
                if (UiaReader.CenterNow(element) is not { } at || gate.CheckPoint(at.X, at.Y) != null || windows.WindowAt(at.X, at.Y).Handle != w.Handle)
                    return ToClaude("the control is covered");
                input.Click(at.X, at.Y, MouseButton.Left, 1, [], ct);
            }
            else input.ShowPressed(hit.Center.X, hit.Center.Y);
            Claudive.Core.Brain.TimingTrace.Write($"quick press: {result}");
            _typingTargetPid = w.Pid;
            _focusMovedByKeys = false;
            Activity?.Invoke($"press \"{hit.Name}\"");
            return result == PressResult.Unsure ? $"I pressed {hit.Name}, but the app didn't confirm it. Please check." : $"Pressed {hit.Name}.";
        }
        catch (OperationCanceledException)
        {
            // Stopped while the mouse was on its way. It must not go on to Claude, which would press it after all.
            input.ReleaseAll();
            return $"Stopped. I didn't press {hit.Name}.";
        }
        finally { InputActive?.Invoke(false); }
    }

    // The window the last quick command acted on: what "it" most likely means next ("minimize it" … "restore it").
    private nint _lastQuickWindow;

    /// <summary>
    /// The window a quick command is about. "It" is the window in front, except for restore, where
    /// it is the window last minimized here (a minimized window is never in front). A spoken name
    /// means the front one of the windows that fit it. Only restore prefers the window last acted on.
    /// </summary>
    private WindowInfo? PickWindow(QuickCommand cmd)
    {
        var list = windows.List();
        var last = _lastQuickWindow != 0 ? list.FirstOrDefault(x => x.Handle == _lastQuickWindow) : null;
        if (cmd.Target == null)
        {
            if (cmd.Kind == QuickKind.Restore)
                return last is { Minimized: true } ? last : list.FirstOrDefault(x => x.Minimized);
            return windows.FrontWindow();
        }
        var found = windows.FindSpoken(cmd.Target);
        if (cmd.Kind == QuickKind.Restore && found != null && last != null && last.Handle != found.Handle && found.Process.Equals(last.Process, StringComparison.OrdinalIgnoreCase)
            && windows.FindSpoken(cmd.Target, onlyAmong: [last]) != null)
            return last;
        // Of several windows of one app, the one in front is meant. The order windows are listed in can lag behind.
        if (cmd.Kind != QuickKind.Restore && found != null && windows.FrontWindow() is { } front && front.Handle != found.Handle
            && front.Process.Equals(found.Process, StringComparison.OrdinalIgnoreCase) && windows.FindSpoken(cmd.Target, onlyAmong: [front]) != null)
            return front;
        return found;
    }

    /// <summary>How a window is named back to the user: "Notepad", "the Downloads folder", "WhatsApp".</summary>
    private static string Friendly(WindowInfo w)
    {
        if (w.Process.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return $"the {Trim(w.Title.Replace(" - File Explorer", ""), 40)} folder";
        string title = w.Title;
        foreach (var sep in new[] { " - ", " — ", " | " })
        {
            int i = title.LastIndexOf(sep, StringComparison.Ordinal);
            if (i > 0) { title = title[(i + sep.Length)..]; break; }
        }
        return Trim(title.Length >= 2 ? title : w.Process, 40);
    }

    /// <summary>
    /// What to start for an open request. A plain app name is looked up in the Start menu with room
    /// for a misheard name ("whasapp", "claud", "browser"), so a plain word never starts a command-line
    /// program of the same name by accident. Paths, web addresses and settings pages go as they are.
    /// </summary>
    private static (string FileName, string Arguments, string Label, string? Note) ResolveOpen(string target, string? arguments)
    {
        bool plain = target.Length > 0 && target.IndexOfAny(['\\', '/', ':', '.']) < 0;
        if (plain && Claudive.Core.Agent.QuickOpen.Match("open " + target) is { } known)
            return (known.Target, arguments ?? "", known.Label, null);
        if (plain && AppFinder.Resolve(target) is { } app)
        {
            string? note = app.Exact ? null : $"(\"{target}\" was taken to mean {app.Name}.)";
            return (app.FileName, string.IsNullOrEmpty(arguments) ? app.Arguments : (app.Arguments + " " + arguments).Trim(), app.Name, note);
        }
        return (target, arguments ?? "", target, null);
    }

    private async Task<ToolResult> WindowsAsync(JsonObject args, CancellationToken ct)
    {
        string action = (JsonUtil.Str(args["action"]) ?? "list").ToLowerInvariant();
        if (action != "list")
        {
            if (!CanAct(out var refusal)) return refusal;
            var w = windows.Find(JsonUtil.Str(args["window"]) ?? "");
            if (w == null) return ToolResult.Error("No window matches that. Call windows with action list to see what is open.");
            if (gate.IsBlocked(w.Process)) return ToolResult.Error($"\"{w.Process}\" is on the blocked list.");

            switch (action)
            {
                case "focus": windows.Focus(w.Handle); _typingTargetPid = w.Pid; _focusMovedByKeys = false; break;
                case "minimize": windows.Minimize(w.Handle); break;
                case "maximize": windows.Maximize(w.Handle); break;
                case "restore": windows.Restore(w.Handle); break;
                case "close": windows.Close(w.Handle); break;
                case "move":
                    double? x = JsonUtil.Num(args["x"]), y = JsonUtil.Num(args["y"]), wd = JsonUtil.Num(args["width"]), ht = JsonUtil.Num(args["height"]);
                    if (x == null || y == null || wd == null || ht == null) return ToolResult.Error("move needs x, y, width and height.");
                    var frame = _lastFrame ?? FrameFor(null);
                    windows.Move(w.Handle, frame.ToPhysicalRect(x.Value, y.Value, x.Value + wd.Value, y.Value + ht.Value));
                    break;
                default:
                    return ToolResult.Error($"Unknown action \"{action}\".");
            }
            Activity?.Invoke($"{action} window \"{Trim(w.Title, 40)}\"");
            log.Write($"windows: {action} [{w.Process}]");
            await Task.Delay(250, StopToken()).ConfigureAwait(false);
        }

        var list = windows.List();
        var sb = new StringBuilder(action == "list" ? "" : "Done. ");
        sb.Append("Open windows, front to back:");
        foreach (var w in list)
            sb.Append($"\n{w.Id} \"{Trim(w.Title, 70)}\" [{w.Process}]{(w.Foreground ? " (active)" : "")}{(w.Minimized ? " (minimized)" : "")}");
        return ToolResult.Text(sb.ToString());
    }

    private async Task<ToolResult> ClipboardAsync(JsonObject args, CancellationToken ct)
    {
        string action = (JsonUtil.Str(args["action"]) ?? "").ToLowerInvariant();
        if (action == "set")
        {
            if (!CanAct(out var refusal)) return refusal;
            string text = JsonUtil.Str(args["text"]) ?? "";
            RunSta(() => { if (text.Length == 0) WinForms.Clipboard.Clear(); else WinForms.Clipboard.SetText(text); });
            Activity?.Invoke("set the clipboard");
            return ToolResult.Text("Clipboard set.");
        }
        if (action == "get")
        {
            if (settings.ConfirmRiskyActions && !await ui.ConfirmAsync("Let Claude read the clipboard?", StopToken()).ConfigureAwait(false))
                return ToolResult.Error("The user did not allow reading the clipboard.");
            string text = "";
            RunSta(() => text = WinForms.Clipboard.ContainsText() ? WinForms.Clipboard.GetText() : "");
            Activity?.Invoke("read the clipboard");
            return ToolResult.Text(text.Length == 0 ? "The clipboard holds no text." : "Clipboard text:\n" + Trim(text, 8000));
        }
        return ToolResult.Error("action must be get or set.");
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(3000);
        if (error != null) throw new InvalidOperationException(error.Message);
    }

    private Task<ToolResult> AnnotateAsync(JsonObject args, CancellationToken ct)
    {
        if (args["shapes"] is not JsonArray arr) return Task.FromResult(ToolResult.Error("\"shapes\" must be an array."));
        var frame = _lastFrame ?? FrameFor(null);
        var shapes = new List<Annotation>();

        foreach (var node in arr)
        {
            if (node is not JsonObject o) continue;
            string type = (JsonUtil.Str(o["type"]) ?? "circle").ToLowerInvariant();
            string? text = JsonUtil.Str(o["text"]);
            string? color = JsonUtil.Str(o["color"]);
            UiElementInfo? el = JsonUtil.Str(o["el"]) is { } id ? uia.Get(id) : null;
            double? x = JsonUtil.Num(o["x"]), y = JsonUtil.Num(o["y"]);

            switch (type)
            {
                case "arrow":
                {
                    var from = JsonUtil.Pair(o["from"]);
                    var to = JsonUtil.Pair(o["to"]);
                    if (to == null && el != null) to = (frame.ToImage(el.Center.X, el.Center.Y).X, frame.ToImage(el.Center.X, el.Center.Y).Y);
                    if (from == null || to == null) return Task.FromResult(ToolResult.Error("arrow needs \"from\" and \"to\"."));
                    var a = frame.ToPhysical(from.Value.X, from.Value.Y);
                    var b = frame.ToPhysical(to.Value.X, to.Value.Y);
                    shapes.Add(new Annotation("arrow", new Rectangle(a.X, a.Y, 1, 1), b, text, color));
                    break;
                }
                case "circle":
                {
                    Rectangle bounds;
                    if (el != null) bounds = Rectangle.Inflate(el.Bounds, 8, 8);
                    else if (x != null && y != null)
                    {
                        var c = frame.ToPhysical(x.Value, y.Value);
                        int r = (int)Math.Round((JsonUtil.Num(o["r"]) ?? 30) / frame.Scale);
                        bounds = new Rectangle(c.X - r, c.Y - r, r * 2, r * 2);
                    }
                    else return Task.FromResult(ToolResult.Error("circle needs x and y, or el."));
                    shapes.Add(new Annotation("circle", bounds, null, text, color));
                    break;
                }
                case "label":
                {
                    Point p;
                    if (el != null) p = new Point(el.Bounds.Left, el.Bounds.Bottom + 6);
                    else if (x != null && y != null) p = frame.ToPhysical(x.Value, y.Value);
                    else return Task.FromResult(ToolResult.Error("label needs x and y, or el."));
                    shapes.Add(new Annotation("label", new Rectangle(p.X, p.Y, 1, 1), null, text ?? "", color));
                    break;
                }
                case "number":
                {
                    Point p;
                    if (el != null) p = new Point(el.Bounds.Left, el.Bounds.Top + el.Bounds.Height / 2);
                    else if (x != null && y != null) p = frame.ToPhysical(x.Value, y.Value);
                    else return Task.FromResult(ToolResult.Error("number needs x and y, or el."));
                    shapes.Add(new Annotation("number", new Rectangle(p.X, p.Y, 1, 1), null, text ?? (shapes.Count(a => a.Type == "number") + 1).ToString(), color));
                    break;
                }
                case "box" or "highlight" or "underline":
                {
                    Rectangle bounds;
                    if (el != null) bounds = Rectangle.Inflate(el.Bounds, 4, 4);
                    else if (x != null && y != null && JsonUtil.Num(o["w"]) is double w && JsonUtil.Num(o["h"]) is double h)
                        bounds = frame.ToPhysicalRect(x.Value, y.Value, x.Value + w, y.Value + h);
                    else return Task.FromResult(ToolResult.Error($"{type} needs x, y, w and h, or el."));
                    shapes.Add(new Annotation(type, bounds, null, text, color));
                    break;
                }
                default:
                    return Task.FromResult(ToolResult.Error($"Unknown shape \"{type}\"."));
            }
        }

        // The user's setting when Claude does not say; 0 there means "until cleared" (an hour at most).
        bool untilCleared = JsonUtil.Num(args["seconds"]) == null && settings.DrawSeconds == 0;
        double seconds = untilCleared ? 3600 : Math.Clamp(JsonUtil.Num(args["seconds"]) ?? settings.DrawSeconds, 1, 120);
        ui.ShowAnnotations(shapes, seconds, JsonUtil.Bool(args["clear"]) ?? true);
        Activity?.Invoke($"draw {shapes.Count} mark{(shapes.Count == 1 ? "" : "s")} on screen");
        return Task.FromResult(ToolResult.Text($"Drew {shapes.Count} shape(s). " + (untilCleared ? "They stay until the user clears them." : $"They stay for {seconds:0} seconds.")));
    }

    private Task<ToolResult> SayAsync(JsonObject args, CancellationToken ct)
    {
        string text = (JsonUtil.Str(args["text"]) ?? "").Trim();
        if (text.Length == 0) return Task.FromResult(ToolResult.Error("\"text\" is empty."));
        ui.ShowCaption(Trim(text, 400), JsonUtil.Bool(args["speak"]) ?? true);
        return Task.FromResult(ToolResult.Text("Shown."));
    }

    private async Task<ToolResult> ConfirmAsync(JsonObject args, CancellationToken ct)
    {
        string question = (JsonUtil.Str(args["question"]) ?? "").Trim();
        if (question.Length == 0) return ToolResult.Error("\"question\" is empty.");
        var kind = ConfirmPolicy.Parse(JsonUtil.Str(args["kind"]));
        bool ok = await AskUserAsync(Trim(question, 240), StopToken(), kind, duringAct: false).ConfigureAwait(false);
        return ToolResult.Text(ok ? "allowed" : "denied. Do not do it, and do not try another way to reach the same result.");
    }

    // ------------------------------------------------------------ watching the screen

    /// <summary>What the screen looked like before an act call, to tell Claude what changed.</summary>
    private sealed record ScreenState(nint Front, string FrontTitle, Dictionary<nint, (string Title, string Process)> Open, byte[] Thumb);

    private ScreenState Snapshot(Rectangle bounds)
    {
        var fg = windows.Foreground();
        var open = new Dictionary<nint, (string, string)>();
        foreach (var w in windows.List()) open[w.Handle] = (w.Title, w.Process);
        return new ScreenState(fg.Handle, fg.Title, open, ScreenCapture.Thumb(bounds));
    }

    /// <summary>One line on what the steps changed: windows opened or closed, the window in front, and where the screen changed.</summary>
    private string DescribeChanges(ScreenState before, ScreenFrame frame)
    {
        var parts = new List<string>();
        var now = windows.List();
        var opened = now.Where(w => !before.Open.ContainsKey(w.Handle)).Take(3).Select(w => $"\"{Trim(w.Title, 40)}\" [{w.Process}]").ToList();
        var closed = before.Open.Where(kv => now.All(w => w.Handle != kv.Key)).Take(3).Select(kv => $"\"{Trim(kv.Value.Title, 40)}\" [{kv.Value.Process}]").ToList();
        if (opened.Count > 0) parts.Add("opened " + string.Join(", ", opened));
        if (closed.Count > 0) parts.Add("closed " + string.Join(", ", closed));
        var fg = windows.Foreground();
        if (fg.Handle != before.Front && fg.Handle != 0 && !windows.IsOwnWindow(fg.Handle)) parts.Add($"in front now: \"{Trim(fg.Title, 50)}\" [{fg.Process}]");
        else if (fg.Handle == before.Front && fg.Title != before.FrontTitle) parts.Add($"the window in front is now titled \"{Trim(fg.Title, 50)}\"");
        if (ScreenCapture.ChangedArea(before.Thumb, ScreenCapture.Thumb(frame.Bounds), frame.Bounds) is { } area)
        {
            var a = frame.ToImage(area.Left, area.Top);
            var b = frame.ToImage(area.Right, area.Bottom);
            parts.Add(area.Width * area.Height > frame.Bounds.Width * frame.Bounds.Height * 0.8 ? "most of the screen changed" : $"the screen changed in ({a.X},{a.Y})-({b.X},{b.Y})");
        }
        else parts.Add("no big change on screen (small changes such as typed letters may not count)");
        return "Changes: " + string.Join("; ", parts) + ".";
    }

    /// <summary>
    /// After a start, waits for a new window to come to the front. Windows often opens an app that
    /// was already running behind the others (Settings is one): then its window is brought forward.
    /// Returns the window in front (Handle 0 when none came) and a sentence for Claude.
    /// </summary>
    private async Task<((nint Handle, string Title, string Process, int Pid) Front, string How)> WaitForOpenedAsync(
        (nint Handle, string Title, string Process, int Pid) before, string target, string label, int maxMs, bool sameWindowCounts)
    {
        nint beforeHandle = before.Handle;
        bool settings = target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase);
        var sw = Stopwatch.StartNew();
        bool tried = false;
        while (true)
        {
            var fg = windows.Foreground();
            // Opened inside the window already in front: a Settings page, or a new tab of the browser in front.
            if (sameWindowCounts && fg.Handle == beforeHandle && fg.Handle != 0 && !windows.IsOwnWindow(fg.Handle) && sw.ElapsedMilliseconds >= 300
                && (fg.Title != before.Title || (settings && IsSettingsWindow(fg.Title, fg.Process))
                    || (label.Length >= 3 && (fg.Title.Contains(label, StringComparison.OrdinalIgnoreCase) || fg.Process.Contains(label, StringComparison.OrdinalIgnoreCase)))))
                return (fg, $"It opened in the window already in front, \"{Trim(fg.Title, 60)}\" [{fg.Process}].");
            if (fg.Handle != 0 && fg.Handle != beforeHandle && !windows.IsOwnWindow(fg.Handle))
                return (fg, tried ? $"It was behind other windows, so \"{Trim(fg.Title, 60)}\" [{fg.Process}] was brought to the front." : $"It came to the front as \"{Trim(fg.Title, 60)}\" [{fg.Process}].");
            if (sw.ElapsedMilliseconds >= maxMs) return ((0, "", "", 0), "No new window came to the front; check the screenshot.");
            if (!tried && sw.ElapsedMilliseconds >= Math.Min(1500, maxMs / 2))
            {
                tried = true;
                string hint = settings ? "Settings" : label;
                var match = (settings ? windows.List().FirstOrDefault(w => w.Handle != beforeHandle && IsSettingsWindow(w.Title, w.Process)) : null)
                    ?? (hint.Length >= 3 ? windows.Find(hint) : null);
                if (match != null && match.Handle != beforeHandle && !gate.IsBlocked(match.Process)) windows.Focus(match.Handle);
            }
            await Task.Delay(100, StopToken()).ConfigureAwait(false);
        }
    }

    /// <summary>Windows Settings runs in a frame host window titled "Settings", or as SystemSettings.</summary>
    private static bool IsSettingsWindow(string title, string process) =>
        process.Equals("SystemSettings", StringComparison.OrdinalIgnoreCase)
        || (process.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && title.StartsWith("Settings", StringComparison.OrdinalIgnoreCase));

    /// <summary>A condition checked on the PC, for wait and watch.</summary>
    private sealed class Condition
    {
        public required string Until;
        public string Text = "";
        public Rectangle Area;
        public byte[] Start = [];
        public nint Window;
        public int Misses;
    }

    private Condition? ReadCondition(JsonObject args, out string? problem)
    {
        problem = null;
        string until = (JsonUtil.Str(args["until"]) ?? "").Trim().ToLowerInvariant();
        string text = (JsonUtil.Str(args["text"]) ?? "").Trim();
        if (until is not ("settled" or "change" or "text" or "text_gone" or "window" or "window_gone")) { problem = "\"until\" must be settled, change, text, text_gone, window or window_gone."; return null; }
        if (until is "text" or "text_gone" or "window" or "window_gone" && text.Length == 0) { problem = $"\"{until}\" needs \"text\"."; return null; }
        var frame = _lastFrame ?? FrameFor(null);
        var area = frame.Bounds;
        if (args["area"] is JsonArray a && a.Count == 4)
        {
            try
            {
                var p1 = frame.ToPhysical((double)a[0]!, (double)a[1]!);
                var p2 = frame.ToPhysical((double)a[2]!, (double)a[3]!);
                var r = Rectangle.FromLTRB(Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Max(p1.X, p2.X), Math.Max(p1.Y, p2.Y));
                if (r.Width >= 8 && r.Height >= 8) area = Rectangle.Intersect(r, frame.Bounds);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException) { problem = "\"area\" must be four numbers."; return null; }
        }
        var fg = windows.Foreground();
        return new Condition
        {
            Until = until, Text = text, Area = area,
            Start = until == "change" ? ScreenCapture.Thumb(area) : [],
            Window = fg.Handle != 0 && !windows.IsOwnWindow(fg.Handle) ? fg.Handle : 0,
        };
    }

    /// <summary>True when the condition holds now.</summary>
    private bool Holds(Condition c)
    {
        switch (c.Until)
        {
            case "change":
                return ScreenCapture.Difference(c.Start, ScreenCapture.Thumb(c.Area)) > 0.01;
            case "window":
                return windows.List().Any(w => Named(w, c.Text));
            case "window_gone":
                return !windows.List().Any(w => Named(w, c.Text));
            case "text":
                if (windows.List().Any(w => w.Title.Contains(c.Text, StringComparison.OrdinalIgnoreCase))) return true;
                return c.Window != 0 && uia.HasText(c.Window, c.Text, 2000) == true;
            case "text_gone":
            {
                bool inTitle = windows.List().Any(w => w.Title.Contains(c.Text, StringComparison.OrdinalIgnoreCase));
                bool? inWindow = c.Window != 0 && Native.IsWindow(c.Window) ? uia.HasText(c.Window, c.Text, 2000) : false;
                // Two misses in a row, so a page that is redrawing does not count as gone.
                c.Misses = !inTitle && inWindow == false ? c.Misses + 1 : 0;
                return c.Misses >= 2;
            }
            default:
                return false;
        }

        static bool Named(WindowInfo w, string text) =>
            w.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || w.Process.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private static string Describe(Condition c) => c.Until switch
    {
        "settled" => "the screen settled",
        "change" => "the screen changed",
        "text" => $"\"{c.Text}\" showed",
        "text_gone" => $"\"{c.Text}\" went away",
        "window" => $"a window for \"{c.Text}\" is open",
        "window_gone" => $"no window for \"{c.Text}\" is open",
        _ => c.Until,
    };

    private async Task<ToolResult> WaitAsync(JsonObject args, CancellationToken httpCt)
    {
        if (HoldReason() is { } why) return ToolResult.Error(why);
        var c = ReadCondition(args, out var problem);
        if (c == null) return ToolResult.Error(problem!);
        double seconds = Math.Clamp(JsonUtil.Num(args["seconds"]) ?? 15, 1, 60);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(StopToken(), httpCt);
        var sw = Stopwatch.StartNew();
        bool met = false;
        log.Write($"wait: until {c.Until} {Trim(c.Text, 60)} for up to {seconds:0} s");
        Activity?.Invoke("wait until " + Describe(c));
        if (c.Until == "settled")
        {
            await ScreenCapture.WaitForSettleAsync(c.Area, 150, (int)(seconds * 1000), cts.Token).ConfigureAwait(false);
            met = true;
        }
        else
        {
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                cts.Token.ThrowIfCancellationRequested();
                if (await Task.Run(() => Holds(c), cts.Token).ConfigureAwait(false)) { met = true; break; }
                await Task.Delay(c.Until is "change" or "window" or "window_gone" ? 150 : 400, cts.Token).ConfigureAwait(false);
            }
            if (met) await ScreenCapture.WaitForSettleAsync(c.Area, 100, 1000, cts.Token).ConfigureAwait(false);
        }
        var obs = Observe();
        string head = met ? $"Done waiting: {Describe(c)} after {sw.Elapsed.TotalSeconds:0.0} s." : $"Waited {seconds:0} s, and it did not happen ({c.Until} {Trim(c.Text, 60)}).";
        log.Write("wait: " + (met ? "met" : "not met"));
        return ToolResult.Text($"{head}\n\nScreen now:\n{obs.Text}").AddJpeg(obs.Jpeg);
    }

    // ---- watching in the background, after the turn

    private CancellationTokenSource? _watchCts;

    /// <summary>True while a background watch runs.</summary>
    public bool BackgroundWatching => _watchCts != null;

    /// <summary>Raised when a background watch ends: true when it happened, false when it ran out of time or the window closed.</summary>
    public event Action<bool, string>? WatchEnded;

    /// <summary>Ends the background watch, if one runs.</summary>
    public void StopBackgroundWatch()
    {
        var cts = Interlocked.Exchange(ref _watchCts, null);
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        log.Write("watch: stopped");
    }

    private Task<ToolResult> WatchAsync(JsonObject args, CancellationToken ct)
    {
        if (HoldReason() is { } why) return Task.FromResult(ToolResult.Error(why));
        var c = ReadCondition(args, out var problem);
        if (c == null) return Task.FromResult(ToolResult.Error(problem!));
        if (c.Until == "settled") return Task.FromResult(ToolResult.Error("watch does not take settled. Use wait for that."));
        string message = (JsonUtil.Str(args["message"]) ?? "").Trim();
        if (message.Length == 0) return Task.FromResult(ToolResult.Error("\"message\" is empty."));
        double minutes = Math.Clamp(JsonUtil.Num(args["minutes"]) ?? 30, 1, 60);

        StopBackgroundWatch();
        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(minutes));
        _watchCts = cts;
        message = Trim(message, 200);
        log.Write($"watch: until {c.Until} {Trim(c.Text, 60)} for up to {minutes:0} min");
        Activity?.Invoke("watch until " + Describe(c));
        _ = Task.Run(async () =>
        {
            bool met = false;
            string end = "";
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    if (c.Window != 0 && c.Until is "text" && !Native.IsWindow(c.Window)) { end = "I stopped watching, since the window I was watching closed."; break; }
                    if (Holds(c)) { met = true; break; }
                    await Task.Delay(c.Until is "change" or "window" or "window_gone" ? 1000 : 2000, cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.Write("watch: failed: " + ex.Message); }
            // Still ours unless the user stopped it or a new watch replaced it; then it ends quietly.
            bool ours = ReferenceEquals(Interlocked.CompareExchange(ref _watchCts, null, cts), cts);
            cts.Dispose();
            if (!ours) return;
            if (met) { log.Write("watch: happened"); WatchEnded?.Invoke(true, message); }
            else if (end.Length > 0) { log.Write("watch: window closed"); WatchEnded?.Invoke(false, end); }
            else { log.Write("watch: ran out of time"); WatchEnded?.Invoke(false, $"I stopped watching after {Minutes(minutes)}, and it had not happened."); }
        });
        return Task.FromResult(ToolResult.Text($"Watching in the background for up to {Minutes(minutes)}: {Describe(c).Replace("showed", "shows")}. End your turn now with a few words saying what you watch for."));
    }

    private static string Minutes(double m) => Math.Round(m) == 1 ? "1 minute" : $"{m:0} minutes";

    private Task<ToolResult> TaskAsync(JsonObject args, CancellationToken ct)
    {
        string action = (JsonUtil.Str(args["action"]) ?? "list").ToLowerInvariant();
        string name = (JsonUtil.Str(args["name"]) ?? "").Trim();
        string id = (JsonUtil.Str(args["id"]) ?? "").Trim();
        var existing = id.Length > 0 ? tasks.Get(id) : name.Length > 0 && action != "save" ? tasks.Get(name) : null;
        switch (action)
        {
            case "list":
                var all = tasks.All();
                return Task.FromResult(ToolResult.Text(all.Count == 0 ? "No tasks are saved." :
                    "Saved tasks:\n" + string.Join("\n", all.Select(t => $"- {t.Name} (id {t.Id}{(t.Enabled ? "" : ", off")}{(t.Platform.Length > 0 ? ", " + Claudive.Core.Memory.UserTask.PlatformName(t.Platform) : "")}{(t.Contact.Length > 0 ? ", with " + t.Contact : "")})"))));
            case "get":
                if (existing == null) return Task.FromResult(ToolResult.Error($"No task is called \"{name}{id}\"."));
                if (!existing.Enabled) return Task.FromResult(ToolResult.Error($"The task \"{existing.Name}\" is turned off in Settings. Tell the user."));
                return Task.FromResult(ToolResult.Text($"id {existing.Id}\n" + existing.Describe()));
            case "save":
            {
                var t = existing ?? (name.Length > 0 ? tasks.All().FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : null) ?? new Claudive.Core.Memory.UserTask();
                if (name.Length > 0) t.Name = name;
                if (t.Name.Length == 0) return Task.FromResult(ToolResult.Error("save needs a name."));
                if (args["triggers"] is JsonArray trig) t.Triggers = trig.Select(n => n?.ToString() ?? "").ToList();
                if (!t.Triggers.Any(x => x.Equals(t.Name, StringComparison.OrdinalIgnoreCase))) t.Triggers.Insert(0, t.Name);
                if (JsonUtil.Str(args["platform"]) is { } pl) t.Platform = pl.ToLowerInvariant();
                if (JsonUtil.Str(args["contact"]) is { } c) t.Contact = c.Trim();
                if (JsonUtil.Str(args["send_from"]) is { } f) t.SendFrom = f.Trim();
                if (JsonUtil.Str(args["why"]) is { } w) t.Why = w.Trim();
                if (JsonUtil.Str(args["so_far"]) is { } sf) t.SoFar = sf.Trim();
                if (JsonUtil.Str(args["steps"]) is { } st) t.Steps = st.Trim();
                tasks.Save(t);
                Activity?.Invoke($"save task \"{Trim(t.Name, 40)}\"");
                log.Write("task saved: " + Trim(t.Name, 60));
                return Task.FromResult(ToolResult.Text($"Saved task \"{t.Name}\" (id {t.Id}). The user can change it in Settings > Brain > Tasks.\n" + t.Describe()));
            }
            case "note":
            {
                if (existing == null) return Task.FromResult(ToolResult.Error("note needs the task's id or name."));
                string line = (JsonUtil.Str(args["line"]) ?? "").Trim();
                if (line.Length == 0) return Task.FromResult(ToolResult.Error("note needs a line."));
                existing.SoFar = (existing.SoFar + $"\n{DateTime.Now:MMM d}: {line}").Trim();
                // Keep the brief short: the last 12 lines.
                var lines = existing.SoFar.Split('\n');
                if (lines.Length > 12) existing.SoFar = string.Join("\n", lines[^12..]);
                existing.LastRun = DateTime.Now;
                tasks.Save(existing);
                return Task.FromResult(ToolResult.Text($"Noted on \"{existing.Name}\"."));
            }
            case "delete":
                if (existing == null) return Task.FromResult(ToolResult.Error($"No task is called \"{name}{id}\"."));
                tasks.Delete(existing.Id);
                Activity?.Invoke($"delete task \"{Trim(existing.Name, 40)}\"");
                return Task.FromResult(ToolResult.Text($"Deleted \"{existing.Name}\"."));
            default:
                return Task.FromResult(ToolResult.Error("action must be list, get, save, note or delete."));
        }
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";
}
