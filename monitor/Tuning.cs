using System.Text.Json;
using System.Text.Json.Nodes;

static class Tuning
{
    static int Context(JsonArray args)
    {
        for (int i = 0; i + 1 < args.Count; i++)
            if (args[i]?.ToString() is "--max-context" or "--ctx") return i + 1;
        return -1;
    }
    internal static string[] Show(int model)
    {
        try
        {
            var cfg = StrataProfile.Json(StrataProfile.FileName(model))["Config"];
            var args = cfg["args"].AsArray();
            int pos = Context(args);
            return [pos<0?"—":args[pos].ToString(),cfg["sampling"]?["temperature"]?.ToString()??"Auto",
                cfg["sampling"]?["top_p"]?.ToString()??"Auto"];
        }
        catch { return ["—", "—", "—"]; }
    }

    // Only the next launch sees edits. The running engine owns its own snapshot.
    internal static void Change(int model, int field, int step)
    {
        var file = StrataProfile.FileName(model);
        var profile = StrataProfile.Json(file);
        var cfg = profile["Config"];
        if (field == 0)
        {
            var args = cfg["args"].AsArray();
            int pos = Context(args);
            if (pos < 0) return;
            int value = int.Parse(args[pos].ToString());
            args[pos] = Math.Clamp(step > 0 ? checked(value * 2) : value / 2, 1024, 1048576).ToString();
        }
        else
        {
            cfg["sampling"] ??= new JsonObject();
            var sampling = cfg["sampling"];
            var key = field == 1 ? "temperature" : "top_p";
            var value = sampling[key]?.GetValue<double>() ?? 1;
            sampling[key] = Math.Round(Math.Clamp(value + step * 0.05, field == 1 ? 0 : 0.05, field == 1 ? 2 : 1), 2);
        }
        File.WriteAllText(file + ".new", profile.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".new", file, true);
    }
}
