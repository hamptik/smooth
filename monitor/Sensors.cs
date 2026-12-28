using LibreHardwareMonitor.Hardware;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

sealed record Sensors(float? Cpu = null, float? Gpu = null, float? Load = null, float? Vram = null)
{
    internal static volatile Sensors Latest = new();
    static readonly string Channel = ReadChannel();
    static string ReadChannel()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Smooth", "metrics.json");
            using var config = JsonDocument.Parse(File.ReadAllText(file));
            if (config.RootElement.TryGetProperty("pipe", out var value) && value.ValueKind == JsonValueKind.String)
            {
                var name = value.GetString();
                if (name.Length is > 0 and <= 200 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) return name;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return null;
    }
    static NamedPipeClientStream Connect() => new(".", Channel, PipeDirection.InOut,
        PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);

    static async Task<float?> CpuTemperature()
    {
        using var pipe = Connect();
        using var timeout = new CancellationTokenSource(3000);
        await pipe.ConnectAsync(timeout.Token);
        await pipe.WriteAsync(BitConverter.GetBytes(int.MinValue), timeout.Token);
        using var reader = new StreamReader(pipe);
        using var doc = JsonDocument.Parse(await reader.ReadLineAsync(timeout.Token));
        return doc.RootElement.EnumerateArray()
            .OrderByDescending(s => s.GetProperty("Name").GetString() is "CPU Package" or "Core (Tctl/Tdie)" or "CPU (Tctl/Tdie)")
            .Select(s => (float?)s.GetProperty("Celsius").GetSingle()).FirstOrDefault(t => t is > 0 and <= 150);
    }

    internal static async Task Poll()
    {
        using var id = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        var pc = new Computer { IsGpuEnabled = true, IsCpuEnabled = elevated };
        try
        {
            pc.Open();
            while (true)
            {
                foreach (var h in pc.Hardware) h.Update();
                float? Value(IHardware h, SensorType kind, params string[] names) =>
                    names.Select(n => h?.Sensors.FirstOrDefault(s => s.SensorType == kind && s.Name == n)?.Value)
                        .FirstOrDefault(v => v >= 0 && float.IsFinite(v.Value));
                var gpu = pc.Hardware.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                    .OrderByDescending(h => Value(h, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total")).FirstOrDefault();
                var cpu = pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
                float? temp = Value(cpu, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "CPU (Tctl/Tdie)");
                if (temp == null && Channel != null) try { temp = await CpuTemperature(); } catch { /* Optional privileged sensor service. */ }
                Latest = new(temp, Value(gpu, SensorType.Temperature, "GPU Core"), Value(gpu, SensorType.Load, "GPU Core", "D3D 3D"),
                    Value(gpu, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used"));
                await Task.Delay(1000);
            }
        }
        finally { pc.Close(); }
    }

    internal sealed record Frame(int Pid, float Rate, long At);
    internal static volatile Frame Last;
    internal static async Task Capture(int pid, CancellationToken cancel)
    {
        if (Channel == null) return;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                using var pipe = Connect();
                await pipe.ConnectAsync(2000, cancel);
                await pipe.WriteAsync(BitConverter.GetBytes(pid), cancel);
                using var reader = new StreamReader(pipe);
                while (await reader.ReadLineAsync(cancel) is string line)
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.GetProperty("pid").GetInt32() == pid && root.TryGetProperty("fps", out var fps) && fps.GetSingle() > 0)
                        Last = new(pid, fps.GetSingle(), Environment.TickCount64);
                }
            }
            catch (Exception e) when (e is IOException or TimeoutException or JsonException or UnauthorizedAccessException) { }
            await Task.Delay(1500, cancel);
        }
    }
}
