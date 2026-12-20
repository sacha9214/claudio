using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace Claudio;

/// Modes (comme Normal / Fastest de Skydive, plus un mode « Malin »). Mêmes noms que la version Mac.
public enum Mode { normal, rapide, eclair, eclairPlus, malin }

public static class ModeExt
{
    public static readonly Mode[] All = Enum.GetValues<Mode>();

    public static string Title(this Mode m) => m switch
    {
        Mode.eclairPlus => "Éclair+ — Sonnet 5.5, commandes texte (le plus proche de Skydive)",
        Mode.eclair => "Éclair auto — Haiku 5.5, passe sur Sonnet 5.5 si ça coince (recommandé)",
        Mode.normal => "Normal — Haiku 5.5",
        Mode.rapide => "Rapide — Haiku 5.5 sans réflexion",
        _ => "Malin — Sonnet 5.5",
    };

    public static bool Sonnet(this Mode m) => m is Mode.malin or Mode.eclairPlus;
    public static string Model(this Mode m) => m.Sonnet() ? "claude-sonnet-5-5" : "claude-haiku-5-5";
    public static bool Fast(this Mode m) => m is Mode.rapide or Mode.eclair or Mode.eclairPlus;
    public static bool EclairLike(this Mode m) => m is Mode.eclair or Mode.eclairPlus;

    public static int MaxEdge(this Mode m)
    {
        if (m == Mode.eclairPlus && Settings.GetDouble("edgePlus") is double e) return (int)e;
        return m.Fast() ? 800 : 1280;
    }

    /// Sonnet 5.5 : « disabled » est refusé ; « between_tools » coupe la réflexion entre deux appels d'outils.
    public static JsonObject Thinking(this Mode m) =>
        new() { ["type"] = m.Fast() ? (m.Sonnet() ? "between_tools" : "disabled") : "adaptive" };

    public static Mode Parse(string? s) => All.FirstOrDefault(x => x.ToString() == s, Mode.eclairPlus);
}
