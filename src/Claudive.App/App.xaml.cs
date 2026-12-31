using System.IO;
using System.Windows;
using Claudive.Core;

namespace Claudive.App;

public partial class App : Application
{
    private AppHost? _host;
    private Mutex? _single;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ev) =>
        {
            // One bad click handler should not take the whole app down.
            LogCrash(ev.Exception);
            ev.Handled = true;
        };

        var args = e.Args;
        int i = Array.IndexOf(args, "--testpad");
        if (i >= 0 && i + 1 < args.Length)
        {
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            new TestPadWindow(args[i + 1]).Show();
            return;
        }

        i = Array.IndexOf(args, "--selftest");
        if (i >= 0 && i + 1 < args.Length)
        {
            int f = Array.IndexOf(args, "--fake");
            int code;
            try { code = await SelfTest.RunAsync(args[i + 1], f >= 0 && f + 1 < args.Length ? args[f + 1] : null); }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(args[i + 1], "selftest-crash.txt"), ex.ToString());
                code = 99;
            }
            Shutdown(code);
            return;
        }

        i = Array.IndexOf(args, "--camtest");
        if (i >= 0 && i + 1 < args.Length)
        {
            int code;
            try { code = await SelfTest.RunCameraCheckAsync(args[i + 1]); }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(args[i + 1], "livetest-crash.txt"), ex.ToString());
                code = 99;
            }
            Shutdown(code);
            return;
        }

        i = Array.IndexOf(args, "--teachtest");
        if (i >= 0 && i + 1 < args.Length)
        {
            int code;
            try { code = await SelfTest.RunTeachLiveAsync(args[i + 1]); }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(args[i + 1], "livetest-crash.txt"), ex.ToString());
                code = 99;
            }
            Shutdown(code);
            return;
        }

        string? After(string name) => Array.IndexOf(args, name) is int k and >= 0 && k + 1 < args.Length ? args[k + 1] : null;
        if (After("--benchpad") is { } padFile)
        {
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            new BenchPadWindow(padFile, After("--scene") ?? "click", int.Parse(After("--seed") ?? "1")).Show();
            return;
        }
        if (After("--bench") is { } benchDir)
        {
            int code;
            try
            {
                code = await Benchmark.RunAsync(benchDir, After("--model") ?? new AppSettings().Model, After("--speed") ?? "balanced", After("--effort") ?? "low",
                    int.Parse(After("--seed") ?? "1"), After("--tasks")?.Split(',') ?? Benchmark.AllTasks, int.Parse(After("--timeout") ?? "60"));
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(benchDir, "bench-crash.txt"), ex.ToString());
                code = 99;
            }
            Shutdown(code);
            return;
        }

        i = Array.IndexOf(args, "--livetest");
        if (i >= 0 && i + 1 < args.Length)
        {
            int a = Array.IndexOf(args, "--ask");
            int code;
            int mi = Array.IndexOf(args, "--model");
            try { code = await SelfTest.RunLiveAsync(args[i + 1], a >= 0 && a + 1 < args.Length ? args[a + 1] : "What is on my screen? Answer in one sentence.",
                timeoutSeconds: Array.IndexOf(args, "--timeout") is int ti and >= 0 && ti + 1 < args.Length && int.TryParse(args[ti + 1], out int tsec) ? tsec : 240,
                model: mi >= 0 && mi + 1 < args.Length ? args[mi + 1] : null, cold: Array.IndexOf(args, "--cold") >= 0, refresh: Array.IndexOf(args, "--refresh") >= 0,
                first: Array.IndexOf(args, "--first") is int fi and >= 0 && fi + 1 < args.Length ? args[fi + 1] : null); }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(args[i + 1], "livetest-crash.txt"), ex.ToString());
                code = 99;
            }
            Shutdown(code);
            return;
        }

        i = Array.IndexOf(args, "--voicetest");
        if (i >= 0 && i + 1 < args.Length)
        {
            int code;
            string? Opt(string name) { int k = Array.IndexOf(args, name); return k >= 0 && k + 1 < args.Length ? args[k + 1] : null; }
            try { code = await Task.Run(() => VoiceTest.Run(args[i + 1], Opt("--engine"), Opt("--wavs"), Opt("--lang"))); }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(args[i + 1], "voicetest-crash.txt"), ex.ToString());
                code = 99;
            }
            Shutdown(code);
            return;
        }

        _single = new Mutex(true, "Claudive.SingleInstance", out bool first);
        if (!first)
        {
            ThemedMessage.Show(null, "Claudive is already running. Look for its orb or bar, or its icon by the clock.", "Claudive");
            Shutdown();
            return;
        }

        var settings = AppSettings.Load();
        _host = new AppHost(settings);
        _host.Bar.Closed += (_, _) => Shutdown();
        _host.ShowFirst();
        try { await _host.StartAsync(); }
        catch (Exception ex)
        {
            LogCrash(ex);
            _host.Bar.SetNote("Claudive could not start fully: " + ex.Message);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _host?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); } catch { }
        _single?.Dispose();
        base.OnExit(e);
    }

    private static void LogCrash(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(AppPaths.LogsDir, "errors.log"), $"{DateTime.Now:u} {ex}\n\n"); }
        catch { }
    }
}
