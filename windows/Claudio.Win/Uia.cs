using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;
using FlaUI.UIA3;

namespace Claudio;

/// Lecture et actions sur l'interface via UI Automation (l'équivalent Windows de l'Accessibilité macOS).
static class Uia
{
    static UIA3Automation? automation;
    static readonly object gate = new();

    static UIA3Automation A
    {
        get
        {
            lock (gate)
            {
                if (automation == null)
                {
                    automation = new UIA3Automation();
                    // comme AXUIElementSetMessagingTimeout : une app qui ne répond pas ne bloque pas Claudio
                    try { automation.ConnectionTimeout = TimeSpan.FromMilliseconds(500); automation.TransactionTimeout = TimeSpan.FromMilliseconds(1500); } catch { }
                }
                return automation;
            }
        }
    }

    public static readonly Dictionary<ControlType, string> Roles = new()
    {
        [ControlType.Button] = "bouton", [ControlType.SplitButton] = "bouton", [ControlType.Edit] = "champ", [ControlType.Document] = "zone de texte",
        [ControlType.CheckBox] = "case", [ControlType.RadioButton] = "option", [ControlType.ComboBox] = "liste", [ControlType.Hyperlink] = "lien",
        [ControlType.MenuItem] = "élément de menu", [ControlType.Slider] = "curseur", [ControlType.TabItem] = "onglet",
        [ControlType.ListItem] = "élément de liste", [ControlType.DataItem] = "cellule", [ControlType.TreeItem] = "élément d'arbre",
        [ControlType.Text] = "texte", [ControlType.Header] = "titre", [ControlType.HeaderItem] = "titre", [ControlType.Image] = "image",
        [ControlType.Spinner] = "compteur", [ControlType.ScrollBar] = "barre de défilement",
    };

    static readonly ControlType[] Fields = { ControlType.Edit, ControlType.Document, ControlType.CheckBox, ControlType.ComboBox };

    // MARK: lecture sûre des propriétés (une app peut refuser ou expirer)
    static string Name(AutomationElement e) { try { return e.Properties.Name.ValueOrDefault ?? ""; } catch { return ""; } }
    static ControlType Type(AutomationElement e) { try { return e.Properties.ControlType.ValueOrDefault; } catch { return ControlType.Unknown; } }
    static Rectangle Rect(AutomationElement e) { try { return e.Properties.BoundingRectangle.ValueOrDefault; } catch { return Rectangle.Empty; } }
    static bool Enabled(AutomationElement e) { try { return e.Properties.IsEnabled.ValueOrDefault; } catch { return true; } }
    static bool Offscreen(AutomationElement e) { try { return e.Properties.IsOffscreen.ValueOrDefault; } catch { return false; } }
    static string? Value(AutomationElement e)
    {
        try { var v = e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault; return string.IsNullOrEmpty(v) ? null : v; }
        catch { return null; }
    }
    static AutomationElement[] Kids(AutomationElement e) { try { return e.FindAllChildren(); } catch { return Array.Empty<AutomationElement>(); } }

    static string Clip(string s, int n)
    {
        var t = s.Replace("\r", " ").Replace("\n", " ");
        return t.Length > n ? t[..n] + "…" : t;
    }

    static string Norm(string s) => Guards.LabelNorm(s);

    static AutomationElement? ForegroundWindow()
    {
        var h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        var root = Native.GetAncestor(h, 2 /* GA_ROOT */);
        try { return A.FromHandle(root == IntPtr.Zero ? h : root); } catch { return null; }
    }

    /// Éléments visibles de la fenêtre active, avec leur centre en px de l'image envoyée au modèle.
    public static string Dump(int maxItems = 160, double budget = 0.6)
    {
        var win = ForegroundWindow();
        if (win == null) return "Aucune fenêtre au premier plan.";
        var cap = Capture.Shared;
        var screen = cap.Bounds;
        var lines = new List<string> { "App : " + Apps.FrontName(), "Fenêtre : " + (Name(win) is { Length: > 0 } wn ? wn : "sans titre") };
        try
        {
            var f = A.FocusedElement();
            if (f != null)
            {
                var ft = Type(f);
                var l = "Focus : " + (Roles.TryGetValue(ft, out var rn) ? rn : ft.ToString());
                if (Value(f) is string v) l += $" valeur « {Clip(v, 300)} »";
                if (SelectionOf(f) is string s) l += $" sélection « {Clip(s, 300)} »";
                lines.Add(l);
            }
        }
        catch { }

        WakeWeb(Native.GetForegroundWindow());
        var start = Clock.Now;
        int count = 0;
        var seen = new HashSet<string>();
        var offscreen = new List<string>();
        Rectangle? webFrame = null;
        void Walk(AutomationElement e, int depth)
        {
            if (count >= maxItems || depth > 30 || Clock.Now - start > budget) return;
            foreach (var k in Kids(e))
            {
                if (count >= maxItems || Clock.Now - start > budget) return;
                var ct = Type(k);
                if (ct == ControlType.Document && webFrame == null && Rect(k) is { Width: > 0 } wf) webFrame = wf;
                // élément de la fenêtre mais hors de la vue (page à faire défiler) : juste son nom et le sens
                if (offscreen.Count < 25 && OffscreenKinds.Contains(ct) && (Offscreen(k) || !screen.IntersectsWith(Rect(k))))
                {
                    var label = Name(k);
                    if (label.Length > 0 && OffscreenLine(ct, label, Rect(k), webFrame ?? screen, screen) is string ol && !offscreen.Contains(ol))
                        offscreen.Add(ol);
                }
                if (Roles.TryGetValue(ct, out var role))
                {
                    var fr = Rect(k);
                    if (fr.Width >= 4 && fr.Height >= 4 && screen.IntersectsWith(fr) && !Offscreen(k))
                    {
                        var label = Name(k);
                        var value = Value(k);
                        if (label.Length == 0 && ct == ControlType.Text) label = value ?? "";
                        if (label.Length > 0 || Fields.Contains(ct))
                        {
                            var (cx, cy) = cap.ToImage(new Point(fr.X + fr.Width / 2, fr.Y + fr.Height / 2));
                            var l = $"[{role}] « {Clip(label, 80)} » @ ({cx},{cy})";
                            if (value != null && value != label) l += $" = « {Clip(value, 200)} »";
                            if (!Enabled(k)) l += " (inactif)";
                            if (seen.Add(l)) { lines.Add(l); count++; }
                        }
                    }
                }
                Walk(k, depth + 1);
            }
        }
        Walk(win, 0);
        if (count >= maxItems) lines.Add($"… (liste coupée à {maxItems} éléments)");
        else if (Clock.Now - start > budget) lines.Add("… (lecture coupée : fenêtre très chargée)");
        if (offscreen.Count > 0) { lines.Add("Hors écran (fais défiler pour y accéder) :"); lines.AddRange(offscreen); }
        return string.Join("\n", lines);
    }

    /// Rôles listés hors écran : bouton, lien, champ, case, option, menu déroulant, curseur, titre.
    static readonly HashSet<ControlType> OffscreenKinds = new()
    {
        ControlType.Button, ControlType.SplitButton, ControlType.Hyperlink, ControlType.Edit, ControlType.CheckBox,
        ControlType.RadioButton, ControlType.ComboBox, ControlType.Slider, ControlType.Header, ControlType.HeaderItem,
    };

    /// « [bouton] « Valider » en dessous de la vue → scroll down » ; null si l'élément n'a pas de position.
    static string? OffscreenLine(ControlType ct, string label, Rectangle fr, Rectangle view, Rectangle screen)
    {
        var role = Roles.TryGetValue(ct, out var r) ? r : ct.ToString();
        return Guards.OffscreenLine(role, Clip(label, 60), fr, view, screen);
    }

    static string? SelectionOf(AutomationElement e)
    {
        try
        {
            var tp = e.Patterns.Text.PatternOrDefault;
            var sel = tp?.GetSelection();
            if (sel == null || sel.Length == 0) return null;
            var t = sel[0].GetText(3000)?.Trim();
            return string.IsNullOrEmpty(t) ? null : t;
        }
        catch { return null; }
    }

    /// Texte sélectionné par l'utilisateur dans l'app active (comme Skydive), sinon null.
    public static string? SelectedText()
    {
        try { var f = A.FocusedElement(); return f == null ? null : SelectionOf(f); }
        catch { return null; }
    }

    static AutomationElement? Match(IEnumerable<AutomationElement> items, string want)
    {
        var w = Norm(want);
        var list = items.Select(i => (i, n: Norm(Name(i)))).Where(x => x.n.Length > 0).ToList();
        return list.FirstOrDefault(x => x.n == w).i
            ?? list.FirstOrDefault(x => x.n.StartsWith(w)).i
            ?? (w.Length >= 3 ? list.FirstOrDefault(x => x.n.Contains(w)).i : null);
    }

    /// Active un élément : Invoke, sinon Toggle, Select, Expand, action par défaut, sinon clic en son centre.
    static string Activate(AutomationElement hit, string what)
    {
        try
        {
            if (hit.Patterns.Invoke.PatternOrDefault is { } inv) { inv.Invoke(); return "OK : " + what; }
            if (hit.Patterns.Toggle.PatternOrDefault is { } tog) { tog.Toggle(); return "OK : " + what + " (coché/décoché)"; }
            if (hit.Patterns.SelectionItem.PatternOrDefault is { } si) { si.Select(); return "OK : " + what + " (sélectionné)"; }
            if (hit.Patterns.ExpandCollapse.PatternOrDefault is { } ec) { ec.Expand(); return "OK : " + what + " (ouvert)"; }
            if (hit.Patterns.LegacyIAccessible.PatternOrDefault is { } la) { la.DoDefaultAction(); return "OK : " + what; }
        }
        catch (Exception e) { Log.W("UIA activer : " + e.Message); }
        var r = Rect(hit);
        if (r.Width <= 0) throw new CError($"impossible d'activer {what}");
        Control.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
        return "OK : " + what + " (cliqué)";
    }

    /// Déclenche un élément de la barre de menus classique par son chemin, ex. ["Fichier", "Enregistrer sous…"].
    public static string Menu(List<string> path)
    {
        if (path.Count == 0) throw new CError("chemin de menu vide");
        var win = ForegroundWindow() ?? throw new CError("aucune fenêtre au premier plan");
        var bars = new List<AutomationElement>();
        try { bars = win.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuBar)).ToList(); } catch { }
        var bar = bars.FirstOrDefault(b => Norm(Name(b)) is not ("system" or "systeme")) ?? null;
        if (bar == null) throw new CError("cette fenêtre n'a pas de barre de menus classique : utilise un raccourci, key alt (ruban) ou press");
        var items = Kids(bar).ToList();
        var trail = new List<string>();
        for (int i = 0; i < path.Count; i++)
        {
            var want = path[i];
            var hit = Match(items, want);
            if (hit == null)
            {
                var avail = string.Join(" | ", items.Select(Name).Where(n => n.Length > 0).Take(40));
                throw new CError($"« {want} » introuvable dans {(trail.Count == 0 ? "la barre de menus" : string.Join(" › ", trail))}. Choix : {avail}");
            }
            var title = Name(hit).Split('\t')[0].Replace("&", "");
            trail.Add(title);
            if (i == path.Count - 1)
            {
                if (!Enabled(hit)) throw new CError(string.Join(" › ", trail) + " est grisé");
                Activate(hit, string.Join(" › ", trail));
                return "OK : " + string.Join(" › ", trail);
            }
            // ouvre le sous-menu, puis attend qu'il apparaisse (enfants de l'élément, ou menu surgissant)
            try
            {
                if (hit.Patterns.ExpandCollapse.PatternOrDefault is { } ec) ec.Expand();
                else if (hit.Patterns.Invoke.PatternOrDefault is { } inv) inv.Invoke();
                else if (hit.Patterns.LegacyIAccessible.PatternOrDefault is { } la) la.DoDefaultAction();
            }
            catch (Exception e) { Log.W("menu : " + e.Message); }
            var t0 = Clock.Now;
            List<AutomationElement> next = new();
            while (Clock.Now - t0 < 1.2)
            {
                next = Kids(hit).Where(k => Type(k) == ControlType.MenuItem).ToList();
                if (next.Count == 0)
                {
                    // menus Win32 : fenêtre surgissante #32768 sous le bureau ; WinUI : menu dans la fenêtre
                    var popups = new List<AutomationElement>();
                    try { popups.AddRange(A.GetDesktop().FindAllChildren(cf => cf.ByControlType(ControlType.Menu))); } catch { }
                    try { popups.AddRange(win.FindAllDescendants(cf => cf.ByControlType(ControlType.Menu))); } catch { }
                    var menu = popups.LastOrDefault(p => Norm(Name(p)) == Norm(title)) ?? popups.LastOrDefault();
                    if (menu != null) next = menu.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem)).ToList();
                }
                if (next.Count > 0) break;
                Thread.Sleep(50);
            }
            if (next.Count == 0) throw new CError($"le sous-menu de {string.Join(" › ", trail)} ne s'est pas ouvert");
            items = next;
        }
        return "OK : " + string.Join(" › ", trail);
    }

    /// Rôles qu'on peut viser par leur nom (comme AXFast.clickable sur Mac).
    static readonly HashSet<ControlType> Clickable = new()
    {
        ControlType.Button, ControlType.SplitButton, ControlType.Hyperlink, ControlType.RadioButton, ControlType.TabItem,
        ControlType.CheckBox, ControlType.MenuItem, ControlType.ListItem, ControlType.DataItem, ControlType.TreeItem,
        ControlType.ComboBox, ControlType.Text, ControlType.Image, ControlType.Edit, ControlType.Group, ControlType.Custom,
        ControlType.HeaderItem,
    };
    static readonly HashSet<ControlType> BigContainers = new() { ControlType.Table, ControlType.List, ControlType.Tree, ControlType.DataGrid };

    static int MatchScore(string candidate, string want) => Guards.MatchScore(candidate, want);

    static CacheRequest PressCache()
    {
        var cr = new CacheRequest { TreeScope = TreeScope.Element };
        var el = A.PropertyLibrary.Element;
        cr.Add(el.Name); cr.Add(el.ControlType); cr.Add(el.BoundingRectangle); cr.Add(el.IsOffscreen); cr.Add(el.HelpText);
        cr.Add(A.PropertyLibrary.Value.Value);
        return cr;
    }

    static string CachedStr(AutomationElement e, PropertyId id)
    {
        try { return e.FrameworkAutomationElement.TryGetPropertyValue(id, out object? v) ? v as string ?? "" : ""; } catch { return ""; }
    }

    /// Appuie sur l'élément visible dont le libellé correspond (bouton, lien, onglet, case…), même dans une page web.
    /// Rapide sur les grosses pages : propriétés lues en un seul aller-retour par lot d'enfants (CacheRequest),
    /// ce qui est hors écran est élagué, et les grands tableaux et listes sont fouillés en dernier.
    public static string Press(string label, string? role = null)
    {
        var hwnd = Native.GetForegroundWindow();
        WakeWeb(hwnd);
        var win = ForegroundWindow() ?? throw new CError("pas de fenêtre active");
        var want = Norm(label);
        var start = Clock.Now;
        var virt = System.Windows.Forms.SystemInformation.VirtualScreen;
        bool RoleOk(ControlType ct) =>
            role == null || (Roles.TryGetValue(ct, out var r) && Norm(r) == Norm(role)) || string.Equals(ct.ToString(), role, StringComparison.OrdinalIgnoreCase);
        AutomationElement? exact = null, loose = null;
        Rectangle exactRect = Rectangle.Empty, looseRect = Rectangle.Empty;
        string hitName = "";
        int visited = 0;
        var cr = PressCache();
        var el = A.PropertyLibrary.Element;
        using (cr.Activate())
        {
            var stack = new Stack<AutomationElement>();
            var later = new Queue<AutomationElement>();
            foreach (var k in Kids(win).Reverse()) stack.Push(k);
            while (exact == null && Clock.Now - start < 1.5)
            {
                AutomationElement e;
                if (stack.Count > 0) e = stack.Pop();
                else if (later.Count > 0) e = later.Dequeue();
                else break;
                visited++;
                ControlType ct; Rectangle fr; bool off;
                try { ct = e.Properties.ControlType.ValueOrDefault; fr = e.Properties.BoundingRectangle.ValueOrDefault; off = e.Properties.IsOffscreen.ValueOrDefault; }
                catch { continue; }
                if (fr.Width > 0 && fr.Height > 0 && !virt.IntersectsWith(fr)) continue;   // hors écran : on élague
                if (!off && Clickable.Contains(ct) && RoleOk(ct))
                {
                    foreach (var cand in new[] { CachedStr(e, el.Name), CachedStr(e, el.HelpText), CachedStr(e, A.PropertyLibrary.Value.Value) })
                    {
                        int sc = MatchScore(cand, want);
                        if (sc == 2) { exact = e; exactRect = fr; hitName = cand; break; }
                        if (sc == 1 && loose == null) { loose = e; looseRect = fr; hitName = cand; }
                    }
                    if (exact != null) break;
                }
                var kids = Kids(e);
                if (BigContainers.Contains(ct) && kids.Length > 8) foreach (var k in kids) later.Enqueue(k);   // contenu du tableau : après le reste
                else for (int i = kids.Length - 1; i >= 0; i--) stack.Push(kids[i]);
            }
        }
        var hit = exact ?? loose;
        var rect = exact != null ? exactRect : looseRect;
        if (hit == null)
            throw new CError($"aucun élément « {label} » visible dans la fenêtre active ({visited} éléments vus). Regarde l'image ou utilise ui.");
        var shown = hitName.Length > 0 ? hitName : label;
        double ms() => (Clock.Now - start) * 1000;
        // appuie sur l'élément, ou sur son parent qui a une action (texte dans un lien…)
        var target = hit;
        for (int i = 0; i < 3 && target != null; i++)
        {
            try
            {
                if (target.Patterns.Invoke.PatternOrDefault is { } inv) { inv.Invoke(); return $"OK : « {shown} » activé ({ms():0} ms)"; }
                if (target.Patterns.SelectionItem.PatternOrDefault is { } si) { si.Select(); return $"OK : « {shown} » sélectionné ({ms():0} ms)"; }
                if (target.Patterns.Toggle.PatternOrDefault is { } tog) { tog.Toggle(); return $"OK : « {shown} » coché/décoché ({ms():0} ms)"; }
                if (target.Patterns.ExpandCollapse.PatternOrDefault is { } ec) { ec.Expand(); return $"OK : « {shown} » ouvert ({ms():0} ms)"; }
            }
            catch (Exception e) { Log.W("UIA press : " + e.Message); }
            try { target = target.Parent; } catch { target = null; }
        }
        // dernier recours : vrai clic au centre de l'élément
        if (rect.Width > 0 && rect.Height > 0)
        {
            Control.Click(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            return $"OK : clic sur « {shown} »";
        }
        throw new CError($"échec de l'appui sur « {label} »");
    }

    // MARK: A6 — libellé sous un point (bouton qui envoie, supprime…)

    static readonly HashSet<ControlType> LabelControls = new()
        { ControlType.Button, ControlType.SplitButton, ControlType.Hyperlink, ControlType.MenuItem, ControlType.DataItem, ControlType.ListItem };

    /// Libellé du bouton / lien sous un point de l'écran (px physiques), via UIA. Vide si ce n'est pas un contrôle.
    public static string LabelAt(Point p)
    {
        try
        {
            var e = A.FromPoint(p);
            for (int i = 0; i < 4 && e != null; i++)
            {
                if (LabelControls.Contains(Type(e)))
                {
                    var n = Name(e);
                    if (n.Length == 0) try { n = e.Properties.HelpText.ValueOrDefault ?? ""; } catch { }
                    return n;
                }
                e = e.Parent;
            }
        }
        catch { }
        return "";
    }

    // MARK: A7 — champ mot de passe

    /// Le focus clavier est-il dans un champ mot de passe ? (IsPassword ; dans une page web, un champ IsPassword
    /// qui a le focus clavier quelque part dans le document)
    public static bool SecureFocus()
    {
        try
        {
            var f = A.FocusedElement();
            if (f == null) return false;
            try { if (f.Properties.IsPassword.ValueOrDefault) return true; } catch { }
            if (Type(f) != ControlType.Document) return false;
            var start = Clock.Now;
            var cond = A.PropertyLibrary.Element.IsPassword.GetCondition(true);
            AutomationElement[] pw;
            try { pw = f.FindAllDescendants(cond); } catch { return false; }
            foreach (var e in pw)
            {
                if (Clock.Now - start > 0.3) break;
                try { if (e.Properties.HasKeyboardFocus.ValueOrDefault) return true; } catch { }
            }
        }
        catch { }
        return false;
    }

    // MARK: A10 — adresse de l'onglet affiché

    /// Adresse de la barre d'adresse du navigateur au premier plan (Chrome, Edge, Firefox…), sans descendre dans la page.
    public static string? CurrentUrl()
    {
        var win = ForegroundWindow();
        if (win == null) return null;
        var start = Clock.Now;
        string? found = null;
        void Walk(AutomationElement e, int d)
        {
            if (found != null || d > 14 || Clock.Now - start > 0.3) return;
            foreach (var k in Kids(e))
            {
                if (found != null) return;
                var ct = Type(k);
                if (ct == ControlType.Document) continue;   // pas besoin de descendre dans la page
                if (ct == ControlType.Edit)
                {
                    var n = Name(k).ToLowerInvariant();
                    if (n.Contains("address") || n.Contains("adresse") || n.Contains("url")) { found = Value(k) ?? ""; return; }
                }
                Walk(k, d + 1);
            }
        }
        Walk(win, 0);
        return string.IsNullOrEmpty(found) ? null : found;
    }

    // MARK: B1 — son de l'onglet actif

    static bool IsUnmute(string l) => Guards.IsUnmuteLabel(l);
    static bool IsMute(string l) => Guards.IsMuteLabel(l);
    static bool? AudioStateFromTabName(string name) => Guards.AudioStateFromTabName(name);

    /// Coupe / remet le son de l'onglet actif : bouton audio de l'onglet (« Mute tab »), sinon Ctrl+M (Edge, Firefox),
    /// toujours avec l'état réel vérifié.
    public static string TabSound(bool mute)
    {
        var exe = Apps.FrontBrowser() ?? throw new CError("le navigateur au premier plan n'est pas Chrome/Edge/Brave/Firefox : utilise le bouton son de la page");
        var win = ForegroundWindow() ?? throw new CError("pas de fenêtre de navigateur active");
        AutomationElement? active = null;
        for (int attempt = 0; attempt < 3 && active == null; attempt++)
        {
            if (attempt > 0) Thread.Sleep(300);   // arbre en cours de construction
            var start = Clock.Now;
            void Find(AutomationElement e, int d)
            {
                if (active != null || d > 14 || Clock.Now - start > 1.0) return;
                foreach (var k in Kids(e))
                {
                    if (active != null) return;
                    var ct = Type(k);
                    if (ct == ControlType.Document) continue;
                    if (ct == ControlType.TabItem)
                    {
                        bool sel = false;
                        try { sel = k.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault ?? false; } catch { }
                        if (sel) { active = k; return; }
                    }
                    Find(k, d + 1);
                }
            }
            Find(win, 0);
        }
        if (active == null) throw new CError("onglet actif introuvable");
        string TabName() { try { return Name(active); } catch { return ""; } }
        var name = TabName();
        var shortName = Clip(name, 50);
        // son bouton audio : un enfant de l'onglet, ou un voisin juste après dans la barre d'onglets
        var cands = new List<AutomationElement>(Kids(active));
        try
        {
            if (active.Parent is { } par)
            {
                var sib = Kids(par);
                int i = Array.FindIndex(sib, x => { try { return x.Equals(active); } catch { return false; } });
                if (i >= 0) foreach (var x in sib.Skip(i + 1).Take(2)) { cands.Add(x); cands.AddRange(Kids(x)); }
            }
        }
        catch { }
        var btn = cands.FirstOrDefault(c => Type(c) == ControlType.Button && (IsMute(Name(c).ToLowerInvariant()) || IsUnmute(Name(c).ToLowerInvariant())));
        if (btn != null)
        {
            bool muted = IsUnmute(Name(btn).ToLowerInvariant());
            if (muted == mute) return $"Déjà {(mute ? "coupé" : "actif")} : l'onglet « {shortName} ».";
            try { btn.Patterns.Invoke.Pattern.Invoke(); } catch { throw new CError("échec de l'appui sur le bouton son"); }
            Thread.Sleep(150);
            bool now = IsUnmute(Name(btn).ToLowerInvariant());
            return now == mute ? $"OK : son {(mute ? "coupé" : "remis")} sur l'onglet « {shortName} » (vérifié)."
                               : "Le bouton a été appuyé mais l'état n'a pas changé.";
        }
        // pas de bouton : état lu dans le nom de l'onglet ; Edge et Firefox coupent l'onglet avec Ctrl+M
        var state = AudioStateFromTabName(name);
        if (state is bool isMuted)
        {
            if (isMuted == mute) return $"Déjà {(mute ? "coupé" : "actif")} : l'onglet « {shortName} ».";
            if (exe is "msedge" or "firefox")
            {
                Control.Press("ctrl+m");
                Thread.Sleep(200);
                var after = AudioStateFromTabName(TabName());
                return after == mute ? $"OK : son {(mute ? "coupé" : "remis")} sur l'onglet « {shortName} » (vérifié)."
                                     : "Ctrl+M a été envoyé mais l'état de l'onglet n'a pas changé : regarde l'écran.";
            }
            throw new CError($"Pas encore fini : l'onglet « {shortName} » {(isMuted ? "est coupé" : "joue du son")} mais {Apps.BrowserTitle(exe)} n'offre pas de bouton son d'onglet. Clic droit sur l'onglet › {(mute ? "Couper le son du site" : "Réactiver le son du site")}, ou le bouton son de la page.");
        }
        if (mute) return $"OK : l'onglet « {shortName} » est déjà silencieux (le navigateur n'y détecte aucun son). Ne clique pas le bouton son de la page : ce serait le rallumer. Termine par done.";
        throw new CError($"Pas encore fini : l'onglet « {shortName} » n'émet aucun son côté navigateur. Regarde l'écran ci-joint : si la page a son propre bouton son coupé (icône barrée), clique-le ; sinon le son est déjà actif.");
    }

    // MARK: C1 — contenu web lisible (Chrome, Edge, Electron)

    static readonly HashSet<IntPtr> woken = new();

    /// Chrome et Electron ne construisent l'arbre de la page qu'à la demande d'un client d'accessibilité :
    /// un WM_GETOBJECT (OBJID_CLIENT) à la fenêtre de rendu le réveille. Une fois par fenêtre.
    public static void WakeWeb(IntPtr top)
    {
        if (top == IntPtr.Zero) return;
        lock (woken) { if (!woken.Add(top)) return; }
        var targets = new List<IntPtr>();
        try
        {
            Native.EnumChildWindows(top, (h, _) =>
            {
                if (Native.ClassOf(h) == "Chrome_RenderWidgetHostHWND") targets.Add(h);
                return true;
            }, IntPtr.Zero);
            foreach (var h in targets) Native.SendMessageTimeout(h, Native.WM_GETOBJECT, IntPtr.Zero, Native.OBJID_CLIENT, Native.SMTO_ABORTIFHUNG, 200, out _);
            if (targets.Count > 0) Log.I($"contenu web lisible : {targets.Count} fenêtre(s) de rendu réveillée(s)");
        }
        catch (Exception e) { Log.W("réveil de l'arbre web : " + e.Message); }
    }
}
