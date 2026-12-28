using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

// Serialize controller continuations and commands without blocking the shell.
sealed class Pump : SynchronizationContext
{
    readonly BlockingCollection<Action> queue = new();
    public override void Post(SendOrPostCallback d, object state) => queue.Add(() => d(state));
    static void Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var pump = new Pump();
        SetSynchronizationContext(pump);
        pump.Run(args.Contains("--sensors"));
    }
    void Run(bool probe)
    {
        Directory.CreateDirectory(StrataProfile.Root);
        using var controller = probe ? null : new StrataController(StrataProfile.Root);
        var settings = controller?.Settings ?? new();
        var games = new Dictionary<int, Process>();
        int capture = 0;
        CancellationTokenSource frames = null;
        bool done = false, initialized = probe;
        var start = Environment.TickCount64;
        string error = "", last = "";
        string model = "";
        string[] tuning = ["—", "—", "—"];
        string[] engines = [];
        long refresh = 0;
        bool external = false;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try { await Sensors.Poll(); }
                catch { Sensors.Latest = new(); await Task.Delay(5000); }
            }
        });
        if (!probe) _ = Task.Run(() =>
        {
            while (Console.ReadLine() is string line) queue.Add(() => Command(line));
            queue.Add(() => done = true);
        });
        void Command(string line)
        {
            switch (line.Split(' '))
            {
                case ["game", var id, var show] when int.TryParse(id, out int pid):
                    initialized = true;
                    if (pid > 0 && !games.ContainsKey(pid))
                    {
                        try { games[pid] = Process.GetProcessById(pid); } catch (ArgumentException) { return; }
                    }
                    var target = show == "true" ? pid : 0;
                    if (target == capture) return;
                    frames?.Cancel(); frames?.Dispose(); frames = null;
                    capture = target;
                    if (target > 0)
                    {
                        frames = new();
                        var token = frames.Token;
                        _ = Task.Run(() => Sensors.Capture(target, token));
                    }
                    return;
                case ["start"]: controller.Start(); break;
                case ["stop"]: controller.Stop(); break;
                case ["next"] or ["prev"]:
                    var count = 0;
                    while (StrataProfile.Exists(count)) count++;
                    if (count > 0) settings.Model = (settings.Model + count + (line == "next" ? 1 : -1)) % count;
                    break;
                case ["toggle", var n]:
                    switch (n)
                    {
                        case "0": settings.AutoStart = !settings.AutoStart; break;
                        case "1": settings.StopForGame = !settings.StopForGame; break;
                        case "2": settings.Resume = !settings.Resume; if (settings.Resume) settings.StopAfterGame = false; break;
                        case "3": settings.StopAfterGame = !settings.StopAfterGame; if (settings.StopAfterGame) settings.Resume = false; break;
                        case "4": settings.StopOnExit = !settings.StopOnExit; break;
                    }
                    break;
                case ["inc" or "dec", var field] when int.TryParse(field, out int index):
                    Tuning.Change(settings.Model, index, line.StartsWith("inc") ? 1 : -1);
                    break;
                case ["edit"]:
                    var path = StrataProfile.FileName(settings.Model);
                    if (!File.Exists(path)) path = StrataProfile.Root;
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    return;
                default: return;
            }
            controller.Save(); error = ""; refresh = 0;
        }
        try
        {
            while (!done)
            {
                if (queue.TryTake(out var action, 250))
                {
                    try { action(); } catch { error = "Проверьте настройки"; }
                }
                if (done) break;
                foreach (var (id, game) in games.ToArray()) if (game.HasExited) { game.Dispose(); games.Remove(id); }
                if (initialized || Environment.TickCount64 - start > 3000) controller?.Tick(games.Count != 0);
                if (Environment.TickCount64 >= refresh)
                {
                    refresh = Environment.TickCount64 + 2000;
                    model = StrataProfile.Label(settings.Model);
                    tuning = Tuning.Show(settings.Model);
                    try
                    {
                        var profile = StrataProfile.Json(StrataProfile.FileName(settings.Model));
                        engines = profile["Engines"].Deserialize<string[]>() ?? [];
                    }
                    catch { engines = []; }
                    external = controller is { Running: false } && !StrataJob.EnginesIdle(engines);
                }
                var s = Sensors.Latest;
                var frame = Sensors.Last;
                float? fps = frame != null && frame.Pid == capture && Environment.TickCount64 - frame.At < 1000 ? frame.Rate : null;
                var status = error != "" ? error : controller?.Error != "" ? controller?.Error : controller?.Status;
                if (controller is { Running: false, Paused: false, Error: "" } && error == "")
                {
                    if (external) status = "Запущена вне Smooth";
                    else if (!StrataProfile.Exists(settings.Model)) status = "Нет профилей";
                }
                if (controller is { Running: true, Active: int active } && active != settings.Model)
                    status += " · " + StrataProfile.Label(active);
                var snapshot = JsonSerializer.Serialize(new
                {
                    cpu = s.Cpu,
                    gpu = s.Gpu,
                    load = s.Load,
                    vram = s.Vram,
                    fps,
                    model,
                    tuning,
                    status = status ?? "",
                    running = controller?.Running ?? false,
                    options = new[] { settings.AutoStart, settings.StopForGame, settings.Resume, settings.StopAfterGame, settings.StopOnExit }
                });
                if (snapshot != last) { Console.WriteLine(snapshot); last = snapshot; }
                if (probe && Environment.TickCount64 - start > 6500) break;
            }
        }
        catch (IOException) { }
        finally { frames?.Cancel(); foreach (var game in games.Values) game.Dispose(); }
    }
}
