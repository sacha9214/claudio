using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace Claudio;

/// Apps installées (menu Démarrer + apps du Store), lancement, et navigateur utilisé.
static class Apps
{
    public sealed record Entry(string Name, string Target, bool AppsFolder);

    static List<Entry>? cache;
    static DateTime cacheAt;
    static readonly object gate = new();

    /// Lance `f` sur un fil STA (les objets COM du Shell l'exigent).
    static T Sta<T>(Func<T> f)
    {
        T result = default!;
        Exception? err = null;
        var th = new Thread(() => { try { result = f(); } catch (Exception e) { err = e; } });
        th.SetApartmentState(ApartmentState.STA);
        th.IsBackground = true;
        th.Start();
        th.Join(5000);
        if (err != null) throw err;
        return result;
    }

    /// Toutes les apps du dossier « shell:AppsFolder » (celles du menu Démarrer, Store compris),
    /// plus les raccourcis .lnk du menu Démarrer en secours. Mis en cache 5 min.
    public static List<Entry> Installed()
    {
        lock (gate)
        {
            if (cache != null && (DateTime.UtcNow - cacheAt).TotalMinutes < 5) return cache;
            var list = new List<Entry>();
            try
            {
                list.AddRange(Sta(() =>
                {
                    var r = new List<Entry>();
                    var t = Type.GetTypeFromProgID("Shell.Application");
                    if (t == null) return r;
                    dynamic shell = Activator.CreateInstance(t)!;
                    dynamic folder = shell.NameSpace("shell:AppsFolder");
                    foreach (dynamic item in folder.Items())
                    {
                        string name = item.Name, path = item.Path;
                        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path)) r.Add(new Entry(name, path, true));
                    }
                    return r;
                }));
            }
            catch (Exception e) { Log.W("liste des apps (AppsFolder) : " + e.Message); }
            foreach (var dir in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            })
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, "Programs"), "*.lnk", SearchOption.AllDirectories))
                    {
                        var n = Path.GetFileNameWithoutExtension(f);
                        if (!list.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) list.Add(new Entry(n, f, false));
                    }
                }
                catch { }
            }
            // ignorer désinstalleurs et aides
            list = list.Where(e => !AppNames.Norm(e.Name).Contains("uninstall") && !AppNames.Norm(e.Name).Contains("desinstaller")).ToList();
            cache = list; cacheAt = DateTime.UtcNow;
            return list;
        }
    }

    public static Entry? Find(string name) =>
        AppNames.Find(name, Installed().Select(e => (e.Name, e)).ToList());

    public static string Suggestions(string name) => AppNames.Suggestions(name, Installed().Select(e => e.Name));

    static void ShellOpen(string target, string? args = null)
    {
        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        if (args != null) psi.Arguments = args;
        Process.Start(psi);
    }

    public static void Launch(Entry e)
    {
        if (e.AppsFolder) Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + e.Target) { UseShellExecute = true });
        else ShellOpen(e.Target);
    }

    /// Ouvre une app, un dossier, une page ms-settings: ou une URL. Renvoie (nom affiché, est-ce une URL).
    public static (string name, bool url) Open(string t)
    {
        t = t.Trim().Trim('"');
        if (t.Contains("://") || t.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            var u = t.Contains("://") ? t : "https://" + t;
            if (CurrentBrowser() is string br)
            {
                // comme quand tu cliques un lien : dans le navigateur que tu utilises (Chrome…), nouvel onglet
                var exe = Path.GetFileNameWithoutExtension(br).ToLowerInvariant();
                Process.Start(new ProcessStartInfo(br, exe == "firefox" ? $"-new-tab \"{u}\"" : $"\"{u}\"") { UseShellExecute = false });
                return (BrowserName(exe), true);
            }
            ShellOpen(u);
            return ("le navigateur par défaut", true);
        }
        // schémas Windows (ms-settings:, shell:, mailto:…) et chemins
        var expanded = Environment.ExpandEnvironmentVariables(t);
        bool drivePath = t.Length >= 2 && t[1] == ':' && char.IsLetter(t[0]);   // C:\…
        if (!drivePath && System.Text.RegularExpressions.Regex.IsMatch(t, @"^[a-zA-Z][a-zA-Z0-9+.\-]+:"))
        {
            ShellOpen(t);
            return (t, false);
        }
        if (Directory.Exists(expanded) || File.Exists(expanded))
        {
            ShellOpen(expanded);
            return (Path.GetFileName(expanded.TrimEnd('\\')) is { Length: > 0 } n ? n : expanded, false);
        }
        if (Find(t) is Entry e) { Launch(e); return (e.Name, false); }
        if (AppNames.BuiltinFor(t) is string cmd) { ShellOpen(cmd); return (t, false); }
        throw new CError($"aucune app nommée « {t} ».{Suggestions(t)} N'essaie pas au hasard.");
    }

    // MARK: app au premier plan

    public static (uint pid, string name, string title) Front()
    {
        var h = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(h, out var pid);
        var title = Native.WindowTitle(h);
        string name = "?";
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
            try
            {
                var d = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) name = d!;
            }
            catch { }   // app lancée en administrateur : pas d'accès au module
        }
        catch { }
        // apps du Store hébergées par ApplicationFrameHost : le titre de la fenêtre est le vrai nom
        if (name.Contains("Application Frame Host", StringComparison.OrdinalIgnoreCase) || name == "ApplicationFrameHost")
            name = title.Length > 0 ? title : name;
        return (pid, name, title);
    }

    public static string FrontName() { var f = Front(); return f.title.Length > 0 && f.title != f.name ? $"{f.name} (fenêtre « {f.title} »)" : f.name; }

    // MARK: navigateur utilisé (les liens s'ouvrent dedans, pas dans le navigateur par défaut)

    static readonly HashSet<string> BrowserExes = new(StringComparer.OrdinalIgnoreCase)
        { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "chromium", "zen" };
    static string? lastBrowser;
    static Native.WinEventProc? hookProc;   // gardé en vie (sinon le ramasse-miettes le libère)

    static string BrowserName(string exe) => exe switch
    {
        "chrome" => "Google Chrome", "msedge" => "Microsoft Edge", "firefox" => "Firefox", "brave" => "Brave",
        "opera" => "Opera", "vivaldi" => "Vivaldi", "arc" => "Arc", _ => exe,
    };

    static string? ExeOf(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return BrowserExes.Contains(p.ProcessName) ? p.MainModule?.FileName : null; }
        catch { return null; }
    }

    /// À appeler sur le fil de l'interface (le crochet a besoin de sa boucle de messages).
    public static void WatchBrowsers()
    {
        if (hookProc != null) return;
        hookProc = (_, _, hwnd, _, _, _, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (ExeOf(pid) is string exe) lastBrowser = exe;
            // Chrome, Edge, Electron : l'arbre UIA de la page est prêt quand Claudio en a besoin
            var h = hwnd;
            System.Threading.ThreadPool.QueueUserWorkItem(_ => Uia.WakeWeb(h));
        };
        Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, hookProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    /// Navigateur au premier plan, sinon le dernier utilisé, sinon Chrome s'il est ouvert ; null = navigateur par défaut.
    public static string? CurrentBrowser()
    {
        if (ExeOf(Front().pid) is string f) return f;
        if (lastBrowser != null && File.Exists(lastBrowser)) return lastBrowser;
        try
        {
            foreach (var p in Process.GetProcessesByName("chrome"))
                using (p) { try { if (p.MainModule?.FileName is string fn) return fn; } catch { } }
        }
        catch { }
        return null;
    }

    /// Nom de processus du navigateur au premier plan (chrome, msedge, firefox…), sinon null.
    public static string? FrontBrowser()
    {
        try { using var p = Process.GetProcessById((int)Front().pid); return BrowserExes.Contains(p.ProcessName) ? p.ProcessName.ToLowerInvariant() : null; }
        catch { return null; }
    }

    public static string BrowserTitle(string exe) => BrowserName(exe);

    /// L'Explorateur de fichiers (ou le Bureau) est au premier plan : Suppr y envoie à la corbeille.
    public static bool ExplorerFront()
    {
        try { using var p = Process.GetProcessById((int)Front().pid); return p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // MARK: lancement au démarrage (clé Run de l'utilisateur, comme SMAppService)

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool LaunchAtLogin
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Claudio") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("Claudio", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("Claudio", false);
        }
    }
}
