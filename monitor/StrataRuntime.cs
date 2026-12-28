using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Net.NetworkInformation;
using System.Net;

internal sealed class StrataJob : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Startup
    {
        public int size; public nint reserved, desktop, title;
        public uint x, y, width, height, columns, lines, fill, flags;
        public ushort show, bytes; public nint extra, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)] struct Info { public nint process, thread; public int pid, tid; }
    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long user, total; public uint flags; public nuint min, max; public uint active; public nuint affinity; public uint priority, scheduling;
        public ulong r, w, o, rb, wb, ob; public nuint memory, jobMemory, peak, jobPeak;
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateJobObject(nint sa, string name);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle OpenJobObject(uint access, bool inherit, string name);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(SafeFileHandle h, int cls, ref Limits info, int length);
    [DllImport("kernel32", SetLastError = true)] static extern bool TerminateJobObject(SafeFileHandle h, uint status);
    [DllImport("kernel32", SetLastError = true)] static extern bool AssignProcessToJobObject(SafeFileHandle h, nint p);
    [DllImport("kernel32", SetLastError = true)] static extern bool IsProcessInJob(SafeProcessHandle p, SafeFileHandle h, out bool member);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcess(string path, StringBuilder cmd, nint p, nint t, bool inherit, uint flags, nint env, string cwd, ref Startup si, out Info info);
    [DllImport("kernel32", SetLastError = true)] static extern uint ResumeThread(nint thread);
    [DllImport("kernel32")] static extern bool TerminateProcess(nint process, uint code);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);

    internal record Identity(Guid Key, int Pid, long Created, int Model, string Host, int Port);
    string[] engineNames = [];
    readonly SafeFileHandle job;
    readonly Process process;
    internal readonly Identity Id;
    bool stopAtExit;
    internal string Ready(string dir) => Path.Combine(dir, Id.Key.ToString("N") + ".ready");
    internal bool Alive { get { try { return !process.HasExited; } catch { return false; } } }
    static string Name(Guid key) => @"Local\Smooth.Strata." + key.ToString("N");
    StrataJob(SafeFileHandle j, Process p, Identity id) { job = j; process = p; Id = id; }
    public void OnExit(bool stop)
    {
        stopAtExit = stop;
        if (job == null) return;
        var info = new Limits { flags = stop ? 0x2000u : 0 };
        if (!SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<Limits>())) throw new Win32Exception();
    }
    internal static StrataJob Attach(string dir)
    {
        var file = Path.Combine(dir, "owner.json");
        if (!File.Exists(file)) return null;
        var id = JsonSerializer.Deserialize<Identity>(File.ReadAllText(file));
        if (id == null || !StrataProfile.Exists(id.Model)) return null;
        var h = OpenJobObject(0x000e, false, Name(id.Key));
        if (h.IsInvalid) { h.Dispose(); h = null; }
        Process p = null;
        try
        {
            p = Process.GetProcessById(id.Pid);
            // Windows can remove the job name after its final handle closes.
            // An opted-out server may still be alive. Pin its process handle,
            // creation time, executable, session and the matching run record.
            using var self = Process.GetCurrentProcess();
            var profile = StrataProfile.Read(id.Model);
            var expected = profile.Python;
            if (p.StartTime.ToUniversalTime().Ticks != id.Created || p.SessionId != self.SessionId ||
                !string.Equals(p.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase) ||
                h != null && (!IsProcessInJob(p.SafeHandle, h, out var yes) || !yes) ||
                h == null && File.ReadAllText(Path.Combine(dir, id.Key.ToString("N") + ".keep")) != id.Created.ToString())
                throw new InvalidDataException("Проверка владельца Strata не пройдена.");
            return new(h, p, id) { directory = dir, engineNames = profile.Engines };
        }
        catch { p?.Dispose(); h?.Dispose(); return null; }
    }
    internal static string Quote(string arg)
    {
        var s = new StringBuilder("\""); int slashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            s.Append('\\', c == '"' ? 2 * slashes + 1 : slashes).Append(c); slashes = 0;
        }
        return s.Append('\\', 2 * slashes).Append('"').ToString();
    }
    internal static StrataJob Start(int index, string dir, bool stop)
    {
        var profile = StrataProfile.Read(index);
        using var gate = new Mutex(false, @"Global\Smooth-Strata-Model");
        try { if (!gate.WaitOne(0)) throw new InvalidOperationException("Модель уже запускается."); }
        catch (AbandonedMutexException) { }
        try
        {
            var network = StrataProfile.Json(profile.NetworkFile);
            var host = network["host"].ToString(); int port = (int)network["port"];
            var file = profile.KeyFile;
            if (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                ip.Equals(IPAddress.Any) || port != profile.Port || host != profile.Host || !string.Equals(file, network["api_key_file"]?.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Проверьте сетевой профиль Strata.");
            if (!NetworkInterface.GetAllNetworkInterfaces().Any(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip))))
                throw new InvalidDataException("Адрес Strata недоступен на этом ПК.");
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port || profile.ReservedPorts.Contains(e.Port)))
                throw new InvalidOperationException("Порт модели занят. Другой процесс не остановлен.");
            for (int i = 0; i < 20 && !EnginesIdle(profile.Engines); i++) Thread.Sleep(200);
            if (!EnginesIdle(profile.Engines))
                throw new InvalidOperationException("Другой движок уже работает.");
            var key = Regex.Match(File.ReadAllText(file), @"\ASTRATA_API_KEY=([0-9a-f]{64})\r?\n?\z");
            if (!key.Success) throw new InvalidDataException("Проверьте файл авторизации Strata.");
            Directory.CreateDirectory(dir);
            var guid = Guid.NewGuid();
            var prefix = Path.Combine(dir, guid.ToString("N"));
            var exe = profile.Python;
            var args = new List<string>();
            var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                string k = (string)e.Key;
                if (!k.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase) && !k.StartsWith("STRATA_", StringComparison.OrdinalIgnoreCase) &&
                   k is not ("GGML_CUDA_ENABLE_UNIFIED_MEMORY" or "GGML_CUDA_DISABLE_GRAPHS" or "PYTHONHOME" or "PYTHONPATH")) env[k] = (string)e.Value;
            }
            foreach (var pair in profile.Env) env[pair.Key] = pair.Value;
            {
                var config = profile.Config;
                config["log"] = Path.Combine(dir, "engine-" + index + ".log");
                var path = prefix + ".json";
                File.WriteAllText(path, config.ToJsonString());
                env["STRATA_API_KEY"] = key.Groups[1].Value;
                env["PYTHONNOUSERSITE"] = "1"; env["PYTHONUTF8"] = "1"; env["PYTHONIOENCODING"] = "utf-8";
                env["SMOOTH_STRATA_LOG"] = Path.Combine(dir, "startup-" + index + ".log");
                const string bootstrap = "import os,runpy,sys; sys.stderr=sys.stdout=open(os.environ.pop('SMOOTH_STRATA_LOG'),'w',encoding='utf-8',buffering=1); runpy.run_module('serve.server',run_name='__main__',alter_sys=True)";
                args.AddRange(["-c",bootstrap,"--engine","strata","--config",path,"--offline",
                    (bool?)config["fit_max_tokens"]==true?"--fit-max-tokens":"--no-fit-max-tokens","--ready-file",prefix+".ready"]);
                args.AddRange(profile.Server);
            }
            args.AddRange(["--host", host, "--port", port.ToString()]);
            var cmd = new StringBuilder(string.Join(" ", args.Prepend(exe).Select(Quote)));
            var block = string.Join('\0', env.Select(e => e.Key + "=" + e.Value)) + "\0";
            var j = CreateJobObject(0, Name(guid));
            if (j.IsInvalid || Marshal.GetLastWin32Error() == 183) { j.Dispose(); throw new InvalidOperationException("Не создана группа процессов."); }
            var start = new Startup { size = Marshal.SizeOf<Startup>() };
            var ptr = Marshal.StringToHGlobalUni(block);
            Info pi = default; Process child = null;
            try
            {
                // No child can start GPU work before it belongs to our job.
                if (!CreateProcess(exe, cmd, 0, 0, false, 0x08000404, ptr, profile.Cwd, ref start, out pi)) throw new Win32Exception();
                if (!AssignProcessToJobObject(j, pi.process)) throw new Win32Exception();
                child = Process.GetProcessById(pi.pid);
                var id = new Identity(guid, pi.pid, child.StartTime.ToUniversalTime().Ticks, index, host, port);
                var result = new StrataJob(j, child, id) { directory = dir, engineNames = profile.Engines };
                result.OnExit(stop);
                File.WriteAllText(prefix + ".tmp", JsonSerializer.Serialize(id));
                File.Move(prefix + ".tmp", Path.Combine(dir, "owner.json"), true);
                if (ResumeThread(pi.thread) == uint.MaxValue) throw new Win32Exception();
                return result;
            }
            catch
            {
                if (pi.process != 0) TerminateProcess(pi.process, 1);
                child?.Dispose(); j.Dispose(); throw;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
                if (pi.thread != 0) CloseHandle(pi.thread); if (pi.process != 0) CloseHandle(pi.process);
            }
        }
        finally { gate.ReleaseMutex(); }
    }
    internal bool ReadyNow(string dir)
    {
        if (!Alive) return false;
        try
        {
            var state = StrataProfile.Json(Ready(dir));
            return state["api_state"]?.ToString() == "ready" && state["model_state"]?.ToString() is "ready" or "unloaded" or "lazy";
        }
        catch { return false; }
    }
    internal static bool EnginesIdle(string[] enginesToCheck)
    {
        foreach (var name in enginesToCheck)
        {
            var engines = Process.GetProcessesByName(name);
            foreach (var engine in engines) engine.Dispose();
            if (engines.Length != 0) return false;
        }
        return true;
    }
    internal void Stop(string dir)
    {
        if (job != null)
        {
            if (!TerminateJobObject(job, 0) && Alive) throw new Win32Exception();
        }
        else if (Alive) process.Kill(entireProcessTree: true);
        if (!process.WaitForExit(12000)) throw new TimeoutException("Strata завершает работу.");
        // The API parent exits before CUDA finishes releasing the child.
        for (int i = 0; i < 150 && !EnginesIdle(engineNames); i++) Thread.Sleep(100);
        try
        {
            if (JsonSerializer.Deserialize<Identity>(File.ReadAllText(Path.Combine(dir, "owner.json")))?.Key == Id.Key)
                File.Delete(Path.Combine(dir, "owner.json"));
            File.Delete(Ready(dir)); File.Delete(Path.ChangeExtension(Ready(dir), ".json"));
            File.Delete(Path.ChangeExtension(Ready(dir), ".keep"));
        }
        catch (IOException) { }
    }
    string directory;
    public void Dispose()
    {
        try
        {
            if (Alive && stopAtExit && job == null) process.Kill(entireProcessTree: true);
            if (Alive && !stopAtExit) File.WriteAllText(Path.ChangeExtension(Ready(directory), ".keep"), Id.Created.ToString());
        }
        catch { /* no exceptions during desktop shutdown */ }
        finally { job?.Dispose(); process.Dispose(); }
    }
}
