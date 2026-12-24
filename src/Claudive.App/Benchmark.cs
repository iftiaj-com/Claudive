using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Claudive.Core;
using Claudive.Core.Agent;
using Claudive.Core.Brain;

namespace Claudive.App;

/// <summary>
/// The speed benchmark: one model at one Action speed does a set of fixed tasks through the real
/// Claudive (real claude, real mouse and keyboard). Each task starts a fresh conversation and is
/// checked by what happened on the screen, not by what the model says.
/// benchmarks/run_benchmark.py runs it for each model and speed and makes the report.
/// </summary>
public static class Benchmark
{
    public static readonly string[] AllTasks = ["read", "click", "form", "steps", "calc", "grid", "press"];

    private static string Request(string task, int seed)
    {
        var c = BenchPadWindow.For(seed);
        return task switch
        {
            "read" => "Look at the stock list in the Claudive Speed Test window. Which item has the lowest count? Just tell me its name.",
            "click" => "In the Claudive Speed Test window, press the Green button.",
            "press" => "Press the Green button.", // short enough to be done on the PC, with no Claude step
            "form" => $"Fill in the guest card in the Claudive Speed Test window: name {c.Person}, city {c.City}, window seat, vegetarian meal. Then press Save card.",
            "steps" => "Do the three steps in the Claudive Speed Test window: show the code, go to the next page, type the code there and check it.",
            "calc" => $"Open Calculator, work out {Product(seed).A} times {Product(seed).B}, tell me the answer, then close Calculator.",
            "grid" => "In the Claudive Speed Test window, click the blue square. It moves each time you click it. Keep clicking it until the window says Finished.",
            _ => throw new ArgumentException("unknown task " + task),
        };
    }

    private static (int A, int B) Product(int seed) => (41 + seed * 6 % 50, 23 + seed * 4 % 40);

    public static async Task<int> RunAsync(string outDir, string model, string speed, string effort, int seed, string[] tasks, int timeoutSeconds)
    {
        Directory.CreateDirectory(outDir);
        Environment.SetEnvironmentVariable("CLAUDIVE_DATA_DIR", Path.Combine(outDir, "data"));
        var settings = new AppSettings { VoiceMode = "off", ConfirmTimeoutSeconds = 5, Model = model, Effort = effort };
        settings.SetActionSpeed(speed);

        var host = new AppHost(settings, withTray: false, withHooks: true, new TestCardCamera());
        var orc = host.Orchestrator;
        var clock = Stopwatch.StartNew();
        var trace = new List<(long Ms, string Line)>();
        void Note(string line) { lock (trace) trace.Add((clock.ElapsedMilliseconds, line)); }
        int confirms = 0;
        host.AutoConfirm = q => { Interlocked.Increment(ref confirms); Note("confirm asked (answered no): " + q); return false; };
        orc.Transcript += t => Note($"{t.Role}: {t.Text}");
        orc.StateChanged += s => Note("state: " + s);
        TimingTrace.Listener = Note;

        var results = new JsonArray();
        var report = new JsonObject { ["model"] = model, ["speed"] = settings.Speed.Id, ["effort"] = settings.Effort, ["seed"] = seed, ["tasks"] = results };
        int code = 0;
        try
        {
            host.Bar.Show();
            await host.StartAsync();
            if (orc.SetupProblem != null) throw new InvalidOperationException(orc.SetupProblem);
            foreach (var task in tasks)
            {
                var r = await RunTask(task);
                results.Add(r);
                Save();
                if ((string?)r["outcome"] == "interrupted") break; // the user is at the PC; the script tries again later
            }
        }
        catch (Exception ex) { report["error"] = ex.Message; code = 1; }
        finally
        {
            Save();
            TimingTrace.Listener = null;
            await host.DisposeAsync();
        }
        return code;

        void Save() => File.WriteAllText(Path.Combine(outDir, "bench.json"), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        async Task<JsonObject> RunTask(string task)
        {
            string stateFile = Path.Combine(outDir, $"pad-{task}.json");
            File.Delete(stateFile);
            Process? pad = null;
            var calcBefore = Calculators();
            var res = new JsonObject { ["task"] = task };
            try
            {
                if (task == "calc")
                {
                    if (calcBefore.Count > 0) { res["outcome"] = "skipped: close Calculator first"; return res; }
                }
                else
                {
                    pad = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--benchpad", stateFile, "--scene", task == "press" ? "click" : task, "--seed", seed.ToString() }, UseShellExecute = false })!;
                    for (int i = 0; i < 100 && Pad(stateFile) == null; i++) await Task.Delay(100);
                    if (orc.Windows.List().FirstOrDefault(w => w.Pid == pad.Id) is { } w0) orc.Windows.Focus(w0.Handle);
                }

                // A fresh conversation with the claude process already up, as Claudive keeps it.
                orc.NewSession();
                await Task.Delay(2500);
                lock (trace) trace.Clear();
                confirms = 0;
                long startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                clock.Restart();
                await orc.SubmitAsync(Request(task, seed));
                string outcome = "timed out";
                while (clock.Elapsed.TotalSeconds < timeoutSeconds)
                {
                    await Task.Delay(20);
                    if (orc.State == AgentState.Paused) { outcome = "interrupted"; break; }
                    if (!orc.IsBusy && orc.State is AgentState.Idle or AgentState.Offline) { outcome = "finished"; break; }
                }
                long total = clock.ElapsedMilliseconds;
                if (outcome != "finished") await orc.StopAsync();
                await Task.Delay(150);

                (long Ms, string Line)[] t;
                lock (trace) t = [.. trace];
                string said = string.Join(" ", t.Where(x => x.Line.StartsWith("claude: ")).Select(x => x.Line[8..]));
                var state = Pad(stateFile);
                bool ok = task switch
                {
                    "read" => said.Contains(BenchPadWindow.For(seed).Lowest, StringComparison.OrdinalIgnoreCase),
                    "calc" => Regex.Replace(said, @"(?<=\d)[,\s](?=\d{3})", "").Contains((Product(seed).A * Product(seed).B).ToString()) && Calculators().Count == 0,
                    _ => (bool?)state?["done"] == true,
                };
                long First(string start) => t.Where(x => x.Line.StartsWith(start)).Select(x => x.Ms).DefaultIfEmpty(-1).First();
                res["outcome"] = outcome;
                res["correct"] = ok && outcome == "finished";
                res["totalMs"] = total;
                res["firstResponseMs"] = First("model: message started");
                res["firstActionMs"] = First("action:");
                res["toolMs"] = t.Select(x => Regex.Match(x.Line, @"^tool \w+ done in (\d+) ms")).Where(m => m.Success).Sum(m => long.Parse(m.Groups[1].Value));
                res["doneOnScreenMs"] = (long?)state?["doneAt"] is > 0 and long d ? d - startedAt : -1;
                res["modelCalls"] = orc.Usage.SessionCalls;
                var u = orc.Usage.Session;
                res["tokens"] = new JsonObject { ["input"] = u.Input, ["output"] = u.Output, ["cacheRead"] = u.CacheRead, ["cacheWrite"] = u.CacheWrite };
                res["confirms"] = confirms;
                res["modelsSeen"] = new JsonArray(t.Select(x => Regex.Match(x.Line, @"^model: message started \((.+)\)")).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().Select(m => (JsonNode)m).ToArray());
                if (state != null) res["misses"] = (int?)state["misses"] ?? 0;
                if (task == "grid" && state != null)
                {
                    var shown = state["shown"]!.AsArray().Select(x => (long)x!).ToArray();
                    var hits = state["hits"]!.AsArray().Select(x => (long)x!).ToArray();
                    res["cells"] = state["cells"]!.DeepClone();
                    // The first square was on screen before the request, so its time counts from the request.
                    res["reactionsMs"] = new JsonArray(hits.Select((h, i) => (JsonNode)(h - (i == 0 ? startedAt : shown[i]))).ToArray());
                }
                File.WriteAllLines(Path.Combine(outDir, $"log-{task}.txt"), t.Select(x => $"{x.Ms,7} ms  {x.Line}"));
            }
            finally
            {
                // Only what this test opened: its own practice window, and a Calculator that was not there before.
                if (pad != null) { try { pad.Kill(); pad.WaitForExit(2000); } catch { } pad.Dispose(); }
                if (task == "calc" && calcBefore.Count == 0) foreach (var h in Calculators()) orc.Windows.Close(h);
            }
            await Task.Delay(500);
            return res;
        }

        List<nint> Calculators() => orc.Windows.List().Where(w => w.Title == "Calculator").Select(w => w.Handle).ToList();
    }

    private static JsonNode? Pad(string file)
    {
        for (int i = 0; i < 5; i++)
        {
            try { return File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) : null; }
            catch (Exception) { Thread.Sleep(15); } // being written
        }
        return null;
    }
}
