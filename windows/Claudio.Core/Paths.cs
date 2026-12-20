using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Claudio;

public static class Paths
{
    /// %APPDATA%\Claudio : réglages, mémoire, clé API, bench.
    public static string Data
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claudio");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    /// %LOCALAPPDATA%\Claudio : journal.
    public static string LocalData
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claudio");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static void AppendLine(string file, string line)
    {
        try { File.AppendAllText(file, line + "\n", new UTF8Encoding(false)); } catch { }
    }
}

/// Journal (équivalent de ~/Library/Logs/Claudio.log).
public static class Log
{
    public static string File => Path.Combine(Paths.LocalData, "Claudio.log");
    static readonly object gate = new();
    public static void I(string s) => Write("· " + s);
    public static void W(string s) => Write("! " + s);
    static void Write(string s)
    {
        var line = $"{DateTime.Now:yyyy-MM-ddTHH:mm:ss.fff} {s}";
        lock (gate)
        {
            try { Console.Error.WriteLine(line); } catch { }
            Paths.AppendLine(File, line);
        }
    }
}

/// Réglages persistants (équivalent de UserDefaults) : %APPDATA%\Claudio\settings.json.
public static class Settings
{
    static readonly object gate = new();
    static JsonObject? cache;
    static string FilePath => Path.Combine(Paths.Data, "settings.json");

    static JsonObject Load()
    {
        if (cache != null) return cache;
        try { cache = J.Parse(System.IO.File.ReadAllText(FilePath)) as JsonObject; } catch { }
        return cache ??= new JsonObject();
    }

    public static string? GetString(string k) { lock (gate) return J.Str(Load(), k); }
    public static double? GetDouble(string k) { lock (gate) return J.Num(Load(), k); }
    public static bool? GetBool(string k)
    {
        lock (gate) return Load()[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    }

    public static void Set(string k, JsonNode? v)
    {
        lock (gate)
        {
            var o = Load();
            o[k] = v;
            try { System.IO.File.WriteAllText(FilePath, J.Dump(o)); } catch { }
        }
    }
}

/// Mémoire permanente (comme memory.md / preferences.md de Skydive).
public static class Memory
{
    public static string File => Path.Combine(Paths.Data, "memory.md");
    public const int MaxWords = 1500;

    public static string Load()
    {
        string s;
        try { s = System.IO.File.ReadAllText(File); } catch { return ""; }
        var words = s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= MaxWords) return s.Trim();
        return string.Join(" ", words.Skip(words.Length - MaxWords));
    }

    public static void Add(string fact) => Paths.AppendLine(File, "- " + fact.Trim());
    public static void Clear() { try { System.IO.File.Delete(File); } catch { } }
}
