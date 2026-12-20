using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Claudio;

/// `dotnet run --project Claudio.Tests -- --api-check` : envoie à l'API les vraies requêtes de la version Windows
/// (consigne + outils de chaque mode, préchauffe max_tokens 0), puis une vraie demande en mode Éclair
/// sans capture, pour vérifier que la consigne Windows est acceptée et que la réponse se lit avec Eclair.Parse.
static class ApiCheck
{
    const string Hotkeys = "Raccourcis système Windows (réglages de ce PC) : Win = menu Démarrer ; Alt+Espace = Claudio.";

    static (int code, string text) Post(JsonObject body, bool threaded, bool smart)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        using var r = new HttpRequestMessage(HttpMethod.Post, Request.Url);
        r.Headers.TryAddWithoutValidation("anthropic-version", Request.Version);
        if (Request.Betas(threaded, smart, true) is string b) r.Headers.TryAddWithoutValidation("anthropic-beta", b);
        foreach (var kv in Auth.Headers()) r.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        r.Content = new StringContent(J.Dump(body), Encoding.UTF8, "application/json");
        using var resp = http.Send(r);
        return ((int)resp.StatusCode, resp.Content.ReadAsStringAsync().Result);
    }

    public static bool Run()
    {
        bool ok = true;
        var msg = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "." });
        foreach (Mode m in Enum.GetValues<Mode>())
            foreach (bool esc in new[] { false, true })
            {
                if (esc && m.Sonnet()) continue;
                var b = Request.Body(msg, 0, false, ThreadMode.None, m, esc, 800, 500, Hotkeys, true);
                b.Remove("tool_choice");
                var (code, txt) = Post(b, false, m.Sonnet() || esc);
                bool good = code == 200;
                ok &= good;
                Console.WriteLine($"{(good ? "✓" : "✗")} préchauffe {m}{(esc ? " (escaladé)" : "")} → {code}{(good ? "" : " " + txt[..Math.Min(400, txt.Length)])}");
            }

        // vraie demande Éclair+ (Haiku), thread créé, sans image : on attend des lignes de commande Éclair
        var task = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["content"] = "Tâche : ouvre la calculatrice Windows et calcule 12 × 7. (Test hors ligne : pas de capture d'écran, agis à l'aveugle.)",
        });
        var body = Request.Body(task, 400, false, ThreadMode.Create, Mode.eclairPlus, false, 800, 500, Hotkeys, true);
        var (c2, t2) = Post(body, true, Mode.eclairPlus.Sonnet());
        if (c2 != 200) { Console.WriteLine($"✗ demande Éclair → {c2} {t2[..Math.Min(400, t2.Length)]}"); return false; }
        var j = J.Parse(t2) as JsonObject;
        var act = (j?["content"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => J.Str(x, "type") == "tool_use");
        var raw = act?["input"]?["commands"]?.ToString() ?? act?["input"]?.ToJsonString() ?? "";
        Console.WriteLine($"  stop_reason={J.Str(j!, "stop_reason")} thread={(j!["thread"] != null ? "oui" : "?")}");
        Console.WriteLine("  act : " + raw.Replace("\n", " ⏎ "));
        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int parsed = lines.Count(l => Eclair.Parse(l, "t") != null);
        bool g2 = act != null && parsed > 0;
        ok &= g2;
        Console.WriteLine($"{(g2 ? "✓" : "✗")} demande Éclair : {parsed}/{lines.Length} lignes comprises par Eclair.Parse");

        // nouvelle règle de la consigne : couper le son d'un onglet = « sound off »
        var t3 = new JsonArray(new JsonObject
        {
            ["role"] = "user",
            ["content"] = "App au premier plan : Google Chrome (fenêtre « Lofi music - YouTube »).\nDemande : coupe le son de cet onglet. (Test hors ligne : pas de capture d'écran.)",
        });
        var b3 = Request.Body(t3, 300, false, ThreadMode.None, Mode.eclairPlus, false, 800, 500, Hotkeys, true);
        var (c3, r3) = Post(b3, false, Mode.eclairPlus.Sonnet());
        var j3 = J.Parse(r3) as JsonObject;
        var act3 = (j3?["content"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => J.Str(x, "type") == "tool_use");
        var raw3 = act3?["input"]?["commands"]?.ToString() ?? "";
        var blocks3 = raw3.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Eclair.Parse(l, "t")).ToList();
        bool g3 = c3 == 200 && blocks3.Any(b => J.Str(b, "name") == "tab_sound" && J.Bool(J.Obj(b, "input"), "mute", false));
        ok &= g3;
        Console.WriteLine($"  act : {raw3.Replace("\n", " ⏎ ")}");
        Console.WriteLine($"{(g3 ? "✓" : "✗")} « coupe le son de cet onglet » → sound off (tab_sound mute=true){(c3 != 200 ? " — " + r3[..Math.Min(300, r3.Length)] : "")}");
        return ok;
    }
}
