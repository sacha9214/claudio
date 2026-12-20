using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Claudio;

/// Identifiants : jeton `ant auth print-credentials --access-token` si `ant` est installé,
/// sinon ANTHROPIC_API_KEY, sinon %APPDATA%\Claudio\api_key. Aucune clé dans le code.
public static class Auth
{
    public static string KeyFile => Path.Combine(Paths.Data, "api_key");
    static (string tok, DateTime at)? cached;
    static readonly object gate = new();

    public static Dictionary<string, string> Headers()
    {
        lock (gate)
        {
            if (cached is var (t0, d0) && (DateTime.UtcNow - d0).TotalSeconds < 240)
                return new() { ["authorization"] = "Bearer " + t0 };
            if (FindAnt() is string ant && RunAnt(ant) is string tok)
            {
                cached = (tok, DateTime.UtcNow);
                return new() { ["authorization"] = "Bearer " + tok };
            }
            var env = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            if (!string.IsNullOrWhiteSpace(env)) return new() { ["x-api-key"] = env.Trim() };
            try
            {
                var k = File.ReadAllText(KeyFile).Trim();
                if (k.Length > 0) return new() { ["x-api-key"] = k };
            }
            catch { }
            throw new CError("Pas d'identifiants Claude API : lance « ant auth login » ou mets ta clé dans %APPDATA%\\Claudio\\api_key");
        }
    }

    public static bool Available { get { try { Headers(); return true; } catch { return false; } } }

    static string? FindAnt()
    {
        bool win = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        string[] names = win ? new[] { "ant.exe", "ant.cmd", "ant.bat" } : new[] { "ant" };
        var dirs = new List<string>((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        dirs.Add(Path.Combine(home, ".local", "bin"));
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ant"));
        if (!win) { dirs.Add("/opt/homebrew/bin"); dirs.Add("/usr/local/bin"); }
        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            foreach (var n in names)
            {
                try { var p = Path.Combine(d.Trim('"'), n); if (File.Exists(p)) return p; } catch { }
            }
        }
        return null;
    }

    static string? RunAnt(string ant)
    {
        try
        {
            bool script = ant.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || ant.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            var psi = new ProcessStartInfo
            {
                FileName = script ? "cmd.exe" : ant,
                Arguments = script ? $"/c \"\"{ant}\" auth print-credentials --access-token\"" : "auth print-credentials --access-token",
                RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return null; }
            var t = outTask.Result.Trim();
            return p.ExitCode == 0 && t.Length > 0 ? t : null;
        }
        catch { return null; }
    }
}
