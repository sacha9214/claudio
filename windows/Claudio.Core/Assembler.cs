using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;

namespace Claudio;

public static class Clock
{
    static readonly Stopwatch sw = Stopwatch.StartNew();
    /// Secondes monotones (équivalent de CFAbsoluteTimeGetCurrent pour mesurer).
    public static double Now => sw.Elapsed.TotalSeconds;
}

/// Reconstruit les blocs de la réponse au fil du streaming, et signale chaque
/// tool_use dès qu'il est complet (pour l'exécuter sans attendre la fin du message).
public sealed class Assembler
{
    public readonly List<JsonObject> Blocks = new();
    readonly Dictionary<int, string> partial = new();
    public string? StopReason;
    public JsonObject Usage = new();
    public double? FirstEventAt;
    public string? MessageId;
    public bool Complete;
    public Action<JsonObject>? OnToolUse;
    public Action<string>? OnText;
    public Action<string>? OnPartialInput;

    public void Feed(JsonNode ev)
    {
        FirstEventAt ??= Clock.Now;
        switch (J.Str(ev, "type"))
        {
            case "message_start":
                Usage = (J.Obj(J.Obj(ev, "message"), "usage")?.DeepClone() as JsonObject) ?? new JsonObject();
                MessageId = J.Str(J.Obj(ev, "message"), "id");
                break;
            case "message_stop":
                Complete = true;
                break;
            case "content_block_start":
            {
                if (J.Int(ev, "index") is not int i || J.Obj(ev, "content_block") is not JsonObject cb) return;
                var b = (JsonObject)cb.DeepClone();
                if (J.Str(b, "type") == "tool_use") partial[i] = "";
                while (Blocks.Count <= i) Blocks.Add(new JsonObject());
                Blocks[i] = b;
                break;
            }
            case "content_block_delta":
            {
                if (J.Int(ev, "index") is not int i || i >= Blocks.Count || J.Obj(ev, "delta") is not JsonObject d) return;
                var b = Blocks[i];
                switch (J.Str(d, "type"))
                {
                    case "text_delta":
                        b["text"] = (J.Str(b, "text") ?? "") + (J.Str(d, "text") ?? "");
                        OnText?.Invoke(J.Str(b, "text") ?? "");
                        break;
                    case "thinking_delta":
                        b["thinking"] = (J.Str(b, "thinking") ?? "") + (J.Str(d, "thinking") ?? "");
                        break;
                    case "signature_delta":
                        b["signature"] = (J.Str(b, "signature") ?? "") + (J.Str(d, "signature") ?? "");
                        break;
                    case "input_json_delta":
                        partial[i] = (partial.TryGetValue(i, out var p) ? p : "") + (J.Str(d, "partial_json") ?? "");
                        OnPartialInput?.Invoke(partial[i]);
                        break;
                }
                break;
            }
            case "content_block_stop":
            {
                if (J.Int(ev, "index") is not int i || i >= Blocks.Count) return;
                var b = Blocks[i];
                if (J.Str(b, "type") == "tool_use")
                {
                    var raw = partial.TryGetValue(i, out var p) ? p : "";
                    if (raw.Length == 0) b["input"] = new JsonObject();
                    else if (J.Parse(raw) is JsonObject obj) b["input"] = obj;
                    else { b["input"] = new JsonObject(); b["_invalid"] = true; }
                    OnToolUse?.Invoke(b);
                }
                break;
            }
            case "message_delta":
                if (J.Str(J.Obj(ev, "delta"), "stop_reason") is string s) StopReason = s;
                if (J.Obj(ev, "usage") is JsonObject u)
                    foreach (var kv in u) Usage[kv.Key] = kv.Value?.DeepClone();
                break;
            case "error":
                throw new CError("API : " + (J.Str(J.Obj(ev, "error"), "message") ?? "erreur"));
        }
    }

    /// Blocs à renvoyer tels quels dans l'historique (sans nos clés internes).
    public JsonArray CleanBlocks()
    {
        var a = new JsonArray();
        foreach (var b in Blocks.Where(b => b.Count > 0))
        {
            var c = new JsonObject();
            foreach (var kv in b) if (!kv.Key.StartsWith("_")) c[kv.Key] = kv.Value?.DeepClone();
            a.Add(c);
        }
        return a;
    }
}

/// Mesures (mêmes noms que les métriques internes de Skydive).
public sealed class Metrics
{
    public double SubmitAt; public double? SpeechStartAt;
    public readonly List<double> FirstTokenMs = new();        // time_to_first_token_ms
    public double? FirstActionAt;                              // submit_to_first_action_ms
    public readonly List<double> PerceptionToClickMs = new();  // image vue -> clic envoyé
    public readonly List<double> CaptureMs = new();            // capture_to_ready_ms
    public int Turns, Actions, InputTokens, OutputTokens, CacheRead;

    public static double Median(List<double> a) { if (a.Count == 0) return 0; var s = a.OrderBy(x => x).ToList(); return s[s.Count / 2]; }

    public string Summary
    {
        get
        {
            var s = $"tours={Turns} actions={Actions}";
            if (FirstActionAt is double f) s += $" submit→1re action={(f - SubmitAt) * 1000:0} ms";
            if (SpeechStartAt is double sp && FirstActionAt is double f2) s += $" parole→1re action={(f2 - sp) * 1000:0} ms";
            s += $" TTFT méd={Median(FirstTokenMs):0} ms perception→clic méd={Median(PerceptionToClickMs):0} ms capture méd={Median(CaptureMs):0} ms";
            s += $" tokens in={InputTokens} (cache {CacheRead}) out={OutputTokens}";
            return s;
        }
    }
}
