// UI commands and game transitions are serialized on the dock thread.
// CUDA startup and readiness probes never run on the Windows message pump.
internal sealed class StrataController : IDisposable
{
    internal readonly StrataOptions Settings;
    internal readonly string Dir;
    readonly string file;
    StrataJob job;
    bool closed, starting, stopping, checking, playing, ready, pendingResume;
    int? desired;
    long generation, started;
    internal string Error { get; private set; } = "";
    internal bool Busy => starting || stopping;
    internal bool Running => job != null || starting;
    internal bool Paused => playing && Settings.StopForGame;
    internal int? Active => job?.Id.Model ?? desired;
    internal string Status => Error != "" ? "Ошибка" : stopping ? "Выгрузка" : Paused ? "Игра" : starting ? "Запуск" : job == null ? "Выкл" : ready ? "Готово" : "Загрузка";
    internal StrataController(string dir)
    {
        Dir = dir; file = Path.Combine(dir, "options.json");
        Settings = StrataOptions.Read(file);
        job = StrataJob.Attach(dir);
        if (job != null) { desired = job.Id.Model; job.OnExit(Settings.StopOnExit); started = Environment.TickCount64; }
        else if (Settings.AutoStart) desired = Settings.Model;
    }
    internal void Save()
    {
        Settings.Save(file);
        if (!stopping) job?.OnExit(Settings.StopOnExit);
    }
    internal void Start()
    {
        if (Paused || closed) return;
        Save(); Error = ""; desired = Settings.Model; pendingResume = false;
        if (job != null || starting) generation++;
        Pump(true);
    }
    internal void Stop()
    {
        pendingResume = false; desired = null; generation++; Error = "";
        Pump();
    }
    internal void Tick(bool game)
    {
        if (closed) return;
        if (game != playing)
        {
            playing = game;
            if (game && Settings.StopForGame)
            {
                pendingResume = desired.HasValue || job != null && !stopping;
                desired = null; generation++;
            }
            if (!game)
            {
                if (Settings.StopAfterGame) { desired = null; generation++; }
                else if (pendingResume && Settings.Resume) desired = Settings.Model;
                pendingResume = false;
            }
        }
        if (Paused && desired != null) { pendingResume = true; desired = null; generation++; }
        if (!Settings.StopForGame && pendingResume)
        {
            if (Settings.Resume) desired = Settings.Model;
            pendingResume = false;
        }
        Pump();
    }
    static string Explain(Exception e) => e switch
    {
        InvalidDataException or InvalidOperationException or TimeoutException => e.Message,
        FileNotFoundException => "Не найден файл движка или профиля.",
        UnauthorizedAccessException => "Нет доступа к файлам модели.",
        System.ComponentModel.Win32Exception win => "Ошибка Windows " + win.NativeErrorCode,
        _ => "Проверьте параметры модели и доступ к файлам."
    };
    async void Pump(bool restart = false)
    {
        if (closed || Busy) return;
        try
        {
            if (job != null && !job.Alive)
            {
                if (checking) return;
                job.Stop(Dir); job.Dispose(); job = null;
                if (desired != null && !restart) { Error = "Движок завершился. Проверьте параметры и память."; desired = null; }
            }
            if (job != null && (restart || desired != job.Id.Model))
            {
                stopping = true;
                var old = job;
                await Task.Run(() => old.Stop(Dir));
                old.Dispose(); job = null; ready = false; stopping = false;
                if (closed) return;
            }
            if (job == null && desired is int id && !Paused)
            {
                starting = true;
                long ticket = generation;
                var next = await Task.Run(() => StrataJob.Start(id, Dir, true));
                if (closed || generation != ticket || desired != id || Paused)
                {
                    try { next.Stop(Dir); } finally { next.Dispose(); }
                    starting = false; return;
                }
                job = next; started = Environment.TickCount64; starting = false; ready = false;
                job.OnExit(Settings.StopOnExit);
            }
            if (job != null && !ready && !checking)
            {
                checking = true;
                var active = job;
                try
                {
                    bool ok = await Task.Run(() => active.ReadyNow(Dir));
                    if (job == active && !closed && !stopping)
                    {
                        ready = ok;
                        if (!ok && Environment.TickCount64 - started > 300000) { Stop(); Error = "Нет ответа за 5 минут. Проверьте параметры."; return; }
                    }
                }
                finally { checking = false; }
            }
        }
        catch (Exception e) { starting = stopping = false; desired = null; Error = Explain(e); }
    }
    public void Dispose()
    {
        closed = true;
        if (stopping || job == null) return;
        // The job's configured limit releases the engine tree even on a crash.
        job.Dispose(); job = null;
    }
}
