# Smooth Monitor

Build on Windows x64 with the .NET 9 SDK and the Rust toolchain used by Smooth. Run from the repository root.

```powershell
cargo build --release
dotnet publish monitor -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o target/release
dotnet run --project tests/monitor
target/release/SmoothMonitor.exe --sensors
```

Keep SmoothMonitor.exe beside smooth.exe. The companion requires the .NET 9 runtime. The shell exchanges line-delimited JSON and commands with the companion over redirected standard streams. Existing installations can turn on GPU, Strata and FPS / Frametime under Islands.

## Measurements

Smooth keeps its native CPU load sampler. LibreHardwareMonitor supplies GPU core temperature, utilization and dedicated memory in MiB. The adapter with the most dedicated memory wins. CPU temperature comes from LibreHardwareMonitor directly when privileged or from a compatible local metrics service. The sensor probe runs for a few seconds without starting a model.

Frame capture uses a local metrics service backed by PresentMon. Set the string field `pipe` in `%LOCALAPPDATA%\Smooth\metrics.json` to its local pipe name. There is no default endpoint. The pipe accepts a little-endian 32-bit process ID for frame capture or the signed minimum for CPU samples. A positive ID requests only frames. The service streams UTF-8 JSON lines with numeric pid and fps fields. CPU requests return one JSON array with Name and Celsius fields per sensor. Smooth displays the rolling rate and mean frame interval (1000 / FPS) at the left end of the regular bar on the foreground game's screen. Turn off **Step aside for games** to keep the bar visible in full-screen games. The counter disappears outside games without changing the saved order. Stale data clears after one second. Use borderless presentation for desktop overlays. No injection or input hooks are required for the counter.

## Local Strata profiles

Settings and profiles live under `%LOCALAPPDATA%\Smooth\Strata`. Create consecutive files named `profile-0.json`, `profile-1.json` and so on. Only use trusted profiles. They specify local executables and their environment. The model settings button opens the selected file or the folder if empty.

Each JSON object contains the following fields.

- `Name` is the display name. `Python` and `Cwd` select the interpreter and working directory for Strata's serve.server module.
- `Config` is the Strata engine configuration, including `exe`, `args` and any model-specific fields. The context control recognizes --ctx and --max-context. Temperature and top_p update the sampling object.
- `PythonHash` and `EngineHash` contain the SHA-256 digests of the interpreter and Config.exe. Use Get-FileHash on each trusted binary.
- `NetworkFile` references the server JSON. Its host, port and api_key_file must match `Host`, `Port` and `KeyFile` respectively. The address must be local. The key stays in the external Strata environment file.
- `Engines` lists process names without extensions to check before launch, including the configured engine. `ReservedPorts` lists additional ports that must be free.
- `Env` is a string dictionary and `Server` is an array of extra server arguments. Use an empty object and array if unused.

Model selection and edits take effect on load or reload. Automatic startup defaults to off. Game suspension tracks live processes across focus changes. Resume only restores a previously requested model. Manual stop cancels pending resume. The controller checks ownership before reattaching and leaves externally started servers alone.
