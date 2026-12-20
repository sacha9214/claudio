using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Claudio;

/// Erreur lisible renvoyée au modèle (équivalent de CError en Swift).
public sealed class CError : Exception { public CError(string m) : base(m) { } public override string ToString() => Message; }

/// Petits outils pour manipuler du JSON dynamique (l'équivalent des [String: Any] de la version Mac).
/// Attention : un JsonNode n'a qu'un parent ; on clone (DeepClone) avant de le placer ailleurs.
public static class J
{
    public static readonly JsonSerializerOptions Opts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Dump(JsonNode? n) => n?.ToJsonString(Opts) ?? "null";

    public static JsonNode? Parse(string s)
    {
        try { return JsonNode.Parse(s); } catch { return null; }
    }

    public static JsonObject? Obj(JsonNode? n, string key) => n is JsonObject o ? o[key] as JsonObject : null;
    public static JsonArray? Arr(JsonNode? n, string key) => n is JsonObject o ? o[key] as JsonArray : null;

    public static string? Str(JsonNode? n, string key) => n is JsonObject o ? AsString(o[key]) : null;

    public static string? AsString(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<float>(out var f)) return f;
        if (v.TryGetValue<decimal>(out var m)) return (double)m;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
        return null;
    }

    public static double? Num(JsonNode? n, string key) => n is JsonObject o ? Num(o[key]) : null;
    public static int? Int(JsonNode? n, string key) => Num(n, key) is double d ? (int)Math.Round(d) : null;

    public static bool Bool(JsonNode? n, string key) =>
        n is JsonObject o && o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// Booléen avec valeur par défaut quand la clé manque ou n'est pas un booléen.
    public static bool Bool(JsonNode? n, string key, bool def) =>
        n is JsonObject o && o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;

    /// Tableau de nombres (coordonnées) ; vide si absent.
    public static double[] Doubles(JsonNode? n)
    {
        if (n is not JsonArray a) return Array.Empty<double>();
        var r = new List<double>();
        foreach (var x in a) if (Num(x) is double d) r.Add(d);
        return r.ToArray();
    }

    public static List<string> Strings(JsonNode? n)
    {
        var r = new List<string>();
        if (n is JsonArray a) foreach (var x in a) if (AsString(x) is string s) r.Add(s);
        return r;
    }

    public static JsonArray NumArr(params double[] xs)
    {
        var a = new JsonArray();
        foreach (var x in xs) a.Add(x);
        return a;
    }

    public static JsonArray StrArr(IEnumerable<string> xs)
    {
        var a = new JsonArray();
        foreach (var x in xs) a.Add(x);
        return a;
    }

    /// Clone de chaque élément (pour les mettre dans un nouveau tableau).
    public static JsonArray CloneAll(IEnumerable<JsonNode?> xs)
    {
        var a = new JsonArray();
        foreach (var x in xs) a.Add(x?.DeepClone());
        return a;
    }

    public static JsonObject Text(string t) => new() { ["type"] = "text", ["text"] = t };
}
