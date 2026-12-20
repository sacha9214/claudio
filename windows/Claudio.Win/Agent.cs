using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Claudio;

/// Boucle d'agent : même logique que Agent.swift (streaming, threads, cache, préchauffe, Éclair,
/// escalade Haiku → Sonnet, réorientation pendant que tu parles, pause quand tu reprends la main).
sealed class Agent
{
    public Mode Mode = Mode.normal;
    public volatile bool Stop;
    public volatile bool Busy;
    public Action<string> OnStatus = _ => { };
    /// Statut « réfléchit » (l'orbe le reconnaît pour passer en mode réflexion).
    public const string Thinking = "thinking…";
    public Func<string, Task<bool>> Confirm = _ => Task.FromResult(false);
    public Action<JsonObject> Annotate = _ => { };
    public Metrics Metrics { get; private set; } = new();

    static readonly HttpClient http = new(new SocketsHttpHandler
    {
        MaxConnectionsPerServer = 4,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
        AutomaticDecompression = System.Net.DecompressionMethods.None,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    readonly Capture cap = Capture.Shared;

    /// Éclair auto : Haiku agit (rapide) et on passe sur Sonnet 5.5 dès que ça coince,
    /// comme le choix de modèle de Skydive (« default = fast », plus fort si besoin).
    public bool Escalated { get; private set; }
    bool convoSmart;
    /// Threads désactivés pour le reste de la session si l'API les refuse.
    bool threadsSupported = !(Settings.GetBool("nothreads") ?? false);

    JsonObject Body(IEnumerable<JsonNode?> messages, int maxTokens, bool stream, ThreadMode thread) =>
        Request.Body(messages, maxTokens, stream, thread, Mode, Escalated, cap.ImgW, cap.ImgH, SystemHotKeys.Summary, Request.UseFallbacks);

    HttpRequestMessage Req(JsonObject body, bool threaded, out int bytes)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, Request.Url);
        r.Headers.TryAddWithoutValidation("anthropic-version", Request.Version);
        if (Request.Betas(threaded, Mode.Sonnet() || Escalated, Request.UseFallbacks) is string b) r.Headers.TryAddWithoutValidation("anthropic-beta", b);
        foreach (var kv in Auth.Headers()) r.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        var json = J.Dump(body);
        bytes = Encoding.UTF8.GetByteCount(json);
        r.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return r;
    }

    /// Pré-chauffe le cache (outils + consigne) et la connexion TLS pendant que l'utilisateur parle.
    public void Prewarm()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var b = Body(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "." }), 0, false, ThreadMode.None);
                b.Remove("tool_choice");   // refusé avec max_tokens 0 ; n'influe pas sur le cache outils + consigne
                using var r = Req(b, false, out _);
                var t0 = Clock.Now;
                using var resp = await http.SendAsync(r);
                var txt = await resp.Content.ReadAsStringAsync();
                Log.I($"préchauffe {(Clock.Now - t0) * 1000:0} ms" + (txt.Contains("\"error\"") ? " : " + txt[..Math.Min(300, txt.Length)] : ""));
            }
            catch (Exception e) { Log.W("préchauffe : " + e.Message); }
        });
    }

    static JsonObject Image(string b64) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = b64 },
    };

    (JsonObject img, double seen)? Shot()
    {
        var t0 = Clock.Now;
        if (cap.Jpeg() is not { } j) return null;
        Metrics.CaptureMs.Add((Clock.Now - t0) * 1000);
        return (Image(j.b64), j.seenAt);
    }

    static JsonObject User(IEnumerable<JsonNode?> content) => new() { ["role"] = "user", ["content"] = J.CloneAll(content) };

    // MARK: conversation gardée entre deux demandes : historique, thread, résultats d'outils à rendre
    double lastActionAt;
    double modelSawAt;            // heure de la dernière image que le modèle a vue
    string currentTask = "";
    bool infoGuardUsed;
    string lastActionName = "";
    bool confirmedThisRun;        // l'utilisateur a validé une action sensible pendant cette tâche
    double closedAt;              // dernière fermeture (ctrl+w, alt+f4…) : une page peut demander confirmation
    string? finalMessage;

    /// L'action vise-t-elle quelque chose de sensible (envoyer, supprimer, acheter…) ? Renvoie un libellé court si oui.
    async Task<string?> Sensitive(string name, JsonObject a)
    {
        switch (name)
        {
            case "key":
            {
                var combo = J.Str(a, "text") ?? "";
                return Guards.IsSensitiveKey(combo, Apps.ExplorerFront()) ? "raccourci " + Guards.NormCombo(combo) : null;
            }
            case "press":
            {
                var l = J.Str(a, "label") ?? "";
                return Guards.IsSensitiveLabel(l) ? $"bouton « {l} »" : null;
            }
            case "menu":
            {
                var last = J.Strings(a["path"]).LastOrDefault() ?? "";
                return Guards.IsSensitiveLabel(last) ? $"menu « {last} »" : null;
            }
            case "left_click": case "double_click": case "triple_click":
            {
                var v = J.Doubles(a["coordinate"]);
                if (v.Length < 2) return null;
                var p = cap.ToPoints(v);
                var label = await Task.Run(() => Uia.LabelAt(p));
                return Guards.IsSensitiveLabel(label) ? $"bouton « {string.Concat(label.Take(40))} »" : null;
            }
            default: return null;
        }
    }
    (List<JsonNode> history, string? prevId, List<JsonNode> carry)? convo;
    double convoAt;
    public void Forget() => convo = null;

    // MARK: pause quand l'utilisateur reprend la souris ou le clavier (comme ClickPacing de Skydive)
    double lastUserInput = -10;
    public bool Paused { get; private set; }
    volatile bool batchInterrupted;
    public Action<bool> OnPause = _ => { };
    public void UserActivity() => lastUserInput = Clock.Now;

    // MARK: réorientation (steering)
    readonly object steerLock = new();
    readonly List<string> steering = new();
    /// Pause pendant que l'utilisateur parle (reprend à la consigne suivante).
    public volatile bool Hold;
    public void Steer(string text) { lock (steerLock) steering.Add(text); Hold = false; }
    public bool SteerPending { get { lock (steerLock) return steering.Count > 0; } }
    public List<string> TakeSteering() { lock (steerLock) { var s = steering.ToList(); steering.Clear(); return s; } }

    // MARK: boucle

    public async Task<string> Run(string task, double? speechStart = null)
    {
        Stop = false; Busy = true; finalMessage = null; Hold = false;
        currentTask = task; infoGuardUsed = false; confirmedThisRun = false; closedAt = 0;
        try { return await RunInner(task, speechStart); }
        finally { Busy = false; }
    }

    async Task<string> RunInner(string task, double? speechStart)
    {
        Metrics = new Metrics { SubmitAt = Clock.Now, SpeechStartAt = speechStart };
        if (cap.MaxEdge != Mode.MaxEdge()) { cap.MaxEdge = Mode.MaxEdge(); cap.Start(); }
        // plusieurs écrans : on filme celui où se trouve la souris (là où l'utilisateur travaille)
        if (Capture.DisplayAt(Control.MousePos) is { } d && d.DeviceName != cap.DisplayId) cap.Select(d.DeviceName);
        var selection = await Task.Run(Uia.SelectedText);
        // image prise APRÈS la demande (sinon on peut montrer au modèle un écran périmé)
        cap.WaitSettled(Metrics.SubmitAt, max: 0.4);
        if (Shot() is not { } shot0) return "No screen image.";
        var first = shot0.img;
        double seenAt = shot0.seen;
        var app = Apps.FrontName();
        // suite de la conversation précédente si elle date de moins de 5 min (comme Skydive)
        bool follow = convo != null && Clock.Now - convoAt < 300 && convo.Value.history.Count < 60;
        var history = follow ? convo!.Value.history.ToList() : new List<JsonNode>();   // copie complète (pour rejouer si le thread expire)
        string? prevId = follow ? convo!.Value.prevId : null;
        Escalated = Mode == Mode.eclair && follow && convoSmart;   // une suite reste sur le modèle qui a réussi
        var intro = $"App au premier plan : {app}.\n";
        var screens = Capture.ActiveDisplays();
        if (screens.Count > 1)
        {
            var list = string.Join(" · ", screens.Select((s, i) =>
                $"{i + 1}{(s.Primary ? " (principal)" : "")} {s.Bounds.Width}x{s.Bounds.Height}{(s.DeviceName == cap.DisplayId ? " ← affiché" : "")}"));
            intro += $"Écrans : {list}. Pour voir et agir sur un autre écran : screen N.\n";
        }
        if (selection != null)
            intro += $"Texte sélectionné par l'utilisateur : « {selection} »\nNote : s'il parle de « ça », « ce texte » ou de ce qu'il regarde, il parle peut-être de cette sélection (ou d'autre chose de visible).\n";
        intro += "Demande : " + task;
        intro += Lang.ReplyLine(task);
        if (!follow) { var mem = Memory.Load(); if (mem.Length > 0) intro = $"Ta mémoire (faits retenus) :\n{mem}\n\n" + intro; }
        var firstContent = new List<JsonNode?>();
        if (follow) firstContent.AddRange(convo!.Value.carry);
        firstContent.Add(J.Text(intro)); firstContent.Add(first);
        var pending = new List<JsonNode> { User(firstContent) };
        convo = null;
        bool nudged = false;

        for (int turn = 0; turn < 80; turn++)
        {
            if (Stop) return "Stopped.";
            OnStatus(Thinking);
            Metrics.Turns++;
            var asm = new Assembler();
            batchInterrupted = false;
            var results = new Dictionary<string, JsonObject>();
            var order = new List<string>();
            bool failed = false;
            var gate = new object();
            Task chain = Task.CompletedTask;
            double perceived = seenAt;
            modelSawAt = seenAt;

            Action<JsonObject> exec = block =>
            {
                var id = J.Str(block, "id") ?? "";
                lock (gate) order.Add(id);
                var prev = chain;
                chain = Task.Run(async () =>
                {
                    await prev;
                    bool skip; lock (gate) skip = failed || Stop;
                    var r = await Execute(block, perceived, skip);
                    lock (gate) { results[id] = r; if (J.Bool(r, "is_error")) failed = true; }
                });
            };
            asm.OnToolUse = exec;
            var reader = new Eclair.LineReader();
            var actIds = new List<string>();
            if (Mode.EclairLike())
            {
                reader.OnBlock = b => exec(b);
                asm.OnPartialInput = raw => reader.Feed(Eclair.PartialCommands(raw));
                asm.OnToolUse = b =>
                {
                    if (J.Str(b, "name") == "act")
                    {
                        if (J.Str(b, "id") is string id) actIds.Add(id);
                        reader.Feed(J.Str(J.Obj(b, "input"), "commands") ?? "", final: true);
                        reader.Reset();   // un éventuel 2e « act » repart d'un texte neuf
                    }
                    else exec(b);
                };
            }
            double sent = Clock.Now;
            int reqBytes = 0;
            string how = "plein";
            try
            {
                // continue (petit) -> sinon create/rejeu (tout l'historique) -> sinon sans thread
                var attempt = !threadsSupported ? ThreadMode.None : (prevId != null ? ThreadMode.Cont(prevId) : ThreadMode.Create);
                HttpResponseMessage? ok = null;
                for (int k = 0; k < 3; k++)
                {
                    IEnumerable<JsonNode> msgs = attempt.Kind == ThreadKind.Continue ? pending : history.Concat(pending);
                    var req = Req(Body(msgs, 4096, true, attempt), attempt.Threaded, out reqBytes);
                    sent = Clock.Now;
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    int code = (int)resp.StatusCode;
                    if (code == 200)
                    {
                        ok = resp;
                        how = attempt.Kind == ThreadKind.Continue ? "thread" : attempt.Kind == ThreadKind.Create ? (turn == 0 ? "thread créé" : "rejeu") : "plein";
                        break;
                    }
                    var txt = await resp.Content.ReadAsStringAsync();
                    resp.Dispose();
                    if (txt.Length > 4000) txt = txt[..4000];
                    var ec = J.Str(J.Obj(J.Obj(J.Parse(txt), "error"), "details"), "error_code");
                    if (attempt.Kind == ThreadKind.Continue && ec is "thread_not_found" or "thread_already_continued" or "thread_continue_in_flight")
                    { Log.W($"thread perdu ({ec}) → rejeu"); attempt = ThreadMode.Create; }
                    else if (ec == "thread_unsupported_request" || (ec == "thread_not_found" && attempt.Kind == ThreadKind.Create))
                    { Log.W($"threads indisponibles ({ec}) → sans thread"); threadsSupported = false; attempt = ThreadMode.None; }
                    else return $"API error {code}: {txt[..Math.Min(300, txt.Length)]}";
                }
                if (ok == null) return "API error: thread unavailable.";
                using (ok)
                {
                    using var stream = await ok.Content.ReadAsStreamAsync();
                    using var sr = new StreamReader(stream, Encoding.UTF8);
                    while (true)
                    {
                        var line = await sr.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
                        if (line == null) break;
                        if (!line.StartsWith("data:")) continue;
                        if (J.Parse(line[5..].Trim()) is not JsonNode ev) continue;
                        asm.Feed(ev);
                        if (Stop) break;
                    }
                }
            }
            catch (Exception e) { return "Erreur : " + e.Message; }
            double streamEnd = Clock.Now;
            await chain;   // le flux est fini : plus aucun bloc ne peut s'ajouter à la chaîne
            if (asm.FirstEventAt is double f) Metrics.FirstTokenMs.Add((f - sent) * 1000);
            // le thread n'est valable que si le message est allé jusqu'au bout
            prevId = (asm.Complete && asm.StopReason != "refusal" && threadsSupported) ? asm.MessageId : null;
            history.AddRange(pending);
            Metrics.InputTokens += J.Int(asm.Usage, "input_tokens") ?? 0;
            Metrics.CacheRead += J.Int(asm.Usage, "cache_read_input_tokens") ?? 0;
            Metrics.OutputTokens += J.Int(asm.Usage, "output_tokens") ?? 0;
            if (asm.StopReason == "refusal") return "Claude declined this request.";
            history.Add(new JsonObject { ["role"] = "assistant", ["content"] = asm.CleanBlocks() });
            var acts = asm.Blocks.Where(b => J.Str(b, "type") == "tool_use").Select(b =>
            {
                var n = J.Str(b, "name") ?? "?";
                var c = J.Obj(b, "input")?["coordinate"];
                return c != null ? n + J.Dump(c) : n;
            });
            if (Mode.EclairLike())
            {
                var txt = J.Str(J.Obj(asm.Blocks.FirstOrDefault(b => J.Str(b, "name") == "act"), "input"), "commands")
                    ?? J.Str(asm.Blocks.FirstOrDefault(b => J.Str(b, "type") == "text"), "text");
                if (txt != null) Log.I("éclair : " + string.Concat(txt.Replace("\n", " ⏎ ").Take(200)));
            }
            Log.I($"tour {turn + 1} [{how}] req {reqBytes / 1024} Ko · cache lu {J.Int(asm.Usage, "cache_read_input_tokens") ?? 0} écrit {J.Int(asm.Usage, "cache_creation_input_tokens") ?? 0} · " +
                  $"1er octet {((asm.FirstEventAt ?? streamEnd) - sent) * 1000:0} ms · flux {(streamEnd - sent) * 1000:0} ms · actions {(Clock.Now - streamEnd) * 1000:0} ms · " +
                  $"out {J.Int(asm.Usage, "output_tokens") ?? 0} tok · {string.Join(" ", acts)}");

            if (finalMessage is string fm)
            {
                var carry = Mode.EclairLike()
                    ? actIds.Select(id => (JsonNode)new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = "OK" }).ToList()
                    : order.Select(id =>
                    {
                        var r = results.TryGetValue(id, out var x) ? (JsonObject)x.DeepClone() : new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = "OK" };
                        r.Remove("is_error");
                        return (JsonNode)r;
                    }).ToList();
                // Haiku abandonne : Sonnet reprend la main une fois, avec tout l'historique
                if (Mode == Mode.eclair && !Escalated && Intent.IsFailure(fm) && !Stop)
                {
                    Escalated = true; prevId = null; finalMessage = null;
                    Log.I($"→ Sonnet 5.5 (échec annoncé : {string.Concat(fm.Take(90))})");
                    var c = new List<JsonNode?>(carry) { J.Text($"Tu as abandonné (« {fm} »). Réessaie autrement en regardant bien l'écran actuel.") };
                    if (Shot() is { } sh) { c.Add(sh.img); seenAt = sh.seen; }
                    pending = new List<JsonNode> { User(c) };
                    continue;
                }
                Log.I($"tâche finie — {Metrics.Summary}{(Escalated ? " · Sonnet" : "")}");
                convo = (history, prevId, carry); convoAt = Clock.Now; convoSmart = Escalated;
                return fm;
            }
            if (order.Count == 0)
                Log.I($"sans action : stop_reason={asm.StopReason ?? "nil"} blocs={string.Concat(J.Dump(asm.CleanBlocks()).Take(400))} stop={Stop}");
            if (order.Count == 0 && turn == 0 && !nudged)
            {
                // a répondu sans rien faire : on lui rappelle d'agir (une fois)
                nudged = true;
                pending = new List<JsonNode> { User(new JsonNode?[] { J.Text(Mode.EclairLike()
                    ? "Réponds uniquement par des commandes (une par ligne), puis done."
                    : "Tu n'as encore rien fait à l'écran. Fais la demande avec tes outils, puis `done`.") }) };
                continue;
            }
            if (order.Count == 0)
            {
                convo = (history, prevId, new List<JsonNode>()); convoAt = Clock.Now; convoSmart = Escalated;
                var text = string.Join(" ", asm.Blocks.Where(b => J.Str(b, "type") == "text").Select(b => J.Str(b, "text") ?? "")).Trim();
                Log.I($"tâche finie — {Metrics.Summary}");
                return text.Length == 0 ? "C'est fait." : text;
            }
            // capture fraîche jointe au dernier résultat : un aller-retour de moins par étape
            List<JsonNode> res;
            if (Mode.EclairLike())
            {
                // retour compact : seulement les sorties et les erreurs, puis l'image
                var lines = new List<string>();
                foreach (var id in order)
                {
                    if (!results.TryGetValue(id, out var r)) continue;
                    bool err = J.Bool(r, "is_error");
                    string txt = J.AsString(r["content"])
                        ?? string.Join("\n", (r["content"] as JsonArray ?? new JsonArray()).Select(x => J.Str(x, "text")).Where(x => x != null && x != "OK"));
                    if (err) { lines.Add($"ERREUR ligne {id.Replace("eclair_", "")} : {txt}"); break; }
                    if (txt.Length > 0) lines.Add(txt);
                }
                if (reader.Unknown.Count > 0) lines.Add("Lignes ignorées (pas des commandes) : " + string.Join(" | ", reader.Unknown.Take(3)));
                var summary = lines.Count == 0 ? "OK." : string.Join("\n", lines);
                // chaque « act » doit recevoir son résultat ; le résumé et l'image vont sur le dernier
                res = actIds.Select((id, i) => (JsonNode)new JsonObject
                {
                    ["type"] = "tool_result", ["tool_use_id"] = id,
                    ["content"] = new JsonArray(J.Text(i == actIds.Count - 1 ? summary : "OK")),
                }).ToList();
                if (res.Count == 0) res.Add(J.Text(summary));
            }
            else
            {
                res = order.Select(id => (JsonNode)(results.TryGetValue(id, out var r) ? (JsonObject)r.DeepClone()
                    : new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["is_error"] = true, ["content"] = "Non exécuté." })).ToList();
            }
            if (Mode.EclairLike() && actIds.Count == 0)
            {
                cap.WaitSettled(lastActionAt);
                if (Shot() is { } sh) { seenAt = sh.seen; res.Add(sh.img); }
            }
            else if (res.Count > 0 && res[^1] is JsonObject lastRes)
            {
                // toujours une capture plein écran fraîche (même après un zoom ou une erreur) : c'est elle qui sert à viser
                cap.WaitSettled(lastActionAt);
                if (Shot() is { } sh)
                {
                    var img = sh.img;
                    seenAt = sh.seen;
                    if (J.Bool(lastRes, "is_error"))
                    {
                        // l'API n'accepte que du texte dans un résultat en erreur : l'image va à côté
                        res.Add(J.Text("Écran actuel :")); res.Add(img);
                    }
                    else
                    {
                        var content = lastRes["content"] as JsonArray ?? new JsonArray();
                        if (lastRes["content"] is not JsonArray) lastRes["content"] = content;
                        if (content.Any(x => J.Str(x, "type") == "image")) content.Add(J.Text("Capture plein écran actuelle (vise avec ces coordonnées) :"));
                        content.Add(img);
                    }
                }
            }
            // réorientation en cours de route : attend la fin de la phrase, puis l'ajoute au tour suivant
            var t0 = Clock.Now;
            while (Hold && !Stop && Clock.Now - t0 < 8) await Task.Delay(50);
            Hold = false;
            var steer = TakeSteering();
            // une vraie erreur d'action, ou l'utilisateur qui corrige : on passe sur Sonnet pour la suite
            if (Mode == Mode.eclair && !Escalated)
            {
                bool realError = order.Any(id =>
                {
                    if (!results.TryGetValue(id, out var r) || !J.Bool(r, "is_error")) return false;
                    var c = J.AsString(r["content"]) ?? J.Str((r["content"] as JsonArray)?.FirstOrDefault(), "text") ?? "";
                    return Guards.IsRealError(c);
                });
                bool corrected = steer.Any(Intent.IsCorrection);
                if (realError || corrected)
                {
                    Escalated = true; prevId = null;
                    Log.I($"→ Sonnet 5.5 ({(corrected ? "correction de l'utilisateur" : "erreur d'action")})");
                }
            }
            if (steer.Count > 0)
            {
                Log.I("réorientation : " + string.Join(" / ", steer));
                res.Add(J.Text("Nouvelle consigne de l'utilisateur (prioritaire) : " + string.Join(" / ", steer)));
            }
            pending = new List<JsonNode> { User(res) };
        }
        return "Step limit reached.";
    }

    async Task<JsonObject> Execute(JsonObject b, double perceivedAt, bool skip)
    {
        var id = J.Str(b, "id") ?? "";
        var name = J.Str(b, "name") ?? "";
        var a = J.Obj(b, "input") ?? new JsonObject();
        // ancien format « computer » {action: …} : on le traduit vers l'action du toolset
        if (name == "computer")
        {
            Log.I("outil « computer » : " + J.Dump(b));
            if (J.Str(a, "action") is string act) name = act == "screenshot" ? "wait" : act;
        }
        var @base = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id };
        if (b["toolset_name"] is JsonNode ts) @base["toolset_name"] = ts.DeepClone();
        if (skip)
        {
            @base["is_error"] = true;
            @base["content"] = "Not executed: an earlier computer action in this turn failed.";
            return @base;
        }
        // l'utilisateur vient de toucher à la souris ou au clavier : pause, puis reprise après 1 s de calme.
        // Les actions restantes de ce lot sont annulées : l'écran a pu changer (comme Skydive).
        if (name != "done" && Clock.Now - lastUserInput < 1.0)
        {
            Paused = true; OnPause(true);
            var t0 = Clock.Now;
            while (Clock.Now - lastUserInput < 1.0 && !Stop && Clock.Now - t0 < 300) await Task.Delay(50);
            Paused = false; OnPause(false);
            batchInterrupted = true;
        }
        // Comme SessionSteering de Skydive : dès que tu dis quelque chose de nouveau, les commandes restantes
        // du lot (et un éventuel done) sont annulées et ta consigne part tout de suite au modèle.
        if (SteerPending)
        {
            @base["is_error"] = true;
            @base["content"] = "Interrompu : l'utilisateur vient de parler (nouvelle consigne ci-dessous). Les commandes précédentes ont pu prendre effet : regarde l'écran actuel, ne répète rien à l'aveugle.";
            return @base;
        }
        if (batchInterrupted && name != "done")
        {
            @base["is_error"] = true;
            @base["content"] = "Pause : l'utilisateur a brièvement touché la souris ou le clavier ; il ne touche plus à rien et la tâche CONTINUE (ce n'est pas un arrêt : pour arrêter, il appuie sur Échap). Regarde l'écran actuel, compte ce qui est déjà fait, et reprends la suite sans refaire ce qui a pris effet.";
            return @base;
        }
        if (name == "invalid_line")
        {
            @base["is_error"] = true;
            @base["content"] = $"Commande illisible : « {string.Concat((J.Str(a, "line") ?? "").Take(80))} ». Rien après n'a été exécuté. Utilise la syntaxe exacte (click X,Y ou press NOM).";
            return LogResult(name, @base);
        }
        if (J.Bool(b, "_invalid"))
        {
            @base["is_error"] = true; @base["content"] = "INVALID_JSON: arguments illisibles, recommence."; return @base;
        }
        // « montre-moi », « sans cliquer » : on montre, on ne touche à rien (Skydive annote sans agir)
        if (Guards.ShowOnly(currentTask) && Guards.Acting.Contains(name))
        {
            @base["is_error"] = true;
            @base["content"] = "Pas encore fini : l'utilisateur veut seulement que tu MONTRES (sans cliquer ni modifier). Cette action n'a pas été faite. Fais défiler si besoin (haut ou bas), puis annote (circle/arrow/label) et done.";
            return LogResult(name, @base);
        }
        // comme Skydive : pause avant d'envoyer, supprimer, publier, acheter (vérifié dans le code, pas seulement demandé)
        if (!confirmedThisRun && await Sensitive(name, a) is string what)
        {
            @base["is_error"] = true;
            @base["content"] = $"Pas encore fini : « {what} » est une action sensible, elle n'a PAS été faite. Demande d'abord la validation : ask RÉSUMÉ (ce qui va être envoyé/supprimé/acheté), puis refais l'action si la réponse est confirmed.";
            Log.I("action sensible retenue : " + what);
            return LogResult(name, @base);
        }
        OnStatus(Label(name, a));
        Metrics.Actions++;
        Metrics.FirstActionAt ??= Clock.Now;
        try
        {
            var coord = J.Doubles(a["coordinate"]);
            Point? pt = coord.Length >= 2 ? cap.ToPoints(coord) : null;
            var output = new JsonArray(J.Text("OK"));
            JsonArray Out(string s) => new(J.Text(s));
            switch (name)
            {
                case "screenshot":
                {
                    cap.WaitSettled(lastActionAt);
                    if (Shot() is not { } sh) throw new CError("pas d'image");
                    output = new JsonArray(sh.img);
                    break;
                }
                case "zoom":
                {
                    var r = J.Doubles(a["region"]);
                    if (r.Length != 4) throw new CError("region invalide");
                    output = new JsonArray(Image(await Task.Run(() => cap.Zoom(r))));
                    break;
                }
                case "left_click": case "right_click": case "double_click": case "triple_click":
                {
                    int n = name == "double_click" ? 2 : name == "triple_click" ? 3 : 1;
                    var t = await Task.Run(() => Control.Click(pt, name == "right_click", n, J.Str(a, "text")));
                    Metrics.PerceptionToClickMs.Add((t - perceivedAt) * 1000);
                    break;
                }
                case "left_click_drag":
                {
                    var s = J.Doubles(a["start_coordinate"]);
                    if (s.Length != 2 || coord.Length != 2) throw new CError("coordonnées manquantes");
                    var from = cap.ToPoints(s); var to = cap.ToPoints(coord);
                    await Task.Run(() => Control.Drag(from, to, J.Str(a, "text")));
                    break;
                }
                case "mouse_move":
                    if (pt is not Point mp) throw new CError("coordinate manquant");
                    Control.Move(mp);
                    break;
                case "scroll":
                    await Task.Run(() => Control.Scroll(J.Str(a, "scroll_direction") ?? "down", J.Int(a, "scroll_amount") ?? 3, pt, J.Str(a, "text")));
                    break;
                case "type":
                    // comme le SecureInputFocus de Skydive : jamais de frappe dans un champ mot de passe
                    if (Clock.Now - lastActionAt < 0.2) await Task.Delay(150);   // le focus suit le clic
                    if (await Task.Run(Uia.SecureFocus))
                        throw new CError("Champ mot de passe (saisie sécurisée) : Claudio n'y tape jamais rien. Arrête-toi et dis à l'utilisateur de le remplir lui-même.");
                    await Task.Run(() => Control.Type(J.Str(a, "text") ?? ""));
                    break;
                case "key":
                {
                    var combo = J.Str(a, "text") ?? "";
                    await Task.Run(() => Control.Press(combo, J.Int(a, "repeat") ?? 1));
                    if (Guards.IsClose(combo)) closedAt = Clock.Now;
                    break;
                }
                case "wait":
                {
                    // attente intelligente : on rend la main dès que l'écran ne bouge plus (250 ms sans nouvelle image),
                    // la durée demandée n'est qu'un maximum ; « attends 3 secondes » = durée exacte.
                    // Sans flux de capture (pas d'heure de dernière image), on attend la durée demandée.
                    double dd = Math.Min(J.Num(a, "duration") ?? 1, 10);
                    var t0 = Clock.Now;
                    bool literal = Guards.LiteralWait(currentTask) || !cap.Streaming;
                    while (Clock.Now - t0 < dd)
                    {
                        var now = Clock.Now;
                        if (!literal && Guards.WaitSettled(now - t0, now - cap.LatestTime)) break;
                        await Task.Delay(20);
                    }
                    break;
                }
                case "open":
                {
                    var target = J.Str(a, "target") ?? "";
                    var before = Native.GetForegroundWindow();
                    // même site que l'onglet affiché : on y navigue (pas de nouvel onglet à chaque fois)
                    if ((target.Contains("://") || target.StartsWith("www.")) && Apps.FrontBrowser() is string fb
                        && Guards.Host(target) is string h2 && await Task.Run(Uia.CurrentUrl) is string cur && Guards.Host(cur) == h2)
                    {
                        var url = target.Contains("://") ? target : "https://" + target;
                        await Task.Run(() =>
                        {
                            Control.Press("ctrl+l"); Thread.Sleep(60);
                            Control.Type(url); Thread.Sleep(30);
                            Control.Press("enter");
                        });
                        await Task.Delay(350);
                        output = Out($"OK, ouvert dans {Apps.BrowserTitle(fb)}.");
                        break;
                    }
                    var (appName, isUrl) = await Task.Run(() => Apps.Open(target));
                    var t0 = Clock.Now;
                    if (!isUrl)
                    {
                        // attend que la nouvelle fenêtre passe au premier plan (2 s max)
                        while (Clock.Now - t0 < 2 && Native.GetForegroundWindow() == before) await Task.Delay(20);
                        await Task.Delay(120);
                        output = Out($"OK, {Apps.FrontName()} est au premier plan.");
                    }
                    else
                    {
                        await Task.Delay(350);
                        output = Out($"OK, ouvert dans {appName}.");
                    }
                    break;
                }
                case "menu":
                {
                    var path = J.Strings(a["path"]);
                    output = Out(await Task.Run(() => Uia.Menu(path)));
                    break;
                }
                case "press":
                {
                    var label = J.Str(a, "label") ?? ""; var role = J.Str(a, "role");
                    output = Out(await Task.Run(() => Uia.Press(label, role)));
                    break;
                }
                case "tab_sound":
                {
                    bool mute = J.Bool(a, "mute", true);
                    output = Out(await Task.Run(() => Uia.TabSound(mute)));
                    break;
                }
                case "screen":
                {
                    var screens = Capture.ActiveDisplays();
                    int n = J.Int(a, "index") ?? 1;
                    if (n < 1 || n > screens.Count) throw new CError($"écran {n} inexistant (il y en a {screens.Count})");
                    cap.Select(screens[n - 1].DeviceName);
                    output = Out($"Écran {n} affiché (image {cap.ImgW}x{cap.ImgH}).");
                    break;
                }
                case "read_ui":
                    output = Out(await Task.Run(() => Uia.Dump()));
                    break;
                case "clipboard":
                    if (J.Str(a, "action") == "write") Clipboard.Write(J.Str(a, "text") ?? "");
                    else { var c = Clipboard.Read(); output = Out(c.Length == 0 ? "(vide)" : c[..Math.Min(20000, c.Length)]); }
                    break;
                case "remember":
                    Memory.Add(J.Str(a, "fact") ?? "");
                    break;
                case "done":
                    // comme Skydive : on ne répond pas avant d'avoir lu le résultat (le modèle n'a pas encore vu
                    // l'écran produit par les actions de ce lot)
                    if (closedAt > modelSawAt)
                    {
                        // « Quitter le site ? », « Enregistrer les modifications ? » : il faut regarder avant d'annoncer
                        closedAt = 0;
                        throw new CError("Pas encore fini : après une fermeture, une fenêtre de confirmation peut s'ouvrir (« Leave site? », « Enregistrer ? »). Regarde l'écran actuel ci-joint : si c'est fermé, done ; sinon réponds à la confirmation (page sans travail en cours : Quitter ; document ou texte non enregistré : ask).");
                    }
                    if (!infoGuardUsed && lastActionAt > modelSawAt && !Guards.SelfChecked.Contains(lastActionName) && Guards.WantsInfo(currentTask))
                    {
                        infoGuardUsed = true;
                        throw new CError("Pas encore fini : la demande attend une information et tu n'as pas encore vu le résultat de tes actions. Regarde l'écran actuel (ci-joint), lis/fais défiler/ouvre un résultat si besoin, puis réponds dans done avec la réponse elle-même (pas « recherche lancée »).");
                    }
                    finalMessage = J.Str(a, "message") ?? "C'est fait.";
                    break;
                case "annotate":
                    Annotate(a);
                    break;
                case "ask_user_confirmation":
                {
                    bool yes = await Confirm(J.Str(a, "summary") ?? "Action sensible");
                    lastUserInput = -10;   // cliquer « Valider » n'est pas une reprise en main
                    if (yes) confirmedThisRun = true;
                    output = Out(yes ? "confirmed" : "cancelled");
                    break;
                }
                default:
                    throw new CError("outil non géré : " + name);
            }
            lastActionAt = Clock.Now;
            if (name != "done") lastActionName = name;
            @base["content"] = output;
        }
        catch (Exception e)
        {
            @base["is_error"] = true;
            @base["content"] = "Erreur : " + (e is CError ? e.Message : e.GetType().Name + " " + e.Message);
        }
        return LogResult(name, @base);
    }

    /// Résultats courts dans le journal (pour comprendre une décision du modèle) : « ↳ nom : texte ».
    static JsonObject LogResult(string name, JsonObject r)
    {
        if (Guards.LoggedTools.Contains(name) || J.Bool(r, "is_error"))
        {
            var txt = J.AsString(r["content"]) ?? string.Join("", (r["content"] as JsonArray ?? new JsonArray()).Select(x => J.Str(x, "text") ?? ""));
            if (txt.Length > 0) Log.I($"  ↳ {name} : {string.Concat(txt.Take(220))}");
        }
        return r;
    }

    public static string Label(string name, JsonObject a) => name switch
    {
        "type" => $"types “{string.Concat((J.Str(a, "text") ?? "").Take(28))}”",
        "key" => "key " + (J.Str(a, "text") ?? ""),
        "open" => "opens " + (J.Str(a, "target") ?? ""),
        "read_ui" => "reads the screen",
        "menu" => "menu " + string.Join(" › ", J.Strings(a["path"])),
        "press" => $"presses “{J.Str(a, "label") ?? ""}”",
        "clipboard" => "clipboard",
        "remember" => "remembers",
        "done" => "done",
        "annotate" => "shows",
        "ask_user_confirmation" => "waiting for your confirmation",
        "tab_sound" => J.Bool(a, "mute", true) ? "mutes the tab" : "unmutes the tab",
        _ => name.Replace("_", " "),
    };
}
