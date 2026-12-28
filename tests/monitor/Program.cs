// Exercise the real transition logic with an in-memory job. No model or driver is needed.
var dir = Directory.CreateTempSubdirectory();
try
{
    using var controller = new StrataController(dir.FullName);
    async Task Expect(bool running)
    {
        for (int i = 0; i < 200; i++)
        {
            await Task.Delay(10);
            if (!controller.Busy && controller.Running == running && controller.Error == "") return;
        }
        throw new Exception($"Expected running={running}, got {controller.Status}");
    }
    controller.Tick(true);
    controller.Tick(false);
    await Expect(false);
    controller.Start();
    await Expect(true);
    controller.Tick(true);
    await Expect(false);
    controller.Start();
    await Expect(false);
    controller.Tick(false);
    await Expect(true);
    controller.Tick(true);
    controller.Stop();
    controller.Tick(false);
    await Expect(false);
    controller.Settings.StopForGame = false;
    controller.Settings.StopAfterGame = true;
    controller.Start();
    await Expect(true);
    controller.Tick(true);
    await Expect(true);
    controller.Tick(false);
    await Expect(false);
    Console.WriteLine("Game transitions passed");
}
finally { dir.Delete(true); }

sealed class StrataJob(int model) : IDisposable
{
    public record Identity(int Model);
    public Identity Id { get; } = new(model);
    public bool Alive { get; private set; } = true;
    public void OnExit(bool stop) { }
    public static StrataJob Attach(string dir) => null;
    public static StrataJob Start(int id, string dir, bool stop) => new(id);
    public void Stop(string dir) => Alive = false;
    public bool ReadyNow(string dir) => Alive;
    public void Dispose() { }
}
