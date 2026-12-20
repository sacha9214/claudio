using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Claudio;

public enum ThreadKind { None, Create, Continue }

public readonly record struct ThreadMode(ThreadKind Kind, string? PrevId = null)
{
    public static readonly ThreadMode None = new(ThreadKind.None);
    public static readonly ThreadMode Create = new(ThreadKind.Create);
    public static ThreadMode Cont(string id) => new(ThreadKind.Continue, id);
    public bool Threaded => Kind != ThreadKind.None;
}

/// Corps et en-têtes des requêtes Messages (identiques à la version Mac).
public static class Request
{
    public const string Url = "https://api.anthropic.com/v1/messages";
    public const string Version = "2026-10-21";

    public static bool UseFallbacks => Settings.GetBool("fallbacks") ?? true;

    /// Avec un thread « continue », on n'envoie que les nouveaux messages,
    /// sans system ni tools (ils sont gardés par l'API) : la requête reste minuscule.
    public static JsonObject Body(IEnumerable<JsonNode?> messages, int maxTokens, bool stream, ThreadMode thread,
                                  Mode mode, bool escalated, int imgW, int imgH, string hotkeys, bool fallbacks)
    {
        bool smart = mode.Sonnet() || escalated;
        string model = smart ? "claude-sonnet-5-5" : mode.Model();
        JsonObject thinking = (smart && mode.Fast()) ? new JsonObject { ["type"] = "between_tools" } : mode.Thinking();
        var b = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["messages"] = J.CloneAll(messages),
            ["thinking"] = thinking,
            ["output_config"] = new JsonObject { ["effort"] = "low" },
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
        };
        if (thread.Kind == ThreadKind.Continue)
        {
            b["thread"] = new JsonObject { ["type"] = "continue", ["previous_message_id"] = thread.PrevId };
        }
        else
        {
            string sys;
            JsonArray tools;
            if (mode.EclairLike())
            {
                sys = Eclair.FullPrompt.Replace("{W}", imgW.ToString()).Replace("{H}", imgH.ToString()) + "\n" + hotkeys;
                tools = new JsonArray(Eclair.Tool());
            }
            else
            {
                sys = Prompts.System.Replace("{W}", imgW.ToString()).Replace("{H}", imgH.ToString()) + "\n\n" + hotkeys;
                tools = mode == Mode.rapide ? Prompts.RapideTools() : Prompts.Tools();
            }
            b["system"] = new JsonArray(new JsonObject
            {
                ["type"] = "text", ["text"] = sys, ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            });
            b["tools"] = tools;
            if (thread.Kind == ThreadKind.Create) b["thread"] = new JsonObject { ["type"] = "create" };
        }
        if (stream) b["stream"] = true;
        if (smart && fallbacks) b["fallbacks"] = "default";
        // Rapide : pas de réflexion, donc on force une action à chaque tour (fin via l'outil `done`).
        // Sonnet 5.5 refuse le choix forcé : la consigne suffit (et on relance une fois s'il n'agit pas).
        if (mode.Fast() && !smart) b["tool_choice"] = new JsonObject { ["type"] = "any" };
        return b;
    }

    public static string? Betas(bool threaded, bool smart, bool fallbacks)
    {
        var betas = new List<string>();
        if (threaded) betas.Add("message-threads-2026-08-12");
        if (smart && fallbacks) betas.Add("server-side-fallback-2026-07-01");
        return betas.Count == 0 ? null : string.Join(",", betas);
    }
}
