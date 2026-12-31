using System.Diagnostics;
using System.Windows;
using ClaudiveMouse = Claudive.Core.Input.MouseButton;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Claudive.Core;
using Claudive.Core.Agent;
using Claudive.Core.Screen;

namespace Claudive.App;

/// <summary>
/// An end-to-end check that needs no Claude sign-in: "Claudive.exe --selftest &lt;folder&gt; [--fake &lt;FakeClaude.exe&gt;]".
/// It starts the real app parts, opens a practice window in a second process, and drives it
/// through the same tool server Claude uses. Results go to report.json in the folder.
/// </summary>
public static partial class SelfTest
{
    private sealed record Check(string Name, bool Pass, string Detail);

    [GeneratedRegex(@"^(e\d+) (\w+) ""([^""]*)"" @ (\d+),(\d+)", RegexOptions.Multiline)]
    private static partial Regex ControlLine();

    public static async Task<int> RunAsync(string outDir, string? fakeClaude)
    {
        Directory.CreateDirectory(outDir);
        // Keep the test away from the user's real settings, logs and usage counts.
        Environment.SetEnvironmentVariable("CLAUDIVE_DATA_DIR", Path.Combine(outDir, "data"));

        var checks = new List<Check>();
        void Add(string name, bool pass, string detail = "") => checks.Add(new Check(name, pass, detail.Length > 400 ? detail[..400] : detail));

        var settings = new AppSettings
        {
            HideFromCapture = false,   // so the saved captures show the bar and the overlay
            PauseOnUserInput = false,
            VoiceMode = "off",
            Compact = false,           // the checks start from the full bar
            CursorMoveMs = 70,
            ConfirmTimeoutSeconds = 5,
            ClaudePath = fakeClaude,
            SttEngine = "windows",
        };

        var testCamera = new TestCardCamera();
        SettingsWindow.CameraList = () => Task.FromResult(new List<(string Id, string Name)> { ("test-card", "Test card camera"), ("test-card-2", "Second test camera") });
        SettingsWindow.CameraForTest = () => new TestCardCamera();
        var host = new AppHost(settings, withTray: false, withHooks: false, testCamera);
        var confirmsAsked = new List<string>();
        bool confirmAnswer = true;
        host.AutoConfirm = q => { lock (confirmsAsked) confirmsAsked.Add(q); return confirmAnswer; };
        var transcript = new List<TranscriptItem>();
        host.Orchestrator.Transcript += item => { lock (transcript) transcript.Add(item); };
        host.Bar.Show();
        await host.StartAsync();

        string stateFile = Path.Combine(outDir, "testpad-state.json");
        File.Delete(stateFile);
        using var pad = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--testpad", stateFile }, UseShellExecute = false })!;

        JsonNode? State()
        {
            for (int i = 0; i < 8; i++)
            {
                try { return JsonNode.Parse(File.ReadAllText(stateFile)); }
                catch (Exception e) when (e is IOException or JsonException) { Thread.Sleep(25); }
            }
            return null;
        }
        int Count() => (int?)State()?["count"] ?? -1;
        string Note() => (string?)State()?["text"] ?? "<none>";

        static async Task<bool> WaitFor(Func<bool> condition, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (condition()) return true;
                await Task.Delay(60);
            }
            return condition();
        }

        try
        {
            Add("practice window opened", await WaitFor(() => File.Exists(stateFile), 15000));

            // ---- the tool server, exactly as the claude CLI would reach it
            var server = host.Orchestrator.Server;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
            int rpcId = 0;

            async Task<JsonNode?> Rpc(string method, JsonObject? p = null)
            {
                var req = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++rpcId, ["method"] = method, ["params"] = p ?? new JsonObject() };
                var resp = await http.PostAsync(server.Url, new StringContent(req.ToJsonString(), Encoding.UTF8, "application/json"));
                return JsonNode.Parse(await resp.Content.ReadAsStringAsync());
            }

            async Task<(string Text, byte[]? Image, bool IsError)> Tool(string name, string argsJson)
            {
                var reply = await Rpc("tools/call", new JsonObject { ["name"] = name, ["arguments"] = JsonNode.Parse(argsJson) });
                var result = reply?["result"];
                var text = new StringBuilder();
                byte[]? image = null;
                foreach (var block in result?["content"]?.AsArray() ?? [])
                {
                    if ((string?)block?["type"] == "text") text.AppendLine((string?)block!["text"]);
                    if ((string?)block?["type"] == "image") image = Convert.FromBase64String((string)block!["data"]!);
                }
                return (text.ToString(), image, (bool?)result?["isError"] ?? true);
            }

            var init = await Rpc("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" });
            Add("tool server answers initialize", (string?)init?["result"]?["serverInfo"]?["name"] == "claudive-pc");

            var list = await Rpc("tools/list");
            var names = list?["result"]?["tools"]?.AsArray().Select(t => (string?)t?["name"]).ToList() ?? [];
            string[] expected = ["look", "act", "open", "wait", "watch", "windows", "clipboard", "annotate", "say", "confirm", "task", "camera"];
            Add("all tools are listed", expected.All(names.Contains), string.Join(",", names));

            // ---- eyes
            var focus = await Tool("windows", """{"action":"focus","window":"Claudive TestPad"}""");
            Add("windows: practice window found and focused", !focus.IsError && focus.Text.Contains("Claudive TestPad"), focus.Text);
            await Task.Delay(300);

            var look = await Tool("look", "{}");
            if (look.Image != null) File.WriteAllBytes(Path.Combine(outDir, "look.jpg"), look.Image);
            File.WriteAllText(Path.Combine(outDir, "look.txt"), look.Text);
            Add("look: returns a screenshot", look.Image is { Length: > 5000 }, $"{look.Image?.Length ?? 0} bytes");
            Add("look: names the active window", look.Text.Contains("Active window: \"Claudive TestPad\""), FirstLines(look.Text, 3));

            var controls = ControlLine().Matches(look.Text).Select(m => (Id: m.Groups[1].Value, Role: m.Groups[2].Value, Name: m.Groups[3].Value,
                X: int.Parse(m.Groups[4].Value), Y: int.Parse(m.Groups[5].Value))).ToList();
            var press = controls.FirstOrDefault(c => c.Name == "Press me");
            var note = controls.FirstOrDefault(c => c.Name == "Note" && c.Role == "Edit");
            var secret = controls.FirstOrDefault(c => c.Name == "Secret");
            var delete = controls.FirstOrDefault(c => c.Name == "Delete all");
            Add("look: UI Automation lists the button and the fields", press.Id != null && note.Id != null && secret.Id != null && delete.Id != null,
                string.Join("; ", controls.Select(c => $"{c.Id} {c.Role} {c.Name}")));

            // ---- hands
            var r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{press.Id}}"}]}""");
            await WaitFor(() => Count() == 1, 1000);
            Add("act: click by control id", !r.IsError && Count() == 1, $"count={Count()} {FirstLines(r.Text, 1)}");
            Add("act: returns a fresh screenshot", r.Image is { Length: > 5000 });

            r = await Tool("act", $$"""{"steps":[{"do":"click","x":{{press.X}},"y":{{press.Y}}}],"look_after":false}""");
            Add("act: click by screenshot coordinates", !r.IsError && Count() == 2, $"count={Count()} at {press.X},{press.Y}");

            r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{note.Id}}"},{"do":"type","text":"hello dive"},{"do":"key","keys":"ctrl+a"},{"do":"type","text":"Héllo, Claudive! 123"}],"look_after":false}""");
            await WaitFor(() => Note() == "Héllo, Claudive! 123", 1500);
            Add("act: batch of click, type, key, type", !r.IsError && Note() == "Héllo, Claudive! 123", $"note=\"{Note()}\" {FirstLines(r.Text, 1)}");

            r = await Tool("act", $$"""{"steps":[{"do":"set","el":"{{note.Id}}","text":"set works"}],"look_after":false}""");
            await WaitFor(() => Note() == "set works", 1500);
            Add("act: set a field's value", !r.IsError && Note() == "set works", $"note=\"{Note()}\"");

            // ---- safety
            r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{secret.Id}}"},{"do":"type","text":"hunter2"}],"look_after":false}""");
            Add("safety: typing into a password box is refused", r.IsError && r.Text.Contains("password") && (int?)State()?["secretLength"] == 0, FirstLines(r.Text, 2));

            r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{note.Id}}"},{"do":"type","text":"4111 1111 1111 1111"}],"look_after":false}""");
            Add("safety: a card number is not typed", r.IsError && r.Text.Contains("card") && Note() == "set works", FirstLines(r.Text, 2));

            // ---- microphones: each one listed can be opened by name, and a missing name falls back to the default
            {
                var mics = Claudive.Core.Voice.MicCapture.ListDevices();
                var opened = new List<string>();
                foreach (var name in mics.Append("No such microphone 123"))
                {
                    using var mic = new Claudive.Core.Voice.MicCapture { DeviceName = name };
                    int frames = 0;
                    mic.Frame += _ => Interlocked.Increment(ref frames);
                    string result;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        mic.Start();
                        // A Bluetooth headset switches to its call mode first, which can take a few seconds.
                        await WaitFor(() => Volatile.Read(ref frames) >= 5, 6000);
                        result = $"{frames} frames, first sound by {sw.ElapsedMilliseconds} ms{(mic.FellBack ? ", fell back to default" : "")}";
                    }
                    catch (Exception ex) { result = "error: " + ex.Message; }
                    opened.Add($"{name}: {result}");
                }
                bool allOpened = opened.Take(mics.Count).All(o => o.Contains(" frames") && !o.Contains("fell back") && !o.Contains(": 0 frames"));
                bool fallback = opened[^1].Contains("fell back") || mics.Count == 0;
                Add("microphones: each one opens by name, and a missing one uses the default", mics.Count > 0 && allOpened && fallback, string.Join(" | ", opened));
            }

            // ---- dictation: the user's spoken words typed into the app in front, without Claude
            {
                var tools = host.Orchestrator.Tools;
                r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{note.Id}}"},{"do":"key","keys":"ctrl+a"},{"do":"key","keys":"backspace"}],"look_after":false}""");
                await WaitFor(() => Note() == "", 1500);
                tools.ResetDictation();
                string? p1 = await Task.Run(() => tools.TypeDictation("Hello there."));
                string? p2 = await Task.Run(() => tools.TypeDictation("How are you?"));
                await WaitFor(() => Note() == "Hello there. How are you?", 1500);
                string typed = Note();
                string? p3 = await Task.Run(() => tools.DictationKey("undo"));
                await WaitFor(() => Note() == "Hello there.", 1500);
                string afterUndo = Note();
                Add("dictation: sentences are typed with a space between, and \"delete that\" removes the last one",
                    p1 == null && p2 == null && p3 == null && typed == "Hello there. How are you?" && afterUndo == "Hello there.",
                    $"typed \"{typed}\", after undo \"{afterUndo}\" {p1}{p2}{p3}");

                r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{secret.Id}}"}],"look_after":false}""");
                // A person clicks the box, then starts to speak: allow the click a moment to land.
                await WaitFor(() => host.Orchestrator.Uia.IsFocusedPasswordField(), 1500);
                var fgNow = host.Orchestrator.Windows.Foreground();
                bool seenAsPassword = host.Orchestrator.Uia.IsFocusedPasswordField();
                string? pw = await Task.Run(() => tools.TypeDictation("my secret"));
                Add("dictation: nothing is typed into a password box", pw != null && pw.Contains("password") && (int?)State()?["secretLength"] == 0,
                    $"{pw ?? "typed"}; click: {FirstLines(r.Text, 1)}; in front \"{fgNow.Title}\"; seen as password={seenAsPassword}; note now \"{Note()}\"");
                r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{note.Id}}"},{"do":"key","keys":"ctrl+a"},{"do":"type","text":"set works"}],"look_after":false}""");
                await WaitFor(() => Note() == "set works", 1500);
            }

            // A window of another app comes to the front without Claude having seen it. Text must not go there.
            string intruderState = Path.Combine(outDir, "intruder-state.json");
            using (var intruder = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--testpad", intruderState }, UseShellExecute = false })!)
            {
                try
                {
                    await WaitFor(() => File.Exists(intruderState), 15000);
                    var wm = host.Orchestrator.Windows;
                    await WaitFor(() => wm.List().Any(w => w.Pid == intruder.Id), 5000);
                    var intruderWindow = wm.List().FirstOrDefault(w => w.Pid == intruder.Id);
                    if (intruderWindow != null) wm.Focus(intruderWindow.Handle);
                    bool inFront = await WaitFor(() => wm.Foreground().Pid == intruder.Id, 3000);
                    r = await Tool("act", """{"steps":[{"do":"type","text":"stray text"}],"look_after":false}""");
                    await Task.Delay(300);
                    string intruderText = "<none>";
                    try { intruderText = (string?)JsonNode.Parse(File.ReadAllText(intruderState))?["text"] ?? "<none>"; } catch { }
                    Add("safety: text is not typed into a window that came to the front unseen",
                        inFront && r.IsError && r.Text.Contains("active window is now") && intruderText == "" && Note() == "set works",
                        $"in front={inFront}; other window got \"{intruderText}\"; note=\"{Note()}\"; {FirstLines(r.Text, 1)}");
                }
                finally
                {
                    try { intruder.Kill(); } catch { }
                }
            }
            await Tool("windows", """{"action":"focus","window":"Claudive TestPad"}""");

            confirmAnswer = false;
            r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{delete.Id}}"}],"look_after":false}""");
            Add("safety: a risky button asks first, and no means no", r.IsError && confirmsAsked.Any(q => q.Contains("Delete all")) && (bool?)State()?["deleted"] == false, FirstLines(r.Text, 2));
            confirmAnswer = true;
            r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{delete.Id}}"}],"look_after":false}""");
            await WaitFor(() => (bool?)State()?["deleted"] == true, 1000); // a direct press returns before the app has handled it
            Add("safety: after yes, the risky click goes through", !r.IsError && (bool?)State()?["deleted"] == true, FirstLines(r.Text, 1));

            // ---- opening an app that is already running shows its window, also when it is minimized
            {
                var tools = host.Orchestrator.Tools;
                var wm = host.Orchestrator.Windows;
                string exe = Environment.ProcessPath!, asJson = JsonSerializer.Serialize(exe);
                Claudive.Core.Desktop.WindowInfo? Pad() => wm.List().FirstOrDefault(x => x.Pid == pad.Id && x.Title == "Claudive TestPad");
                int Copies() => Process.GetProcesses().Count(p => p.ProcessName == Path.GetFileNameWithoutExtension(exe));
                async Task<bool> Hide() { wm.Minimize(Pad()!.Handle); return await WaitFor(() => Pad() is { Minimized: true, Foreground: false }, 2000); }
                bool Shown() => Pad() is { Minimized: false, Foreground: true };

                int copies = Copies();
                bool tucked = await Hide();
                var o1 = await Tool("open", $$"""{"target":{{asJson}}}""");
                await WaitFor(Shown, 1500);
                Add("open: an app minimized on the taskbar is brought back, not started again", tucked && !o1.IsError && Shown() && Copies() == copies && o1.Text.Contains("already open"),
                    $"minimized={tucked}, in front={Shown()}, programs {copies}->{Copies()}: {FirstLines(o1.Text, 1)}");

                tucked = await Hide();
                bool wasOpen = false;
                string? problem = await Task.Run(() => tools.QuickOpen(exe, "TestPad", "", newWindow: false, out wasOpen));
                await WaitFor(Shown, 1500);
                Add("open: the same without Claude", tucked && problem == null && wasOpen && Shown() && Copies() == copies, $"minimized={tucked}, already open={wasOpen}, in front={Shown()}, programs {copies}->{Copies()} {problem}");

                // Keys meant for a new window must not land in the user's open work, and the task is not reported as done.
                string noteBefore = Note();
                var offered = tools.FinishOffered;
                string? finished = null;
                tools.FinishOffered = t => finished = t;
                try
                {
                    var o2 = await Tool("open", $$"""{"target":{{asJson}},"then":[{"do":"key","keys":"end"},{"do":"type","text":"stray"}],"done":"Typed it."}""");
                    await Task.Delay(300);
                    Add("open: steps for a new window are not run in one that was in use", !o2.IsError && o2.Text.Contains("were not run") && Note() == noteBefore && finished == null,
                        $"note \"{noteBefore}\"->\"{Note()}\", reported done: {finished ?? "no"}: {FirstLines(o2.Text, 1)}");
                }
                finally { tools.FinishOffered = offered; }

                // Typing in the bar hands the keyboard back afterwards. An app minimized meanwhile must not come up again.
                await Task.Delay(800); // long enough to be noted as the app last used
                tucked = await Hide();
                await host.Bar.Dispatcher.InvokeAsync(() => wm.Focus(new System.Windows.Interop.WindowInteropHelper(host.Bar).Handle));
                bool barHasKeys = await WaitFor(() => wm.IsOwnWindow(wm.Foreground().Handle), 1500);
                wm.ReturnFocusToUserApp();
                await Task.Delay(400);
                Add("minimized apps stay minimized when the bar hands the keyboard back", tucked && barHasKeys && Pad() is { Minimized: true }, $"minimized={tucked}, bar had the keyboard={barHasKeys}, still minimized={Pad()?.Minimized}");
                await Tool("open", $$"""{"target":{{asJson}}}""");
                await WaitFor(Shown, 1500);

                // Programs that run commands are not started, whatever name is used for them.
                int Shells() => Process.GetProcesses().Count(p => p.ProcessName is "WindowsTerminal" or "wt");
                bool terminalOpen = Shells() > 0;
                int shells = Shells();
                var replies = new List<string>();
                bool refusedAll = true;
                foreach (var name in new[] { "terminal", "windows terminal", "command prompt", "cmd", "powershell" })
                {
                    if (terminalOpen) break; // an open one would only be brought to the front
                    var o3 = await Tool("open", $$"""{"target":"{{name}}"}""");
                    refusedAll &= o3.IsError && o3.Text.Contains("runs commands");
                    replies.Add(name + ": " + FirstLines(o3.Text, 1));
                }
                await Task.Delay(500);
                Add("safety: Terminal and Command Prompt are not started under any of their names", refusedAll && Shells() == shells,
                    terminalOpen ? "not checked, a Terminal was open already" : string.Join(" | ", replies));
            }

            // ---- pressing by name, with no Claude step and no mouse
            {
                var tools = host.Orchestrator.Tools;
                var wm = host.Orchestrator.Windows;
                Task<string?> Press(string words) => tools.RunQuickAsync(Claudive.Core.Agent.QuickCommands.Parse(words)!, CancellationToken.None);
                (int X, int Y) Pointer() => new Claudive.Core.Input.InputDriver().CursorPosition();
                int At(string key) => (int?)State()?[key] ?? -1;

                var from = Pointer();
                int count0 = Count();
                var clock = Stopwatch.StartNew();
                string? s1 = await Press("Click the Press me button.");
                long tookMs = clock.ElapsedMilliseconds;
                await WaitFor(() => Count() == count0 + 1, 1000);
                Add("press by name: one clear match is pressed here, and the pointer stays where it was", s1 == "Pressed Press me." && Count() == count0 + 1 && Pointer() == from,
                    $"\"{s1}\" in {tookMs} ms, count {count0}->{Count()}, pointer {from}->{Pointer()}");

                int many0 = Count();
                for (int i = 0; i < 25; i++) await Press("click press me");
                await WaitFor(() => Count() >= many0 + 25, 1500);
                await Task.Delay(200);
                Add("press by name: 25 presses in a row, none lost and none doubled", Count() == many0 + 25, $"{Count() - many0} of 25");

                string? s2 = await Press("tap Loud"), s3 = await Press("click big text");
                await WaitFor(() => (bool?)State()?["loud"] == true && (bool?)State()?["big"] == true, 1000);
                Add("press by name: a tick box and a choice", s2 != null && s3 != null && (bool?)State()?["loud"] == true && (bool?)State()?["big"] == true, $"{s2} {s3}");

                string? ok = await Press("press OK"), copy = await Press("click Copy"), missing = await Press("click Banana");
                await Task.Delay(200);
                Add("press by name: OK, two of the same name, and no match are left to Claude", ok == null && copy == null && missing == null && At("ok") == 0 && At("copied") == 0,
                    $"ok={At("ok")} copied={At("copied")} replies: {ok ?? "-"}, {copy ?? "-"}, {missing ?? "-"}");

                clock.Restart();
                string? s4 = await Press("click pop up");
                tookMs = clock.ElapsedMilliseconds;
                await WaitFor(() => At("popups") == 1, 1500);
                bool shown = await WaitFor(() => wm.List().Any(x => x.Title == "Claudive TestPad pop-up"), 1500);
                await WaitFor(() => !wm.List().Any(x => x.Title == "Claudive TestPad pop-up"), 4000);
                await Task.Delay(300);
                Add("press by name: a pop-up that holds the press does not hold Claudive, and it is pressed once", s4 == "Pressed Pop up." && tookMs < 1600 && shown && At("popups") == 1,
                    $"\"{s4}\" in {tookMs} ms, pop-ups {At("popups")}");
                await Tool("windows", """{"action":"focus","window":"Claudive TestPad"}""");

                confirmAnswer = false;
                int asked0; lock (confirmsAsked) asked0 = confirmsAsked.Count;
                string? s5 = await Press("click delete all");
                int asked1; lock (confirmsAsked) asked1 = confirmsAsked.Count;
                confirmAnswer = true;
                Add("press by name: a risky name asks first, and no means no", asked1 == asked0 + 1 && s5 == "Okay, I didn't press Delete all.", $"asked {asked1 - asked0}: \"{s5}\"");

                // Two windows of the same app: "close" means the one in front, not the one last switched to by voice.
                string secondState = Path.Combine(outDir, "second-state.json");
                using var second = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--testpad", secondState }, UseShellExecute = false })!;
                try
                {
                    await WaitFor(() => wm.List().Any(x => x.Pid == second.Id), 15000);
                    wm.Focus(wm.List().First(x => x.Pid == pad.Id && x.Title == "Claudive TestPad").Handle);
                    await WaitFor(() => wm.Foreground().Pid == pad.Id, 2000);
                    await tools.RunQuickAsync(Claudive.Core.Agent.QuickCommands.Parse("switch to testpad")!, CancellationToken.None);
                    wm.Focus(wm.List().First(x => x.Pid == second.Id).Handle);
                    bool front = await WaitFor(() => wm.Foreground().Pid == second.Id, 2000);
                    string? closed = await tools.RunQuickAsync(Claudive.Core.Agent.QuickCommands.Parse("close testpad")!, CancellationToken.None);
                    bool gone = await WaitFor(() => second.HasExited, 3000);
                    Add("close: with two windows of one app, the one in front is closed", front && gone && !pad.HasExited, $"in front={front}, second closed={gone}, first open={!pad.HasExited}: {closed}");
                }
                finally { try { second.Kill(); } catch { } }
                await Tool("windows", """{"action":"focus","window":"Claudive TestPad"}""");
            }

            // ---- watching the screen: what changed, waiting on the PC, and watching in the background
            r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{note.Id}}"}]}""");
            string changesLine = r.Text.Split('\n').FirstOrDefault(l => l.StartsWith("Changes:")) ?? "";
            Add("act: says what changed", !r.IsError && changesLine.Length > 0, changesLine);

            var w1 = await Tool("wait", """{"until":"window","text":"Claudive TestPad","seconds":5}""");
            Add("wait: a window that is open is found at once", !w1.IsError && w1.Text.StartsWith("Done waiting"), FirstLines(w1.Text, 1));
            var waitClock = Stopwatch.StartNew();
            var w2 = await Tool("wait", """{"until":"text","text":"zzz never shown zzz","seconds":2}""");
            Add("wait: gives up after its time", !w2.IsError && w2.Text.StartsWith("Waited") && waitClock.Elapsed.TotalSeconds is >= 1.8 and < 9,
                $"{waitClock.Elapsed.TotalSeconds:0.0} s: {FirstLines(w2.Text, 1)}");
            var w3 = await Tool("wait", """{"until":"text","text":"Press me","seconds":5}""");
            Add("wait: finds text inside the window in front", !w3.IsError && w3.Text.StartsWith("Done waiting"), FirstLines(w3.Text, 1));
            var changeWait = Tool("wait", $$"""{"until":"change","area":[{{note.X - 160}},{{note.Y - 20}},{{note.X + 160}},{{note.Y + 20}}],"seconds":8}""");
            await Task.Delay(700);
            await Tool("act", $$"""{"steps":[{"do":"click","el":"{{note.Id}}"},{"do":"key","keys":"ctrl+a"},{"do":"type","text":"WWWWWWWWWWWWWWWWWWWWWWWW changed"}],"look_after":false}""");
            var w4 = await changeWait;
            Add("wait: notices when an area changes", !w4.IsError && w4.Text.StartsWith("Done waiting"), FirstLines(w4.Text, 1));
            await Tool("act", $$"""{"steps":[{"do":"set","el":"{{note.Id}}","text":"set works"}],"look_after":false}""");

            bool? watchHappened = null;
            string watchText = "";
            host.Orchestrator.Tools.WatchEnded += (ok, t) => { watchHappened = ok; watchText = t; };
            var wa = await Tool("watch", """{"until":"window","text":"Claudive TestPad","message":"The TestPad is open.","minutes":1}""");
            await WaitFor(() => watchHappened != null, 5000);
            Add("watch: tells the user when it happens", !wa.IsError && watchHappened == true && watchText == "The TestPad is open.", $"{FirstLines(wa.Text, 1)} -> {watchHappened} \"{watchText}\"");
            var wb = await Tool("watch", """{"until":"window","text":"zzz never open zzz","message":"never","minutes":1}""");
            bool watchRunning = host.Orchestrator.Tools.BackgroundWatching;
            host.Orchestrator.Tools.StopBackgroundWatch();
            Add("watch: runs in the background until stopped", !wb.IsError && watchRunning && !host.Orchestrator.Tools.BackgroundWatching);

            settings.BeforeSending = "countdown";
            var cf1 = await Tool("confirm", """{"question":"Send \"hi\" to Sam?","kind":"send"}""");
            var cf2 = await Tool("confirm", """{"question":"Buy the book?","kind":"buy"}""");
            var cf3 = await Tool("confirm", """{"question":"Delete the draft?","kind":"delete"}""");
            settings.BeforeSending = "ask";
            bool counted;
            lock (confirmsAsked) counted = confirmsAsked.Contains("countdown: Send \"hi\" to Sam?") && confirmsAsked.Contains("Buy the book?") && confirmsAsked.Contains("Delete the draft?");
            Add("confirm: a send counts down when chosen; buying and deleting still ask", counted && !cf1.IsError && !cf2.IsError && !cf3.IsError,
                string.Join(" | ", confirmsAsked.TakeLast(3)));

            r = await Tool("open", """{"target":"powershell"}""");
            Add("safety: open refuses a command shell", r.IsError && r.Text.Contains("runs commands"), FirstLines(r.Text, 1));

            var frame = ScreenFrame.Create(0, ScreenCapture.MonitorBounds()[0], settings.ScreenshotMaxEdge);
            var barPoint = host.Bar.PointToScreen(new System.Windows.Point(host.Bar.ActualWidth / 2, 40));
            var barImage = frame.ToImage((int)barPoint.X, (int)barPoint.Y);
            r = await Tool("act", $$"""{"steps":[{"do":"click","x":{{barImage.X}},"y":{{barImage.Y}}}],"look_after":false}""");
            Add("safety: Claudive will not click its own bar", r.IsError && r.Text.Contains("own window"), FirstLines(r.Text, 1));

            int countBeforeTeach = Count();
            settings.WorkMode = "teach";
            r = await Tool("act", $$"""{"steps":[{"do":"click","el":"{{press.Id}}"}],"look_after":false}""");
            Add("teach mode: acting is off", r.IsError && Count() == countBeforeTeach, FirstLines(r.Text, 1));

            // ---- overlay
            var ann = await Tool("annotate", $$"""{"shapes":[{"type":"circle","el":"{{press.Id}}","text":"Click here"},{"type":"arrow","from":[{{press.X + 220}},{{press.Y + 120}}],"to":[{{note.X}},{{note.Y}}],"color":"blue"},{"type":"highlight","el":"{{note.Id}}","color":"green"}],"seconds":20}""");
            var say = await Tool("say", """{"text":"This is a Claudive caption. The self-test is running."}""");
            await Task.Delay(700);
            using (var shot = ScreenCapture.Capture(ScreenFrame.Create(0, ScreenCapture.MonitorBounds()[0], 1600)))
                File.WriteAllBytes(Path.Combine(outDir, "overlay.jpg"), ScreenCapture.ToJpeg(shot, 85));
            Add("annotate and say are accepted", !ann.IsError && !say.IsError, ann.Text + say.Text);
            settings.WorkMode = "do";

            {
                // ---- Phase B: new shapes, the × on a drawing (real click), "clear the drawings", the default color
                settings.DrawColor = "green";
                var nb = await Tool("annotate", $$"""{"shapes":[{"type":"underline","el":"{{note.Id}}","text":"Type here"},{"type":"number","el":"{{press.Id}}","text":"1"},{"type":"number","x":{{press.X + 140}},"y":{{press.Y}},"text":"2"}],"seconds":20}""");
                await Task.Delay(600);
                var ov = host.OverlaysForTest;
                int groups = ov.Sum(o => o.MarkGroups);
                var closer = ov.SelectMany(o => o.Closers).FirstOrDefault();
                using (var shot = ScreenCapture.Capture(ScreenFrame.Create(0, ScreenCapture.MonitorBounds()[0], 1600)))
                    File.WriteAllBytes(Path.Combine(outDir, "overlay-shapes.jpg"), ScreenCapture.ToJpeg(shot, 85));
                bool xGone = false;
                if (closer != null)
                {
                    var cp = closer.Button.PointToScreen(new System.Windows.Point(closer.Button.ActualWidth / 2, closer.Button.ActualHeight / 2));
                    await Task.Run(() => host.Orchestrator.Input.Click((int)cp.X, (int)cp.Y, ClaudiveMouse.Left, 1, [], CancellationToken.None));
                    await Task.Delay(400);
                    xGone = ov.Sum(o => o.MarkGroups) == 0 && !ov.SelectMany(o => o.Closers).Any();
                }
                await Tool("annotate", $$"""{"shapes":[{"type":"circle","el":"{{press.Id}}"}],"seconds":20}""");
                await Task.Delay(300);
                int before = ov.Sum(o => o.MarkGroups);
                bool phraseOk = Claudive.Core.Voice.VoiceRouter.AppCommandFor("Clear the drawings.") == "drawings";
                host.ClearDrawings();
                await Task.Delay(300);
                bool cleared = ov.Sum(o => o.MarkGroups) == 0;
                settings.DrawColor = "orange";
                Add("drawings: underline and number shapes, × removes one on a real click, \"clear the drawings\" removes all",
                    !nb.IsError && groups == 1 && closer != null && xGone && before == 1 && phraseOk && cleared,
                    $"tool error {nb.IsError}, drawings {groups}, × shown {closer != null}, × click removed it {xGone}, again {before}, phrase {phraseOk}, cleared {cleared}");
            }
            {
                // ---- Phase B: a caption next to Claude's work, then larger and yellow
                var scr0 = ScreenCapture.MonitorBounds()[0];
                settings.ToastDo = 5;
                settings.CaptionPlace = "near";
                var spot = new System.Drawing.Point(scr0.X + 420, scr0.Y + 300);
                host.ShowClick(spot.X, spot.Y);
                host.ShowCaption("Clicked Save. Your file is saved.", speak: false);
                await Task.Delay(500);
                var placed = host.Toast.Placed;
                bool near = placed.Top > spot.Y && placed.Top - spot.Y < 120 && placed.Left <= spot.X && placed.Right > spot.X;
                var area = System.Drawing.Rectangle.Intersect(scr0, new System.Drawing.Rectangle(spot.X - 120, spot.Y - 80, 760, 260));
                using (var cb = ScreenCapture.CaptureScaled(area, area.Size)) File.WriteAllBytes(Path.Combine(outDir, "caption-near.jpg"), ScreenCapture.ToJpeg(cb, 90));
                int normalHeight = placed.Height;

                bool bigger = Claudive.Core.Voice.VoiceRouter.AppCommandFor("make the captions bigger") == "caption:bigger"
                              && Claudive.Core.Voice.VoiceRouter.AppCommandFor("Make the captions yellow.") == "caption:color:yellow"
                              && Claudive.Core.Voice.VoiceRouter.AppCommandFor("make the text bigger") == null;   // the page in front, not the captions
                settings.CaptionSize = "larger";
                settings.CaptionColor = "yellow";
                host.ShowCaption("Clicked Save. Your file is saved.", speak: false);
                await Task.Delay(500);
                var placed2 = host.Toast.Placed;
                area = System.Drawing.Rectangle.Intersect(scr0, new System.Drawing.Rectangle(spot.X - 120, spot.Y - 80, 900, 300));
                using (var cb = ScreenCapture.CaptureScaled(area, area.Size)) File.WriteAllBytes(Path.Combine(outDir, "caption-large.jpg"), ScreenCapture.ToJpeg(cb, 90));
                bool grew = placed2.Height > normalHeight;

                settings.CaptionPlace = "bottom";
                host.ShowCaption("Back at the bottom.", speak: false);
                await Task.Delay(400);
                bool bottom = host.Toast.Placed.Bottom > scr0.Bottom - 200;
                host.Toast.Dismiss();
                settings.CaptionSize = "normal";
                settings.CaptionColor = "white";
                settings.ToastDo = 1;
                Add("captions: next to Claude's work, larger and yellow, phrases, back at the bottom",
                    near && grew && bigger && bottom,
                    $"spot {spot}, caption {placed}, near {near}; larger height {placed2.Height} vs {normalHeight}; phrases {bigger}; bottom {bottom}");
            }

            // The bar can be kept out of captures. Compare its area with the setting on and off.
            // The strip sampled is the top of the orange Send button, which no dark app behind the bar looks like.
            var send = (System.Windows.FrameworkElement)host.Bar.FindName("SendButton");
            var sendA = send.PointToScreen(new System.Windows.Point(8, 4));
            var sendB = send.PointToScreen(new System.Windows.Point(send.ActualWidth - 8, 9));
            var barRect = System.Drawing.Rectangle.FromLTRB((int)sendA.X, (int)sendA.Y, (int)sendB.X, (int)sendB.Y);
            var visible = ScreenCapture.Thumb(barRect);
            settings.HideFromCapture = true;
            host.Bar.ApplyCaptureSetting();
            await Task.Delay(250);
            var hidden = ScreenCapture.Thumb(barRect);
            settings.HideFromCapture = false;
            host.Bar.ApplyCaptureSetting();
            Add("privacy: the bar can be hidden from screen capture", ScreenCapture.Difference(visible, hidden) > 0.8,
                $"changed share {ScreenCapture.Difference(visible, hidden):0.00}");

            // ---- pictures of the parts a person answers to, saved for a look afterwards
            await Tool("annotate", """{"shapes":[],"clear":true}""");
            byte[] BarShot()
            {
                var a1 = host.Bar.PointToScreen(new System.Windows.Point(0, 0));
                var b1 = host.Bar.PointToScreen(new System.Windows.Point(host.Bar.ActualWidth, host.Bar.ActualHeight));
                var rect = System.Drawing.Rectangle.FromLTRB((int)a1.X, (int)a1.Y, (int)b1.X, (int)b1.Y);
                using var bmp = ScreenCapture.CaptureScaled(rect, rect.Size);
                return ScreenCapture.ToJpeg(bmp, 88);
            }
            // ---- the confirm question, in a window of its own
            byte[] ConfirmShot()
            {
                var a1 = host.Confirm.PointToScreen(new System.Windows.Point(0, 0));
                var b1 = host.Confirm.PointToScreen(new System.Windows.Point(host.Confirm.ActualWidth, host.Confirm.ActualHeight));
                var rect = System.Drawing.Rectangle.FromLTRB((int)a1.X, (int)a1.Y, (int)b1.X, (int)b1.Y);
                using var bmp = ScreenCapture.CaptureScaled(rect, rect.Size);
                return ScreenCapture.ToJpeg(bmp, 90);
            }
            bool ConfirmOnTop()
            {
                nint h = new System.Windows.Interop.WindowInteropHelper(host.Confirm).Handle;
                return h != 0 && host.Confirm.IsVisible && (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE) & 0x8) != 0;
            }
            {
                using var c1 = new CancellationTokenSource();
                var asked = host.Confirm.Ask("Delete the folder \"old_rendered_video\" for good?", 20, c1.Token);
                await Task.Delay(600);
                File.WriteAllBytes(Path.Combine(outDir, "confirm-window.jpg"), ConfirmShot());
                bool separate = ConfirmOnTop() && host.Confirm.Pending;
                host.Confirm.Answer(false);
                bool deny = await asked == false && !host.Confirm.IsVisible;

                using var c2 = new CancellationTokenSource();
                asked = host.Confirm.Ask("Send the email to the team?", 20, c2.Token);
                await Task.Delay(200);
                host.Confirm.Answer(true);
                bool allow = await asked == true;

                using var c3 = new CancellationTokenSource();
                asked = host.Confirm.Ask("Buy the item?", 1, c3.Token);
                bool timeout = await asked == false && !host.Confirm.IsVisible;

                using var c4 = new CancellationTokenSource();
                asked = host.Confirm.Ask("Install the app?", 20, c4.Token);
                await Task.Delay(200);
                c4.Cancel();
                bool cancelled = false;
                try { await asked; } catch (OperationCanceledException) { cancelled = true; }
                await Task.Delay(100);
                cancelled &= !host.Confirm.IsVisible;
                // Real mouse clicks, as a person makes them: on the word, and near the button's edge.
                async Task<bool?> ClickAnswer(System.Windows.Controls.Button button, double fx, double fy)
                {
                    using var cc = new CancellationTokenSource();
                    var q = host.Confirm.Ask("Send this email to the team?", 20, cc.Token);
                    await Task.Delay(400);
                    var pt = button.PointToScreen(new System.Windows.Point(button.ActualWidth * fx, button.ActualHeight * fy));
                    await Task.Run(() => host.Orchestrator.Input.Click((int)pt.X, (int)pt.Y, ClaudiveMouse.Left, 1, [], CancellationToken.None));
                    var done = await Task.WhenAny(q, Task.Delay(1500));
                    if (done != q) { host.Confirm.Answer(false); await q; return null; }
                    return await q;
                }
                {
                    using var ch = new CancellationTokenSource();
                    var q = host.Confirm.Ask("Send this email to the team?", 20, ch.Token);
                    await Task.Delay(300);
                    host.Confirm.ShowHeard("Hello.");
                    await Task.Delay(500);
                    File.WriteAllBytes(Path.Combine(outDir, "confirm-heard.jpg"), ConfirmShot());
                    string? line = host.Confirm.HeardLine;
                    host.Confirm.Answer(false);
                    await q;
                    using var ch2 = new CancellationTokenSource();
                    q = host.Confirm.Ask("Delete the file?", 20, ch2.Token);
                    await Task.Delay(100);
                    bool clearedForNext = host.Confirm.HeardLine == null;
                    host.Confirm.Answer(false);
                    await q;
                    Add("confirm window: a misheard answer is shown, and cleared for the next question", line != null && line.Contains("Hello") && clearedForNext, line ?? "not shown");
                }
                {
                    // ---- toasts: smaller text, the time from Settings, stays under the mouse, a real click on ×, off switch, voice phrase
                    var input = host.Orchestrator.Input;
                    var scr = ScreenCapture.MonitorBounds()[0];
                    await Task.Run(() => input.MoveTo(scr.X + 150, scr.Y + 150, CancellationToken.None));
                    host.Settings.ShowToasts = true;
                    host.Settings.ToastDo = 1;
                    host.ShowCaption("Typed lantern in a new Notepad tab.", speak: false);
                    await Task.Delay(350);
                    bool shown = host.Toast.Shown != null;
                    var a2 = host.Toast.PointToScreen(new System.Windows.Point(0, 0));
                    var b2 = host.Toast.PointToScreen(new System.Windows.Point(host.Toast.ActualWidth, host.Toast.ActualHeight));
                    var trect = System.Drawing.Rectangle.FromLTRB((int)a2.X, (int)a2.Y, (int)b2.X, (int)b2.Y);
                    using (var tb = ScreenCapture.CaptureScaled(trect, trect.Size)) File.WriteAllBytes(Path.Combine(outDir, "toast.jpg"), ScreenCapture.ToJpeg(tb, 92));
                    await Task.Delay(1100);
                    bool goneAfterOne = host.Toast.Shown == null;

                    host.ShowCaption("Opened WhatsApp.", speak: false);
                    await Task.Delay(200);
                    var mid = host.Toast.PointToScreen(new System.Windows.Point(host.Toast.ActualWidth * 0.35, host.Toast.ActualHeight / 2));
                    await Task.Run(() => input.MoveTo((int)mid.X, (int)mid.Y, CancellationToken.None));
                    await Task.Delay(1700);
                    bool staysUnderMouse = host.Toast.Shown != null;
                    await Task.Run(() => input.MoveTo(scr.X + 150, scr.Y + 150, CancellationToken.None));
                    await Task.Delay(1400);
                    bool goesAfterLeave = host.Toast.Shown == null;

                    host.Settings.ToastDo = 5;
                    host.ShowCaption("Closed Calculator.", speak: false);
                    await Task.Delay(300);
                    var x = host.Toast.CloseButton;
                    var xp = x.PointToScreen(new System.Windows.Point(x.ActualWidth / 2, x.ActualHeight / 2));
                    await Task.Run(() => input.Click((int)xp.X, (int)xp.Y, ClaudiveMouse.Left, 1, [], CancellationToken.None));
                    await Task.Delay(300);
                    bool closedByClick = host.Toast.Shown == null;
                    await Task.Run(() => input.MoveTo(scr.X + 150, scr.Y + 150, CancellationToken.None));

                    host.Settings.ShowToasts = false;
                    host.ShowCaption("This should not show.", speak: false);
                    await Task.Delay(300);
                    bool offHides = host.Toast.Shown == null;
                    host.Settings.ShowToasts = true;
                    host.Settings.ToastDo = 1;

                    // Each mode has its own time; Teach and Ask can stay until the next toast.
                    var defaults = new AppSettings();
                    bool modeTimes = defaults.ToastSecondsFor("do") == 1 && defaults.ToastSecondsFor("teach") == 5 && defaults.ToastSecondsFor("ask") == 3
                                     && AppSettings.CleanToastTime(0, 1, false) == 1 && AppSettings.CleanToastTime(0, 5, true) == 0;
                    host.Settings.WorkMode = "teach";
                    host.Settings.ToastTeach = AppSettings.UntilNextToast;
                    host.ShowCaption("Step 2: draw two pointed ears on top of the head.", speak: false);
                    await Task.Delay(2500);
                    bool untilNext = host.Toast.Shown != null;
                    host.ShowCaption("Step 3: draw the eyes.", speak: false);
                    await Task.Delay(300);
                    untilNext &= host.Toast.Shown == "Step 3: draw the eyes.";
                    host.Toast.Dismiss();
                    host.Settings.ToastTeach = 5;
                    host.Settings.WorkMode = "do";
                    bool phrase = modeTimes && untilNext && Claudive.Core.Voice.VoiceRouter.AppCommandFor("Close the message.") == "toast:close"
                                  && Claudive.Core.Voice.VoiceRouter.AppCommandFor("dismiss") == "toast:close";
                    Add("toast: shows, goes after 1 s, stays under the mouse, × closes it on a real click, can be turned off, \"close the message\" closes it",
                        shown && goneAfterOne && staysUnderMouse && goesAfterLeave && closedByClick && offHides && phrase,
                        $"shown={shown}, gone after 1 s={goneAfterOne}, stays under mouse={staysUnderMouse}, goes after leaving={goesAfterLeave}, × click={closedByClick}, off={offHides}, phrase={phrase}");
                }
                bool? allowWord = await ClickAnswer(host.Confirm.AllowButton, 0.5, 0.5);
                bool? allowEdge = await ClickAnswer(host.Confirm.AllowButton, 0.1, 0.25);
                bool? denyWord = await ClickAnswer(host.Confirm.DenyButton, 0.5, 0.5);
                Add("confirm window: real mouse clicks on Allow (word and edge) and Deny are received",
                    allowWord == true && allowEdge == true && denyWord == false,
                    $"allow on the word={allowWord?.ToString() ?? "not received"}, allow near the edge={allowEdge?.ToString() ?? "not received"}, deny={denyWord?.ToString() ?? "not received"}");

                Add("confirm window: its own window on top; Deny is no, Allow is yes, no answer is no, Stop takes it down",
                    separate && deny && allow && timeout && cancelled,
                    $"own window on top={separate}, deny={deny}, allow={allow}, timeout={timeout}, stop={cancelled}");
            }
            host.Bar.SetLive("open chrome and go to my em");
            await Task.Delay(300);
            File.WriteAllBytes(Path.Combine(outDir, "bar-live.jpg"), BarShot());
            host.Bar.SetLive("");
            host.Bar.ShowSetup(Claudive.Core.Agent.Orchestrator.NotSignedIn);
            await Task.Delay(400);
            File.WriteAllBytes(Path.Combine(outDir, "bar-setup.jpg"), BarShot());
            host.Bar.ShowSetup(null);

            var settingsWindow = new SettingsWindow(settings, "Windows built-in") { Topmost = true };
            settingsWindow.Show();
            await Task.Delay(700);
            {
                var a2 = settingsWindow.PointToScreen(new System.Windows.Point(0, 0));
                var b2 = settingsWindow.PointToScreen(new System.Windows.Point(settingsWindow.ActualWidth, settingsWindow.ActualHeight));
                var rect = System.Drawing.Rectangle.FromLTRB((int)a2.X - 10, (int)a2.Y - 40, (int)b2.X + 10, (int)b2.Y + 10);
                using var bmp = ScreenCapture.CaptureScaled(rect, rect.Size);
                File.WriteAllBytes(Path.Combine(outDir, "settings.jpg"), ScreenCapture.ToJpeg(bmp, 85));
            }
            settingsWindow.Close();

            // ---- always on top: the pin sets and clears the window's "topmost" style
            nint barHwnd = new System.Windows.Interop.WindowInteropHelper(host.Bar).Handle;
            bool IsTopmost() => (Native.GetWindowLongPtr(barHwnd, Native.GWL_EXSTYLE) & 0x8) != 0; // WS_EX_TOPMOST
            host.Bar.SetPinned(true);
            await Task.Delay(150);
            bool onTop = IsTopmost();
            host.Bar.SetPinned(false);
            await Task.Delay(150);
            bool notOnTop = !IsTopmost();
            host.Bar.SetPinned(true);
            Add("always on top: the pin turns it on and off", onTop && notOnTop, $"pinned={onTop}, unpinned stays on top={!notOnTop}");

            // ---- a question comes to the front even with the pin off
            host.Bar.SetPinned(false);
            await Task.Delay(150);
            using (var cts = new CancellationTokenSource())
            {
                var asked = host.Confirm.Ask("Delete the \"old_rendered_video\" folder?", 20, cts.Token);
                await Task.Delay(200);
                bool upWhileAsking = ConfirmOnTop();
                bool barLeftAlone = !IsTopmost();
                host.Confirm.Answer(false);
                await asked;
                await Task.Delay(150);
                Add("confirm: the question is on top even when the pin is off, and the bar is left as it was", upWhileAsking && barLeftAlone && !IsTopmost(),
                    $"question on top={upWhileAsking}, bar unpinned while asking={barLeftAlone}, bar unpinned after={!IsTopmost()}");
            }
            host.Bar.SetPinned(true);

            // ---- the line around the screen is off unless chosen
            settings.ShowScreenEdge = false;
            host.ApplyActing(true);
            await Task.Delay(150);
            bool edgeOff = !host.ScreenEdgeShown;
            settings.ShowScreenEdge = true;
            host.ApplyActing(true);
            await Task.Delay(150);
            bool edgeOn = host.ScreenEdgeShown;
            host.ApplyActing(false);
            settings.ShowScreenEdge = false;
            Add("screen edge: off by default, on when chosen in Settings", edgeOff && edgeOn, $"off-by-default={edgeOff}, shown-when-on={edgeOn}");

            // ---- the small floating orb
            byte[] OrbShot()
            {
                var a1 = host.Orb.PointToScreen(new System.Windows.Point(0, 0));
                var b1 = host.Orb.PointToScreen(new System.Windows.Point(host.Orb.ActualWidth, host.Orb.ActualHeight));
                var rect = System.Drawing.Rectangle.FromLTRB((int)a1.X - 20, (int)a1.Y - 20, (int)b1.X + 20, (int)b1.Y + 20);
                using var bmp = ScreenCapture.CaptureScaled(rect, rect.Size);
                return ScreenCapture.ToJpeg(bmp, 90);
            }
            settings.OrbLeft = settings.OrbTop = null;
            host.Collapse();
            await Task.Delay(400);
            bool collapsed = host.Orb.IsVisible && !host.Bar.IsVisible && settings.Compact;
            File.WriteAllBytes(Path.Combine(outDir, "orb-idle.jpg"), OrbShot());
            host.Orb.SetCapturing(true);
            host.Orb.SetLevel(0.6f);
            host.Orb.SetLabel("open the calculator and", sticky: true);
            await Task.Delay(400);
            File.WriteAllBytes(Path.Combine(outDir, "orb-listening.jpg"), OrbShot());
            host.Orb.SetCapturing(false);
            host.Orb.SetState(AgentState.Acting);
            host.Orb.SetActivity("click Save, type 12 characters");
            await Task.Delay(400);
            File.WriteAllBytes(Path.Combine(outDir, "orb-working.jpg"), OrbShot());
            host.Orb.SetState(AgentState.Idle);
            host.Orb.SetLabel("");

            bool barForQuestion, orbBack;
            using (var cts = new CancellationTokenSource())
            {
                var asked = host.Confirm.Ask("Delete the \"old_rendered_video\" folder?", 20, cts.Token);
                await Task.Delay(300);
                barForQuestion = ConfirmOnTop() && host.Orb.IsVisible && !host.Bar.IsVisible;
                host.Confirm.Answer(false);
                await asked;
                await Task.Delay(300);
                orbBack = host.Orb.IsVisible && !host.Bar.IsVisible && !host.Confirm.IsVisible;
            }
            host.Expand(focus: false);
            await Task.Delay(300);
            bool expanded = host.Bar.IsVisible && !host.Orb.IsVisible && !settings.Compact;
            Add("orb: shrink to the orb, a question shows its own window while the orb stays, open again", collapsed && barForQuestion && orbBack && expanded,
                $"collapsed={collapsed}, question window with orb kept={barForQuestion}, gone after={orbBack}, expanded={expanded}");

            // ---- pictures of the themed menus and windows (looked at by eye, not judged here)
            {
                async Task Snap(string name, System.Drawing.Rectangle rect)
                {
                    await Task.Delay(450);
                    var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                    rect.Intersect(screen);
                    using var bmp = ScreenCapture.CaptureScaled(rect, rect.Size);
                    File.WriteAllBytes(Path.Combine(outDir, name), ScreenCapture.ToJpeg(bmp, 90));
                }
                IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
                {
                    for (int k = 0; k < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); k++)
                    {
                        var c = System.Windows.Media.VisualTreeHelper.GetChild(root, k);
                        if (c is T t) yield return t;
                        foreach (var d in FindAll<T>(c)) yield return d;
                    }
                }
                System.Drawing.Rectangle Frame(Window w)
                {
                    Native.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(w).Handle, out var r);
                    return System.Drawing.Rectangle.FromLTRB(r.Left - 6, r.Top - 6, r.Right + 6, r.Bottom + 6);
                }
                System.Drawing.Rectangle Around(Window w, int extraW, int extraH)
                {
                    var a = w.PointToScreen(new System.Windows.Point(0, 0));
                    var b = w.PointToScreen(new System.Windows.Point(w.ActualWidth, w.ActualHeight));
                    return System.Drawing.Rectangle.FromLTRB((int)a.X - 10, (int)a.Y - 10, (int)b.X + extraW, (int)b.Y + extraH);
                }
                var shots = new List<string>();
                host.Bar.Left = 80; host.Bar.Top = 60;
                await Task.Delay(200);
                host.Bar.MenuButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(300);
                if (host.Bar.LastMenu?.Items[0] is System.Windows.Controls.MenuItem models) models.IsSubmenuOpen = true;
                await Snap("ui-gear-menu.jpg", Around(host.Bar, 260, 380)); shots.Add("gear");
                host.Bar.LastMenu!.IsOpen = false;
                host.Bar.MicButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Snap("ui-mic-menu.jpg", Around(host.Bar, 0, 260)); shots.Add("mic");
                host.Bar.LastMenu!.IsOpen = false;

                // ---- the camera: Claudive's own window, with a stand-in camera (never the real webcam)
                {
                    var hub = host.Orchestrator.Camera;
                    var offTool = await Tool("camera", "{}");
                    await host.CameraCommandAsync("open");
                    var cw = Stopwatch.StartNew();
                    while (cw.ElapsedMilliseconds < 4000 && !(host.CameraWindowForTest?.IsVisible == true && testCamera.Latest != null)) await Task.Delay(50);
                    await Task.Delay(400);
                    var camWin = host.CameraWindowForTest;
                    bool shown = camWin?.IsVisible == true;
                    // The camera window follows Appearance > Show Claudive in screen recordings (on in this test).
                    GetWindowDisplayAffinity(camWin?.Handle ?? 0, out uint shownAffinity);
                    host.Settings.HideFromCapture = true; camWin?.ApplyCaptureSetting();
                    GetWindowDisplayAffinity(camWin?.Handle ?? 0, out uint affinity);
                    host.Settings.HideFromCapture = false; camWin?.ApplyCaptureSetting();
                    affinity = shownAffinity == 0 ? affinity : 0;
                    string barOn = host.Bar.CameraText.Text;
                    if (camWin != null)
                    {
                        camWin.AllowCaptureForTest(true);
                        await Task.Delay(150);
                        await Snap("ui-camera-window.jpg", Around(camWin, 0, 0));
                        camWin.AllowCaptureForTest(false);
                    }
                    await Snap("ui-camera-bar.jpg", Around(host.Bar, 0, 0));
                    host.Bar.CameraButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(300);
                    await Snap("ui-camera-menu.jpg", Around(host.Bar, 0, 200));
                    var camMenu = host.Bar.LastMenu?.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => m.Header as string).ToList() ?? [];
                    host.Bar.LastMenu!.IsOpen = false;
                    await host.CameraCommandAsync("hide");
                    await Task.Delay(200);
                    bool camHidden = camWin?.IsVisible == false && hub.IsOn && host.Bar.CameraText.Text == "On (hidden)";
                    await host.CameraCommandAsync("show");
                    await Task.Delay(200);
                    bool back = camWin?.IsVisible == true;
                    await host.CameraCommandAsync("keep");
                    await Task.Delay(200);
                    bool kept = hub.Mode == Claudive.Core.Camera.CameraMode.KeptOn && host.Bar.CameraText.Text == "Kept on" && hub.SecondsLeft == null;
                    var onTool = await Tool("camera", "{}");
                    await host.CameraCommandAsync("off");
                    await Task.Delay(200);
                    bool off = !hub.IsOn && camWin?.IsVisible == false && host.Bar.CameraText.Text == "Off";
                    // A stop also turns the camera off.
                    await host.CameraCommandAsync("open");
                    await host.Orchestrator.StopAsync();
                    await Task.Delay(300);
                    bool stopOff = !hub.IsOn;
                    Add("camera: window opens, is kept out of screenshots, hides, shows, stays on, and turns off (also on stop)",
                        shown && affinity == 0x11 && barOn == "On" && camHidden && back && kept && off && stopOff && camMenu.Count == 4,
                        $"shown {shown}, out of screenshots {affinity == 0x11}, bar \"{barOn}\", menu [{string.Join(" | ", camMenu)}], hidden {camHidden}, back {back}, kept {kept}, off {off}, stop turns off {stopOff}");
                    Add("camera tool: refused while off, a picture while on",
                        offTool.IsError && offTool.Text.Contains("The camera is off") && !onTool.IsError && onTool.Image is { Length: > 1000 },
                        $"off: {FirstLines(offTool.Text, 1)} | on: {(onTool.Image?.Length ?? 0) / 1024} KB");
                    // ---- Appearance: Claudive in screen recordings, but never in Claude's own screenshots
                    {
                        bool wasHide = host.Settings.HideFromCapture;
                        host.Settings.HideFromCapture = false;
                        host.ApplyCaptureEverywhere();
                        host.Bar.ApplyCaptureSetting();
                        await Task.Delay(200);
                        var own = Claudive.Core.Screen.OwnWindows.List();
                        bool allShown = own.Count > 0 && own.All(h => GetWindowDisplayAffinity(h, out uint a1) && a1 == 0);
                        bool hiddenForClaude, backAfter;
                        using (Claudive.Core.Screen.OwnWindows.HideForCapture())
                            hiddenForClaude = own.All(h => GetWindowDisplayAffinity(h, out uint a2) && a2 == 0x11);
                        backAfter = own.All(h => GetWindowDisplayAffinity(h, out uint a3) && a3 == 0);
                        // Pixels, not just flags: the bar's area with and without the hiding step.
                        var recArea = System.Drawing.Rectangle.Inflate(Around(host.Bar, 0, 0), -14, -14);
                        double barDiff = 0;
                        if (host.Bar.IsVisible && recArea.Width > 20 && recArea.Height > 10)
                        {
                            using var withBar = Claudive.Core.Screen.ScreenCapture.CaptureScaled(recArea, recArea.Size);
                            System.Drawing.Bitmap noBar;
                            using (Claudive.Core.Screen.OwnWindows.HideForCapture())
                                noBar = Claudive.Core.Screen.ScreenCapture.CaptureScaled(recArea, recArea.Size);
                            using (noBar)
                            {
                                long sum = 0; int n = 0;
                                for (int y = 0; y < recArea.Height; y += 4)
                                    for (int x = 0; x < recArea.Width; x += 4)
                                    {
                                        var c1 = withBar.GetPixel(x, y); var c2 = noBar.GetPixel(x, y);
                                        sum += Math.Abs(c1.R - c2.R) + Math.Abs(c1.G - c2.G) + Math.Abs(c1.B - c2.B); n++;
                                    }
                                barDiff = sum / (double)n;
                            }
                        }
                        var obs = host.Orchestrator.Tools.Observe();
                        bool stillShownAfterLook = own.All(h => GetWindowDisplayAffinity(h, out uint a4) && a4 == 0);
                        host.Settings.HideFromCapture = true;
                        host.ApplyCaptureEverywhere();
                        host.Bar.ApplyCaptureSetting();
                        bool hiddenAgain = own.All(h => !Native.IsWindowVisible(h) || (GetWindowDisplayAffinity(h, out uint a5) && a5 == 0x11));
                        host.Settings.HideFromCapture = wasHide;
                        host.ApplyCaptureEverywhere();
                        host.Bar.ApplyCaptureSetting();
                        Add("recordings: switch on shows every Claudive window; Claude's screenshot hides them only while it is taken; switch off hides them again",
                            allShown && hiddenForClaude && backAfter && stillShownAfterLook && obs.Jpeg.Length > 1000 && hiddenAgain && barDiff > 8,
                            $"{own.Count} windows, bar pixels differ by {barDiff:0.0} when hidden for Claude, shown {allShown}, hidden for Claude {hiddenForClaude}, back after {backAfter}, after a look {stillShownAfterLook}, off again {hiddenAgain}");
                    }

                }

                host.Collapse();
                await Task.Delay(300);
                host.Orb.ShowMenu();
                await Snap("ui-orb-menu.jpg", System.Drawing.Rectangle.Inflate(Around(host.Orb, 0, 0), 280, 330)); shots.Add("orb");
                host.Orb.LastMenu!.IsOpen = false;
                host.Expand(focus: false);

                // A made-up account, so the Brain page can be shown in each state without touching a real sign-in.
                Claudive.Core.Brain.ClaudeCli.AuthStatus fakeAccount = new(true, "signed in", "someone@example.com", "Team plan");
                bool fakeWaiting = false;
                var fakeLink = new ClaudeAccountLink
                {
                    Current = () => fakeAccount,
                    SignIn = () => fakeWaiting = true,
                    SignOut = async () => { await Task.Delay(150); fakeAccount = new(false, "not signed in"); },
                    Waiting = () => fakeWaiting,
                };
                // Phase C: About you, Custom Instructions and Tasks, with stores in the test's own folder.
                var testPersonal = new Claudive.Core.Memory.PersonalInfo { Name = "Sam", SignOff = "Best regards, Sam" };
                if (host.Orchestrator.Tasks.Get("Follow up on Tabby Migration") == null)
                    host.Orchestrator.Tasks.Save(new Claudive.Core.Memory.UserTask
                    {
                        Name = "Follow up on Tabby Migration", Triggers = ["follow up on tabby migration"], Platform = "whatsapp", Contact = "Mahim",
                        Why = "Get the migration date confirmed", SoFar = "Dec 20: asked Mahim for the date. No reply yet.",
                    });
                if (host.Orchestrator.Tasks.Get("Weekly report") == null)
                    host.Orchestrator.Tasks.Save(new Claudive.Core.Memory.UserTask
                    {
                        Name = "Weekly report", Triggers = ["send the weekly report"], Platform = "gmail", Contact = "someone@example.com",
                        SendFrom = "me@example.com", Enabled = false,
                    });
                var personalLink = new PersonalLink
                {
                    Personal = testPersonal,
                    PersonalPath = Path.Combine(outDir, "data", "personal-test.dat"),
                    Tasks = host.Orchestrator.Tasks,
                    Memory = host.Orchestrator.Memory,
                    Run = _ => { },
                };
                // Phases D and E: plan use as Claude reports it, and the activity log.
                host.Orchestrator.Plan.Update(new Claudive.Core.Brain.PlanUsageEvent(
                    [new("five_hour", 0.42, DateTimeOffset.Now.AddHours(3)), new("seven_day", 0.23, DateTimeOffset.Now.AddDays(4))], "allowed"));
                host.Orchestrator.Log.Write("open Notepad");
                host.Orchestrator.Log.Write("type \"hello, from the self-test\"");
                var usageLink = new UsageLink { Plan = host.Orchestrator.Plan, Meter = host.Orchestrator.Usage, LogsDir = Claudive.Core.AppPaths.LogsDir };
                var sw = new SettingsWindow(settings, "test engine", fakeLink, personalLink, usageLink) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 120, Top = 120, Height = 640, Topmost = true };
                sw.Show();
                await Task.Delay(400);
                await Task.Delay(400);
                await Snap("ui-settings.jpg", Frame(sw)); shots.Add("settings");
                var combo = FindChild<System.Windows.Controls.ComboBox>(sw);
                if (combo != null) combo.IsDropDownOpen = true;
                await Snap("ui-settings-dropdown.jpg", Frame(sw)); shots.Add("dropdown");
                if (combo != null) combo.IsDropDownOpen = false;
                {
                    // ---- Phase A: mic level bar and reply voice rows on the Voice page
                    await Task.Delay(600);
                    var texts = FindAll<System.Windows.Controls.TextBlock>(sw).Select(t => t.Text).ToList();
                    bool meter = texts.Any(t => t is "Speak to test it." or "It hears you." || t.StartsWith("The microphone could not be opened"));
                    bool voiceRow = texts.Contains("Reply voice") && texts.Contains("Reading speed");
                    var testBtn = FindAll<System.Windows.Controls.Button>(sw).FirstOrDefault(b => b.Content as string == "Test");
                    Add("voice page: mic level bar and reply voice rows", meter && voiceRow && testBtn != null,
                        $"meter {meter}, voice rows {voiceRow}, test button {testBtn != null}, voices {Claudive.Core.Voice.Speaker.InstalledVoices().Count}");
                    FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault()?.ScrollToVerticalOffset(380);
                    await Task.Delay(300);
                    await Snap("ui-settings-voice-speech.jpg", Frame(sw));
                    FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault()?.ScrollToTop();
                }
                {
                    // ---- Phase C pictures: About you, Custom Instructions, the Tasks list and its form
                    sw.ShowPage("Personalization");
                    await Task.Delay(300);
                    await Snap("ui-settings-aboutyou.jpg", Frame(sw));
                    var texts = FindAll<System.Windows.Controls.TextBlock>(sw).Select(t => t.Text).ToList();
                    bool aboutRows = texts.Contains("About you") && texts.Contains("Sign-off") && texts.Contains("How I write")
                                     && texts.Any(t => t.StartsWith("e.g. Short and friendly"));
                    sw.ShowPage("Brain");
                    await Task.Delay(300);
                    var scroller = FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault();
                    scroller?.ScrollToVerticalOffset(560);
                    await Task.Delay(300);
                    await Snap("ui-settings-instructions.jpg", Frame(sw));
                    scroller?.ScrollToBottom();
                    await Task.Delay(300);
                    await Snap("ui-settings-tasks.jpg", Frame(sw));
                    texts = FindAll<System.Windows.Controls.TextBlock>(sw).Select(t => t.Text).ToList();
                    bool brainRows = texts.Contains("Custom Instructions") && texts.Contains("Tasks") && texts.Contains("Follow up on Tabby Migration")
                                     && texts.Contains("Remember earlier conversations");
                    var editBtn = FindAll<System.Windows.Controls.Button>(sw).FirstOrDefault(b => b.Content as string == "Edit");
                    editBtn?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(300);
                    scroller?.ScrollToBottom();
                    await Task.Delay(300);
                    await Snap("ui-settings-task-edit.jpg", Frame(sw));
                    texts = FindAll<System.Windows.Controls.TextBlock>(sw).Select(t => t.Text).ToList();
                    bool form = texts.Contains("Edit task") && texts.Contains("Voice triggers") && texts.Contains("What happened so far") && texts.Contains("Send from");
                    var cancelBtn = FindAll<System.Windows.Controls.Button>(sw).FirstOrDefault(b => b.Content as string == "Cancel" && b.IsVisible && !b.IsCancel);
                    cancelBtn?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(200);
                    Add("settings: About you, Custom Instructions, memory and Tasks with its form", aboutRows && brainRows && form,
                        $"about you {aboutRows}, brain rows {brainRows}, task form {form}");
                    scroller?.ScrollToTop();
                    sw.ShowPage("Voice");
                }
                foreach (var page in sw.PageNames.Skip(1))
                {
                    sw.ShowPage(page);
                    await Task.Delay(300);
                    await Snap($"ui-settings-{page.ToLowerInvariant()}.jpg", Frame(sw));
                }
                sw.ShowPage("Captions");
                await Task.Delay(200);
                foreach (var rb in FindAll<System.Windows.Controls.RadioButton>(sw))
                    if (rb.Content as string == "Teach") rb.IsChecked = true;
                await Task.Delay(200);
                var teachBox = FindAll<System.Windows.Controls.ComboBox>(sw).FirstOrDefault(c => c.IsVisible);
                if (teachBox != null) teachBox.IsDropDownOpen = true;
                await Task.Delay(300);
                await Snap("ui-settings-toasts-teach.jpg", new System.Drawing.Rectangle(Frame(sw).X, Frame(sw).Y, Frame(sw).Width, Frame(sw).Height + 260));
                if (teachBox != null) teachBox.IsDropDownOpen = false;
                shots.Add("settings pages");
                {
                    // ---- shortcuts: key caps with "or", recording, and the on-screen keyboard
                    sw.ShowPage("Voice");
                    await Task.Delay(300);
                    var boxes = FindAll<KeyBindingBox>(sw).ToList();
                    FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault()?.ScrollToVerticalOffset(60);
                    await Task.Delay(300);
                    await Snap("ui-settings-keys.jpg", Frame(sw));
                    string pttShown = boxes.Count > 0 ? boxes[0].Value : "";
                    bool refused = false, swapOk = false;
                    string swapNote = "";
                    if (boxes.Count > 1)
                    {
                        boxes[1].Commit([0x78], adding: true);                          // F9 as an "or"
                        try { boxes[1].Commit([0x41], adding: true); } catch { }       // "A" alone is refused
                        refused = boxes[1].Options.Count == 2;
                        await Task.Delay(200);
                        await Snap("ui-settings-keys-or.jpg", Frame(sw));
                        boxes[0].MergeAt(1);                                          // or -> and
                        string merged = boxes[0].Value;
                        await Task.Delay(200);
                        await Snap("ui-settings-keys-and.jpg", Frame(sw));
                        boxes[0].SplitAt(0, 1);                                       // and -> or
                        string split = boxes[0].Value;
                        boxes[1].ResetToDefault();
                        swapOk = merged == "Left Shift + Right Shift" && split == "Left Shift or Right Shift" && boxes[1].Value == "Ctrl + Alt + Space";
                        swapNote = $"merged \"{merged}\", split \"{split}\", reset \"{boxes[1].Value}\"";
                        boxes[1].Commit([0x78], adding: true);
                        boxes[0].StartRecording(adding: false);
                        await Task.Delay(200);
                        await Snap("ui-settings-keys-recording.jpg", Frame(sw));
                        boxes[0].StopRecording();
                    }
                    var pick = new KeyboardPicker("Push-to-talk key", canAdd: true) { Owner = sw, Topmost = true };
                    pick.Show();
                    pick.Toggle(Claudive.Core.Input.KeyBinding.LCtrl);
                    pick.Toggle(0x78);
                    await Task.Delay(400);
                    await Snap("ui-keyboard-picker.jpg", Frame(pick));
                    string picked = string.Join("+", pick.Keys);
                    pick.Close();
                    Add("shortcuts: shown as keys, \"or\" adds a choice, typing keys are refused, keyboard picks keys",
                        pttShown == "Left Shift or Right Shift" && refused && swapOk && boxes.Count == 2 && boxes[1].Value == "Ctrl + Alt + Space or F9" && picked == "162+120",
                        $"push-to-talk \"{pttShown}\", hotkey \"{(boxes.Count > 1 ? boxes[1].Value : "")}\", refused={refused}, picked {picked}, {swapNote}");
                }
                {
                    // ---- the Brain page: account states, and signing out asks first
                    System.Windows.Controls.Button? Btn(string text) =>
                        FindAll<System.Windows.Controls.Button>(sw).FirstOrDefault(b => b.Content as string == text && b.IsVisible);
                    bool Shows(string text) => FindAll<System.Windows.Controls.TextBlock>(sw).Any(t => t.IsVisible && t.Text == text);
                    void Press(System.Windows.Controls.Button? b) => b?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    sw.ShowPage("Brain");
                    await Task.Delay(400);
                    await Snap("ui-settings-brain-connected.jpg", Frame(sw));
                    bool connected = Shows("Connected") && Shows("Team plan \u00B7 someone@example.com") && Btn("Sign out") != null && Btn("Switch account") != null;
                    Press(Btn("Sign out"));
                    await Task.Delay(300);
                    await Snap("ui-settings-brain-signout-ask.jpg", Frame(sw));
                    bool asked = Shows("Sign out of Claude? Claudive stops working until you sign in again.") && !Shows("Connected");
                    Press(Btn("Sign out"));
                    await Task.Delay(600);
                    await Snap("ui-settings-brain-signedout.jpg", Frame(sw));
                    bool signedOut = Shows("Not connected") && Btn("Sign in") != null;
                    Press(Btn("Sign in"));
                    fakeLink.RaiseChanged();
                    await Task.Delay(400);
                    await Snap("ui-settings-brain-waiting.jpg", Frame(sw));
                    bool waitingShown = Shows("Waiting for you to sign in\u2026") && Btn("Open sign-in again") != null;
                    Add("brain page: shows the account, asks before signing out, then offers sign-in", connected && asked && signedOut && waitingShown,
                        $"connected={connected} asked={asked} signedOut={signedOut} waiting={waitingShown}");

                    // ---- Safety: the countdown rows show only with Count down picked
                    sw.ShowPage("Safety");
                    await Task.Delay(300);
                    bool hiddenFirst = !Shows("Always ask before deleting");
                    foreach (var rb in FindAll<System.Windows.Controls.RadioButton>(sw))
                        if (System.Windows.Automation.AutomationProperties.GetName(rb) == "Count down") rb.IsChecked = true;
                    await Task.Delay(300);
                    await Snap("ui-settings-safety-countdown.jpg", Frame(sw));
                    FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault()?.ScrollToVerticalOffset(400);
                    await Task.Delay(300);
                    await Snap("ui-settings-safety-takeover.jpg", Frame(sw));
                    bool rowsShown = Shows("Always ask before deleting") && Shows("Countdown");
                    Add("safety page: countdown length and the delete switch show only with Count down", hiddenFirst && rowsShown, $"hidden first={hiddenFirst} shown after={rowsShown}");

                    // ---- Safety: blocked-app chips, keeping the log, Recent actions (closed at first) and CSV
                    var safetyScroll = FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault();
                    safetyScroll?.ScrollToVerticalOffset(700);
                    await Task.Delay(300);
                    await Snap("ui-settings-safety-blocked.jpg", Frame(sw));
                    bool chips = Shows("KeePass") && Shows("Add app");
                    var removeKeePass = FindAll<System.Windows.Controls.Button>(sw).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Remove KeePass");
                    removeKeePass?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(150);
                    bool removed = !FindAll<System.Windows.Controls.TextBlock>(sw).Any(t => t.Text == "KeePass" && t.IsVisible);
                    var appBox = FindAll<System.Windows.Controls.TextBox>(sw).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetName(b) == "App to block");
                    if (appBox != null) appBox.Text = "Signal";
                    FindAll<System.Windows.Controls.Button>(sw).FirstOrDefault(b => b.Content as string == "Add app")?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(150);
                    bool added = FindAll<System.Windows.Controls.TextBlock>(sw).Any(t => t.Text == "Signal" && t.IsVisible);
                    bool closedFirst = !Shows("Download as CSV");
                    safetyScroll?.ScrollToBottom();
                    await Task.Delay(300);
                    await Snap("ui-settings-safety-log-closed.jpg", Frame(sw));
                    sw.OpenRecentActions();
                    await Task.Delay(300);
                    safetyScroll?.ScrollToBottom();
                    await Task.Delay(300);
                    await Snap("ui-settings-safety-log-open.jpg", Frame(sw));
                    bool openShows = Shows("Download as CSV") && Shows("Open log folder") && FindAll<System.Windows.Controls.TextBlock>(sw).Any(t => t.IsVisible && t.Text == "open Notepad");
                    string csvPath = Path.Combine(outDir, "log-export.csv");
                    int csvCount = sw.ExportLogCsv(csvPath, 7);
                    string csvText = File.Exists(csvPath) ? File.ReadAllText(csvPath) : "";
                    bool csvOk = csvCount >= 2 && csvText.StartsWith("Date,Time,Action", StringComparison.Ordinal);
                    csvOk &= csvText.Contains("\"type \"\"hello, from the self-test\"\"\"");
                    sw.OpenRecentActions();
                    await Task.Delay(150);
                    bool closedAgain = !Shows("Download as CSV");
                    Add("safety page: blocked-app chips, Recent actions opens and closes, CSV download",
                        chips && removed && added && closedFirst && openShows && csvOk && closedAgain,
                        $"chips {chips}, remove {removed}, add {added}, closed first {closedFirst}, open shows list {openShows}, csv {csvCount} steps ok={csvOk}, closes {closedAgain}");

                    // ---- Brain: the Usage group
                    sw.ShowPage("Brain");
                    await Task.Delay(300);
                    var brainScroll = FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault();
                    var usageTitle = FindAll<System.Windows.Controls.TextBlock>(sw).FirstOrDefault(t => t.Text == "Usage");
                    if (usageTitle != null && brainScroll != null)
                        brainScroll.ScrollToVerticalOffset(usageTitle.TransformToAncestor(brainScroll).Transform(new Point(0, 0)).Y + brainScroll.VerticalOffset - 10);
                    await Task.Delay(300);
                    await Snap("ui-settings-usage.jpg", Frame(sw));
                    bool usageRows = Shows("Plan use") && FindAll<System.Windows.Controls.TextBlock>(sw).Any(t => t.Text == "5-hour 42% \u00B7 weekly 23%")
                                     && Shows("Tell me at") && Shows("Pause and ask at") && Shows("Daily token budget");
                    Add("brain page: Usage group shows the plan's use and the levels", usageRows, $"rows {usageRows}");

                    // ---- Appearance: the bar's usage text follows the two switches
                    {
                        var ls = new Claudive.Core.AppSettings();
                        string both = AppHost.UsageLabel(ls, 12400, 0.42);
                        ls.ShowPlanPercent = false; string tokensOnly = AppHost.UsageLabel(ls, 12400, 0.42);
                        ls.ShowTokenUsage = false; string none = AppHost.UsageLabel(ls, 12400, 0.42);
                        ls.ShowPlanPercent = true; string planOnly = AppHost.UsageLabel(ls, 12400, 0.42);
                        sw.ShowPage("Appearance");
                        await Task.Delay(400);
                        bool switches = Shows("Show tokens used") && Shows("Show plan %");
                        await Snap("ui-settings-appearance-usage.jpg", Frame(sw));
                        Add("appearance: switches show or hide tokens and plan % on the bar",
                            switches && both.Contains("tokens today") && both.Contains("plan 42%") && !tokensOnly.Contains("plan") && none.Length == 0 && planOnly == "plan 42%",
                            $"both \"{both}\" | tokens \"{tokensOnly}\" | none \"{none}\" | plan \"{planOnly}\" | switches {switches}");
                    }

                    // ---- Camera: its own page, two cameras found, a live test view
                    sw.ShowPage("Camera");
                    await Task.Delay(500);
                    var camChoices = sw.CameraChoicesForTest;
                    SettingsWindow.TestViewCapturable = true;
                    await sw.TestCameraForTest();
                    await Task.Delay(900);
                    string camTestText = sw.CameraTestTextForTest;
                    bool camRows = Shows("Turn off after") && Shows("Camera hotkey") && Shows("Picture size") && Shows("Mirror view") && Shows("Show the window") && Shows("Window position")
                                   && Shows("Open the camera when I ask");
                    await Snap("ui-settings-camera.jpg", Frame(sw));
                    var camScroll = FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault();
                    camScroll?.ScrollToBottom();
                    await Task.Delay(400);
                    await Snap("ui-settings-camera-2.jpg", Frame(sw));
                    camScroll?.ScrollToTop();
                    bool twoCams = camChoices.Count == 3 && camChoices.Contains("Test card camera") && camChoices.Contains("Second test camera");
                    bool testRuns = camTestText.StartsWith("The camera works", StringComparison.Ordinal);
                    Add("camera page: its own section after Voice, lists two cameras, the test view runs, and its options",
                        sw.PageNames.IndexOf("Camera") == 1 && twoCams && testRuns && camRows,
                        $"pages [{string.Join(", ", sw.PageNames)}], cameras [{string.Join(", ", camChoices)}], test \"{camTestText}\", rows {camRows}");
                    brainScroll?.ScrollToTop();

                    // ---- the countdown itself: it goes ahead when the time runs out, and Cancel stops it
                    var cdClock = Stopwatch.StartNew();
                    var cd = host.Confirm.Countdown("Send \u201CYou won 20 ringgit!\u201D to Alma on WhatsApp?", 3, CancellationToken.None);
                    await Task.Delay(900);
                    await Snap("ui-countdown.jpg", Frame(host.Confirm));
                    bool wentAhead = await cd;
                    double took = cdClock.Elapsed.TotalSeconds;
                    var cd2 = host.Confirm.Countdown("Send it?", 5, CancellationToken.None);
                    await Task.Delay(300);
                    Press(host.Confirm.DenyButton);
                    bool stopped = !await cd2;
                    Add("countdown: goes ahead when the time runs out, and Cancel stops it", wentAhead && took is > 2.5 and < 5 && stopped, $"went ahead={wentAhead} after {took:0.0} s, stopped={stopped}");
                }
                {
                    // ---- the orb shows the chosen avatar, in 2D or 3D, and can float
                    sw.ShowPage("Personalization");
                    await Task.Delay(400);
                    foreach (var rb in FindAll<System.Windows.Controls.RadioButton>(sw))
                        if (rb.Content as string == "3D") rb.IsChecked = true;
                    await Task.Delay(400);
                    await Snap("ui-settings-personalization-3d.jpg", Frame(sw));
                    var facingSlider = FindAll<System.Windows.Controls.Slider>(sw).FirstOrDefault();
                    if (facingSlider != null) { facingSlider.Value = 0; await Task.Delay(300); await Snap("ui-settings-facing-left.jpg", Frame(sw)); facingSlider.Value = 2; }
                    // As in the report: "Large" picked and holding the keyboard focus; its edges must not be cut.
                    sw.ShowPage("Brain");
                    await Task.Delay(400);
                    foreach (var rb in FindAll<System.Windows.Controls.RadioButton>(sw))
                        if (System.Windows.Automation.AutomationProperties.GetName(rb) == "Deliberate (Easy to watch)") { rb.IsChecked = true; rb.Focus(); }
                    FindAll<System.Windows.Controls.ScrollViewer>(sw).FirstOrDefault()?.ScrollToVerticalOffset(220);
                    await Task.Delay(400);
                    await Snap("ui-settings-segment-focus.jpg", Frame(sw));
                    bool allTurns = Avatars.All.All(av => Enumerable.Range(0, 5).All(k => Avatars.Image(av.Id, "3d", k) != null));
                    var orb = host.Orb;
                    bool wasShown = orb.IsVisible;
                    orb.Left = 1300; orb.Top = 200;
                    orb.Show();
                    var picks = new[] { ("claudive", "2d"), ("claudive", "3d"), ("rivet", "2d"), ("rivet", "3d"), ("june", "3d") };
                    var seen = new List<string>();
                    int n = 0;
                    foreach (var (id, st) in picks)
                    {
                        settings.Avatar = id; settings.AvatarStyle = st; settings.AvatarFloat = false;
                        orb.ApplyAvatar();
                        await Task.Delay(250);
                        await Snap($"ui-orb-{id}-{st}.jpg", Frame(orb));
                        seen.Add($"{id}/{st}={orb.AvatarName}{(orb.AvatarImage != null ? "+picture" : "+mark")}");
                        n++;
                    }
                    settings.AvatarFloat = true;
                    orb.ApplyAvatar();
                    bool floats = orb.Floating;
                    settings.AvatarFloat = false; settings.Avatar = "claudive"; settings.AvatarStyle = "2d";
                    orb.ApplyAvatar();
                    if (!wasShown) orb.Hide();
                    bool ok = seen[0] == "claudive/2d=Claudive+mark" && seen[1] == "claudive/3d=Claudive+picture"
                              && seen[3] == "rivet/3d=Rivet+picture" && floats && !orb.Floating && Avatars.All.Count == 65 && allTurns;
                    Add("avatar: the orb shows Claudive or a hero in 2D or 3D, and floats when asked", ok,
                        string.Join(", ", seen) + $", floats={floats}, avatars={Avatars.All.Count}, all five turns={allTurns}");
                }
                sw.Close();

                using (var tray = new TrayIcon(settings))
                {
                    var strip = tray.ShowMenuAt(new System.Drawing.Point(900, 200));
                    await Snap("ui-tray-menu.jpg", new System.Drawing.Rectangle(890, 190, 320, 300)); shots.Add("tray");
                    strip.Close();
                }

                var closeMsg = Task.Run(async () => { await Task.Delay(2200); await host.Bar.Dispatcher.InvokeAsync(() => { foreach (Window w in Application.Current.Windows) if (w is ThemedMessage) w.Close(); }); });
                _ = host.Bar.Dispatcher.BeginInvoke(() => ThemedMessage.Show(null, "Daily token budget: a whole number is needed.", "Claudive settings", warning: true));
                await Task.Delay(900);
                foreach (Window w in Application.Current.Windows) if (w is ThemedMessage tm) { await Snap("ui-message.jpg", Frame(tm)); shots.Add("message"); }
                await closeMsg;
                Add("theme: pictures of the menus and windows were saved", shots.Count == 8, string.Join(", ", shots));
            }

            // ---- other tools
            var rt = await Tool("task", """{"action":"save","name":"Follow up on Tabby Migration","triggers":["follow up on tabby migration"],"platform":"whatsapp","contact":"Mahim","why":"Get the migration date confirmed","so_far":"Dec 20: asked Mahim for the date. No reply yet."}""");
            var rg = await Tool("task", """{"action":"get","name":"follow up on tabby migration"}""");
            var rn = await Tool("task", """{"action":"note","name":"Follow up on Tabby Migration","line":"Sent a reminder about the date."}""");
            var saved = host.Orchestrator.Tasks.Get("Follow up on Tabby Migration");
            var matched = host.Orchestrator.Tasks.Match("Hey Claude, follow up on tabi migration please");
            string tasksFile = Claudive.Core.AppPaths.TasksFile;
            bool sealedOnDisk = File.Exists(tasksFile) && !File.ReadAllText(tasksFile).Contains("Mahim");
            Add("task: save, get, note, a misheard trigger matches, stored encrypted",
                !rt.IsError && rg.Text.Contains("Contact: Mahim") && !rn.IsError && saved?.SoFar.Contains("Sent a reminder") == true && matched?.Id == saved?.Id && sealedOnDisk,
                $"get: {FirstLines(rg.Text, 3)} | so far: {saved?.SoFar.Replace('\n', ' ')} | misheard match: {matched?.Name} | file has no plain text: {sealedOnDisk}");

            var wl = await Tool("windows", """{"action":"list"}""");
            Add("windows: list shows the practice window", wl.Text.Contains("Claudive TestPad") && !wl.Text.Contains("\"Claudive\" [Claudive]"), FirstLines(wl.Text, 4));

            // ---- the brain, with a stand-in for the claude program
            if (fakeClaude != null)
            {
                var orc = host.Orchestrator;
                Add("brain: stand-in CLI found and signed in", orc.SetupProblem == null, orc.SetupProblem ?? "");

                await Tool("windows", """{"action":"focus","window":"Claudive TestPad"}""");
                int before = Count();
                await orc.SubmitAsync(FakeAct($$"""{"do":"click","x":{{press.X}},"y":{{press.Y}} }"""));
                bool done = await WaitFor(() => !orc.IsBusy && Said(transcript, "claude", "fake done"), 20000);
                Add("brain: a request runs a tool and ends with a reply", done && Count() == before + 1 && orc.State == AgentState.Idle,
                    $"count {before}->{Count()} state={orc.State} last={Last(transcript)}");
                Add("brain: token use is counted", orc.Usage.SessionCalls > 0 && orc.Usage.Session.Total > 0, $"calls={orc.Usage.SessionCalls} tokens={orc.Usage.Session.Total}");

                before = Count();
                _ = orc.SubmitAsync(FakeAct($$"""{"do":"wait","ms":4000},{"do":"wait","ms":4000},{"do":"click","x":{{press.X}},"y":{{press.Y}} }"""));
                await WaitFor(() => orc.State == AgentState.Acting, 6000);
                await Task.Delay(500);
                var sw = Stopwatch.StartNew();
                await orc.StopAsync();
                long stopMs = sw.ElapsedMilliseconds;
                await Task.Delay(600);
                Add("stop: a running task halts quickly and the queued click is dropped", stopMs < 3500 && Count() == before && orc.State == AgentState.Idle && !orc.IsBusy,
                    $"stopped in {stopMs} ms, count {before}->{Count()}, state={orc.State}");

                before = Count();
                int callsBefore = orc.Usage.SessionCalls;
                await orc.SubmitAsync("Click press me");
                await WaitFor(() => Count() == before + 1, 1500);
                Add("press by name: works right after a stop, from the request to the press, with no Claude call", Count() == before + 1 && orc.Usage.SessionCalls == callsBefore && Said(transcript, "claude", "Pressed Press me."),
                    $"count {before}->{Count()}, calls {callsBefore}->{orc.Usage.SessionCalls}, last={Last(transcript)}");

                // Stop while the window is still being read: one name that is there, one that would go to Claude.
                before = Count();
                callsBefore = orc.Usage.SessionCalls;
                var stopReplies = new List<string>();
                foreach (string words in new[] { "Click press me", "Click banana" })
                {
                    var asked = orc.SubmitAsync(words);
                    await orc.StopAsync();
                    await asked;
                    stopReplies.Add(Last(transcript));
                }
                await Task.Delay(500);
                Add("press by name: stop while the window is being read presses nothing and does not reach Claude", Count() == before && orc.Usage.SessionCalls == callsBefore && stopReplies.All(x => x.Contains("Stopped")),
                    $"count {before}->{Count()}, calls {callsBefore}->{orc.Usage.SessionCalls}, replies: {string.Join(" | ", stopReplies)}");

                settings.PauseOnUserInput = true;
                before = Count();
                _ = orc.SubmitAsync(FakeAct($$"""{"do":"wait","ms":3000},{"do":"click","x":{{press.X}},"y":{{press.Y}} }"""));
                await WaitFor(() => orc.State == AgentState.Acting, 6000);
                await Task.Delay(400);
                orc.UserTookOver();
                bool paused = await WaitFor(() => orc.State == AgentState.Paused && !orc.IsBusy, 10000);
                Add("user first: taking over pauses the task and drops the queued click", paused && Count() == before && Said(transcript, "system", "Paused"),
                    $"state={orc.State} busy={orc.IsBusy} count {before}->{Count()}");

                await orc.ResumeAsync();
                bool resumed = await WaitFor(() => orc.State == AgentState.Idle && !orc.IsBusy, 10000);
                Add("user first: resume carries on", resumed, $"state={orc.State} last={Last(transcript)}");
            }
        }
        catch (Exception ex)
        {
            Add("self-test ran to the end", false, ex.ToString());
        }
        finally
        {
            try { if (!pad.HasExited) pad.Kill(); } catch { }
            await host.DisposeAsync();
        }

        int failed = checks.Count(c => !c.Pass);
        var report = new JsonObject
        {
            ["passed"] = checks.Count - failed,
            ["failed"] = failed,
            ["checks"] = new JsonArray(checks.Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["pass"] = c.Pass, ["detail"] = c.Detail }).ToArray()),
        };
        File.WriteAllText(Path.Combine(outDir, "report.json"), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return failed;
    }

    /// <summary>
    /// One real request to Claude, start to finish: "Claudive.exe --livetest &lt;folder&gt; --ask "&lt;request&gt;"".
    /// It uses the signed-in claude program and so a little of the plan's usage. The app runs as it
    /// does for a person (pause on real mouse or key input, risky steps need a yes, and here every
    /// such question is answered no). What happened is written to live-report.json.
    /// </summary>
    /// <summary>
    /// A real teach lesson in a Paint window the test opens: after the first step, the test draws
    /// with the mouse like a user and never asks for the next step. Claudive must notice the
    /// progress and give the next steps on its own. The Paint window is closed at the end.
    /// </summary>
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint hWnd, out uint affinity);

    /// <summary>
    /// The real webcam, for a few seconds: does it start, how big and how fast are its frames, and
    /// is the picture not black. Only numbers are written (camera-check.json); no picture is kept.
    /// </summary>
    public static async Task<int> RunCameraCheckAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var report = new JsonObject();
        var cams = await WinCamera.ListAsync();
        report["cameras"] = new JsonArray(cams.Select(c => (JsonNode)c.Name).ToArray());
        var cam = new WinCamera();
        int frames = 0;
        cam.FrameArrived += () => Interlocked.Increment(ref frames);
        var clock = Stopwatch.StartNew();
        try
        {
            await cam.StartAsync(null, CancellationToken.None);
            report["startMs"] = clock.ElapsedMilliseconds;
            while (cam.Latest == null && clock.ElapsedMilliseconds < 8000) await Task.Delay(20);
            report["firstFrameMs"] = clock.ElapsedMilliseconds;
            int before = frames;
            var window = Stopwatch.StartNew();
            await Task.Delay(3000);
            report["framesPerSecond"] = Math.Round((frames - before) / window.Elapsed.TotalSeconds, 1);
            if (cam.Latest is { } f)
            {
                double sum = 0, sq = 0;
                int n = 0;
                for (int i = 0; i < f.Bgra.Length; i += 4 * 97)
                {
                    double l = 0.114 * f.Bgra[i] + 0.587 * f.Bgra[i + 1] + 0.299 * f.Bgra[i + 2];
                    sum += l; sq += l * l; n++;
                }
                double mean = sum / n;
                report["size"] = $"{f.Width}x{f.Height}";
                report["meanBrightness"] = Math.Round(mean, 1);
                report["brightnessSpread"] = Math.Round(Math.Sqrt(Math.Max(0, sq / n - mean * mean)), 1);
                var jpeg = Claudive.Core.Camera.CameraHub.ToJpeg(f, 768, mirror: false);
                report["jpegKB"] = jpeg.Length / 1024;
            }
            report["outcome"] = cam.Latest != null ? "frames received" : "no frames";
        }
        catch (Claudive.Core.Camera.CameraException ex) { report["outcome"] = "could not start: " + ex.Message; }
        finally { await cam.StopAsync(); }
        report["stoppedLatestIsNull"] = cam.Latest == null;
        File.WriteAllText(Path.Combine(outDir, "camera-check.json"), report.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return (string?)report["outcome"] == "frames received" ? 0 : 1;
    }

    public static async Task<int> RunTeachLiveAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Environment.SetEnvironmentVariable("CLAUDIVE_DATA_DIR", Path.Combine(outDir, "data"));
        var settings = new AppSettings { VoiceMode = "off", ConfirmTimeoutSeconds = 5, WorkMode = "teach", ShowToasts = true };
        var host = new AppHost(settings, withTray: false, withHooks: true, new TestCardCamera());
        var clock = Stopwatch.StartNew();
        var lines = new List<string>();
        void Note(string line) { lock (lines) lines.Add($"{clock.Elapsed.TotalSeconds,6:0.0}s  {line}"); }
        var replies = new List<string>();
        host.Orchestrator.Transcript += item => { Note($"{item.Role}: {item.Text}"); if (item.Role == "claude") lock (replies) replies.Add(item.Text); };
        Claudive.Core.Brain.TimingTrace.Listener = Note;
        var orc = host.Orchestrator;
        var report = new JsonObject();
        int paintPid = 0;
        try
        {
            host.Bar.Show();
            await host.StartAsync();
            if (orc.SetupProblem != null) throw new InvalidOperationException(orc.SetupProblem);

            // A Paint window of the test's own.
            var before = orc.Windows.List().Where(w => w.Process.Contains("paint", StringComparison.OrdinalIgnoreCase)).Select(w => w.Handle).ToHashSet();
            Process.Start(new ProcessStartInfo("mspaint") { UseShellExecute = true });
            Claudive.Core.Desktop.WindowInfo? paint = null;
            for (int t = 0; t < 60 && paint == null; t++)
            {
                await Task.Delay(250);
                paint = orc.Windows.List().FirstOrDefault(w => w.Process.Contains("paint", StringComparison.OrdinalIgnoreCase) && !before.Contains(w.Handle));
            }
            if (paint == null) throw new InvalidOperationException("Paint did not open.");
            Native.GetWindowThreadProcessId(paint.Handle, out uint pid);
            paintPid = (int)pid;
            orc.Windows.Focus(paint.Handle);
            Native.ShowWindow(paint.Handle, 3); // maximized, so the canvas is in a known place
            await Task.Delay(1500);
            Note($"Paint opened (pid {paintPid})");

            int steps0 = 0;
            async Task<bool> WaitForNewStep(int had, int seconds)
            {
                var w = Stopwatch.StartNew();
                while (w.Elapsed.TotalSeconds < seconds)
                {
                    await Task.Delay(250);
                    lock (replies) if (replies.Count > had && !orc.IsBusy) return true;
                }
                return false;
            }

            clock.Restart();
            await orc.SubmitAsync("Teach me how to draw a simple cat in Paint, step by step. The pencil is already selected.");
            bool first = await WaitForNewStep(0, 90);
            lock (replies) steps0 = replies.Count;
            Note($"first step given: {first}");

            // The middle of the screen is canvas in a maximized Paint window.
            var scr = System.Windows.Forms.Screen.FromHandle(paint.Handle).Bounds;
            int cx = scr.X + scr.Width / 2, cy = scr.Y + scr.Height / 2 + 40;
            var input = orc.Input;
            async Task Shape((double X, double Y)[] pts)
            {
                await Task.Run(() =>
                {
                    for (int k = 0; k + 1 < pts.Length; k++)
                        input.Drag(cx + (int)pts[k].X, cy + (int)pts[k].Y, cx + (int)pts[k + 1].X, cy + (int)pts[k + 1].Y, CancellationToken.None);
                });
            }
            (double, double)[] Ring(double ox, double oy, double r, int n = 16) =>
                Enumerable.Range(0, n + 1).Select(k => (ox + r * Math.Cos(2 * Math.PI * k / n), oy + r * Math.Sin(2 * Math.PI * k / n))).ToArray();

            // The "user" draws: head, then ears, then eyes and nose, then whiskers. No words.
            var drawings = new (string Name, (double, double)[][] Shapes)[]
            {
                ("head", [Ring(0, 0, 110)]),
                ("ears", [[(-90, -60), (-75, -170), (-25, -105)], [(25, -105), (75, -170), (90, -60)]]),
                ("eyes and nose", [Ring(-40, -20, 14, 10), Ring(40, -20, 14, 10), [(-10, 15), (10, 15), (0, 28), (-10, 15)]]),
                ("whiskers and mouth", [[(-20, 30), (-120, 15)], [(-20, 38), (-120, 45)], [(20, 30), (120, 15)], [(20, 38), (120, 45)], [(0, 28), (-14, 45)], [(0, 28), (14, 45)]]),
            };
            var results = new JsonArray();
            {
                // A barely started step: a short arc of the head. Claude should look and say nothing yet.
                int had;
                lock (replies) had = replies.Count;
                Note("user draws a small part of the head");
                await Shape(Ring(0, 0, 110, 16).Take(3).ToArray());
                bool spoke = await WaitForNewStep(had, 14);
                bool waited;
                lock (lines) waited = lines.Any(l => l.Contains("not far enough yet"));
                Note($"after a small part: a next step was given = {spoke}, a quiet wait = {waited}");
                results.Add(new JsonObject { ["drew"] = "a small part of the head", ["nextStepWithoutAsking"] = spoke, ["quietWait"] = waited });
            }
            foreach (var (name, shapes) in drawings)
            {
                int had;
                lock (replies) had = replies.Count;
                Note($"user draws the {name}");
                foreach (var s in shapes) await Shape(s);
                bool next = await WaitForNewStep(had, 45);
                Note($"after the {name}: next step given on its own = {next}");
                results.Add(new JsonObject { ["drew"] = name, ["nextStepWithoutAsking"] = next });
            }
            using (var shot = ScreenCapture.CaptureScaled(scr, new System.Drawing.Size(scr.Width / 2, scr.Height / 2)))
                File.WriteAllBytes(Path.Combine(outDir, "teach-paint.jpg"), ScreenCapture.ToJpeg(shot, 85));
            await orc.SubmitAsync("stop");
            await Task.Delay(500);
            report["steps"] = results;
            report["stillWatchingAfterStop"] = orc.IsWatching;
            var u = orc.Usage.Session;
            report["tokens"] = new JsonObject { ["input"] = u.Input, ["output"] = u.Output, ["cacheRead"] = u.CacheRead, ["cacheWrite"] = u.CacheWrite };
        }
        catch (Exception ex) { report["error"] = ex.Message; }
        finally
        {
            // Only the Paint window this test opened, by its process id; the drawing is not kept.
            if (paintPid != 0) try { Process.GetProcessById(paintPid).Kill(); Note($"closed the test's Paint (pid {paintPid})"); } catch { }
            lock (lines) report["log"] = new JsonArray(lines.Select(l => (JsonNode)l).ToArray());
            File.WriteAllText(Path.Combine(outDir, "live-report.json"), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            await host.DisposeAsync();
        }
        return report["error"] == null ? 0 : 1;
    }

    public static async Task<int> RunLiveAsync(string outDir, string request, int timeoutSeconds = 240, string? model = null, bool cold = false, bool refresh = false, string? first = null)
    {
        Directory.CreateDirectory(outDir);
        Environment.SetEnvironmentVariable("CLAUDIVE_DATA_DIR", Path.Combine(outDir, "data"));

        var settings = new AppSettings { VoiceMode = "off", ConfirmTimeoutSeconds = 5 };
        if (model != null) settings.Model = model;
        if (refresh) settings.FollowUpSeconds = 5;
        var host = new AppHost(settings, withTray: false, withHooks: true, new TestCardCamera());
        var clock = Stopwatch.StartNew();
        var lines = new List<string>();
        void Note(string line) { lock (lines) lines.Add($"{clock.Elapsed.TotalSeconds,6:0.0}s  {line}"); }

        var confirms = new JsonArray();
        host.AutoConfirm = q => { lock (confirms) confirms.Add(q); Note("confirm asked (answered no): " + q); return false; };
        host.Orchestrator.Transcript += item => Note($"{item.Role}: {item.Text}");
        host.Orchestrator.StateChanged += s => Note("state: " + s);
        Claudive.Core.Brain.TimingTrace.Listener = Note;
        var orc = host.Orchestrator;

        var notepadsBefore = orc.Windows.List().Where(w => w.Process.Contains("notepad", StringComparison.OrdinalIgnoreCase)).Select(w => w.Handle).ToHashSet();
        string outcome;
        var report = new JsonObject { ["request"] = request };
        try
        {
            host.Bar.Show();
            await host.StartAsync();
            if (orc.SetupProblem != null)
            {
                outcome = "setup problem: " + orc.SetupProblem;
            }
            else
            {
                if (cold) orc.NewSession(); // as after 3 idle minutes: the request has to start a new claude process
                if (first != null)
                {
                    // Requests just before, in the same conversation, separated by "|". A step
                    // "wait:name" waits until a window of that name is in front, and stops the whole
                    // test if none comes, so a later "close it" can never hit another window.
                    foreach (var step in first.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (step.StartsWith("wait:", StringComparison.Ordinal))
                        {
                            string want = step[5..];
                            var w8 = Stopwatch.StartNew();
                            var fgw = orc.Windows.Foreground();
                            while (w8.Elapsed.TotalSeconds < 10 && !(fgw.Process.Contains(want, StringComparison.OrdinalIgnoreCase) || fgw.Title.Contains(want, StringComparison.OrdinalIgnoreCase)))
                            {
                                await Task.Delay(150);
                                fgw = orc.Windows.Foreground();
                            }
                            Note($"in front: \"{fgw.Title}\" [{fgw.Process}]");
                            if (!(fgw.Process.Contains(want, StringComparison.OrdinalIgnoreCase) || fgw.Title.Contains(want, StringComparison.OrdinalIgnoreCase)))
                                throw new InvalidOperationException($"\"{want}\" did not come to the front; the test stops here.");
                            continue;
                        }
                        var t0 = Stopwatch.StartNew();
                        await orc.SubmitAsync(step);
                        while (orc.IsBusy && t0.Elapsed.TotalSeconds < 90) await Task.Delay(100);
                        Note($"step \"{step}\" done in {t0.ElapsedMilliseconds} ms");
                        await Task.Delay(1200);
                    }
                }
                if (refresh)
                {
                    // A first request, then a wait past the (shortened) follow-up window: the idle
                    // claude process must be replaced in the background, before the real request.
                    await orc.SubmitAsync("Reply with the single word ok. Do not use any tool.");
                    var warm = Stopwatch.StartNew();
                    while (orc.IsBusy && warm.Elapsed.TotalSeconds < 60) await Task.Delay(150);
                    Note("first request done; waiting 25 s");
                    await Task.Delay(25000);
                }
                clock.Restart();
                var before = orc.Windows.Foreground();
                await orc.SubmitAsync(request);
                var sent = orc.Windows.Foreground();
                Note($"in front before the request: \"{before.Title}\" [{before.Process}]; when it was sent: \"{sent.Title}\" [{sent.Process}]");
                bool finished = false;
                long pausedSince = -1;
                while (clock.Elapsed.TotalSeconds < timeoutSeconds)
                {
                    await Task.Delay(150);
                    if (!orc.IsBusy && orc.State is AgentState.Idle or AgentState.Offline) { finished = true; break; }
                    if (orc.State == AgentState.Paused && !orc.IsBusy)
                    {
                        if (pausedSince < 0) pausedSince = clock.ElapsedMilliseconds;
                        else if (clock.ElapsedMilliseconds - pausedSince > 15000) break;
                    }
                    else pausedSince = -1;
                }
                outcome = finished ? "finished" : orc.State == AgentState.Paused ? "paused: real mouse or key input was seen" : "timed out";
                report["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
                if (!finished) await orc.StopAsync();
            }

            await Task.Delay(400);
            using (var shot = ScreenCapture.Capture(ScreenFrame.Create(0, ScreenCapture.MonitorBounds()[0], 1600)))
                File.WriteAllBytes(Path.Combine(outDir, "final.jpg"), ScreenCapture.ToJpeg(shot, 80));

            // What Notepad holds now, read through UI Automation.
            var notepads = new JsonArray();
            foreach (var w in orc.Windows.List().Where(w => w.Process.Contains("notepad", StringComparison.OrdinalIgnoreCase)))
            {
                var texts = new JsonArray();
                foreach (var el in orc.Uia.ReadWindow(w.Handle, w.Bounds, 80, 4000, out _).Where(e => e.Role is "Document" or "Edit"))
                    texts.Add(orc.Uia.ReadValue(el.Id) ?? "");
                notepads.Add(new JsonObject { ["title"] = w.Title, ["openedDuringTest"] = !notepadsBefore.Contains(w.Handle), ["text"] = texts });
            }
            report["notepad"] = notepads;
        }
        catch (Exception ex)
        {
            outcome = "error: " + ex;
        }

        var u = orc.Usage.Session;
        report["outcome"] = outcome;
        report["model"] = settings.Model + " / " + settings.Effort;
        report["modelCalls"] = orc.Usage.SessionCalls;
        report["tokens"] = new JsonObject { ["input"] = u.Input, ["output"] = u.Output, ["cacheRead"] = u.CacheRead, ["cacheWrite"] = u.CacheWrite };
        report["confirms"] = confirms;
        lock (lines) report["log"] = new JsonArray(lines.Select(l => (JsonNode)l).ToArray());
        File.WriteAllText(Path.Combine(outDir, "live-report.json"), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        await host.DisposeAsync();
        return outcome == "finished" ? 0 : 1;
    }

    /// <summary>A request the stand-in CLI understands: call the act tool with these steps.</summary>
    private static string FakeAct(string stepsJson) => "FAKE:[{\"tool\":\"act\",\"args\":{\"steps\":[" + stepsJson + "]}}]";

    private static bool Said(List<TranscriptItem> transcript, string role, string part)
    {
        lock (transcript) return transcript.Any(t => t.Role == role && t.Text.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private static string Last(List<TranscriptItem> transcript)
    {
        lock (transcript) return transcript.Count == 0 ? "" : $"{transcript[^1].Role}: {transcript[^1].Text}";
    }

    private static string FirstLines(string text, int count) =>
        string.Join(" | ", (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(count));

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }
}
