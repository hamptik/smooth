using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

sealed class StrataOptions
{
    public int Model { get; set; }
    public bool StopForGame { get; set; } = true;
    public bool Resume { get; set; } = true;
    public bool StopAfterGame { get; set; }
    public bool StopOnExit { get; set; } = true;
    public bool AutoStart { get; set; }

    public static StrataOptions Read(string file)
    {
        try
        {
            var o = JsonSerializer.Deserialize<StrataOptions>(File.ReadAllText(file));
            if (o != null && StrataProfile.Exists(o.Model)) return o;
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return new();
    }
    public void Save(string file)
    {
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(this));
        File.Move(file + ".new", file, true);
    }
}

sealed record StrataProfile(string Name, string Python, string PythonHash, string EngineHash, string Cwd,
    string NetworkFile, string KeyFile, string Host, int Port, int[] ReservedPorts, string[] Engines,
    Dictionary<string, string> Env, string[] Server, JsonObject Config)
{
    internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Smooth", "Strata");
    internal static string FileName(int i) => Path.Combine(Root, $"profile-{i}.json");
    internal static bool Exists(int i) => i >= 0 && File.Exists(FileName(i));
    internal static JsonObject Json(string path) => JsonNode.Parse(File.ReadAllText(path)).AsObject();
    internal static string Label(int i)
    {
        try { return Json(FileName(i))["Name"].ToString(); }
        catch { return "—"; }
    }
    internal static StrataProfile Read(int i)
    {
        var p = Json(FileName(i)).Deserialize<StrataProfile>();
        static bool Verified(string path, string hash)
        {
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase);
        }
        var engine = p.Config["exe"].ToString();
        if (!Verified(p.Python, p.PythonHash) || !Verified(engine, p.EngineHash) ||
           !Directory.Exists(p.Cwd) || !Path.IsPathFullyQualified(p.Cwd) || !Path.IsPathFullyQualified(p.KeyFile) ||
           !p.Engines.Contains(Path.GetFileNameWithoutExtension(engine), StringComparer.OrdinalIgnoreCase) ||
           p.Port is < 1 or > 65535 || p.Config["args"] is not JsonArray)
            throw new InvalidDataException("Проверьте профиль и версию движка.");
        return p;
    }
}
