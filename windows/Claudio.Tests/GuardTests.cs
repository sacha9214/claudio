using System;
using System.Drawing;
using System.Linq;
using System.Text.Json.Nodes;
using Claudio;

/// Section D du portage du 20/12 : gardes de l'agent, wait, commandes Éclair, press, hors écran, son d'onglet.
static class GuardTests
{
    public static void Run(Action<bool, string> check)
    {
        // A1 — wait adaptatif
        check(Guards.LiteralWait("attends 3 secondes puis clique") && Guards.LiteralWait("Patiente un peu") && !Guards.LiteralWait("ouvre YouTube"), "wait : « attends / seconde / patiente » = durée exacte");
        check(!Guards.WaitSettled(0.10, 1.0) && !Guards.WaitSettled(0.30, 0.10) && Guards.WaitSettled(0.15, 0.25), "wait : au moins 150 ms, puis 250 ms sans nouvelle image");

        // A2 — pas de done sans avoir vu l'écran
        check(Guards.WantsInfo("Quel temps fait-il à Paris ?"), "wantsInfo : question (« ? »)");
        check(Guards.WantsInfo("trouve le prix du Pixel 9") && Guards.WantsInfo("combien de mails non lus") && Guards.WantsInfo("vérifie si le Wi-Fi est activé"), "wantsInfo : trouve / combien / vérifie");
        check(Guards.WantsInfo("coupe le son de YouTube") && Guards.WantsInfo("passe en plein écran") && Guards.WantsInfo("active le mode sombre"), "wantsInfo : bascules (coupe, plein écran, active)");
        check(Guards.WantsInfo("clique sur suivant jusqu'à la fin") && Guards.WantsInfo("recommence 3 fois") && Guards.WantsInfo("like toutes les vidéos"), "wantsInfo : tâches répétées");
        check(!Guards.WantsInfo("ouvre la calculatrice") && !Guards.WantsInfo("va sur Gmail") && !Guards.WantsInfo("ferme l'onglet"), "wantsInfo : action simple → non");
        check(Guards.SelfChecked.Contains("tab_sound") && Guards.SelfChecked.Contains("annotate"), "wantsInfo : pas de garde après tab_sound / annotate");

        // A3 — escalade et échecs annoncés
        check(!Guards.IsRealError("Erreur : Pas encore fini : la demande attend une information") && !Guards.IsRealError("Interrompu : …")
              && !Guards.IsRealError("Pause : …") && !Guards.IsRealError("Not executed: …") && Guards.IsRealError("Erreur : aucun élément « OK »"), "escalade : « Pas encore fini » n'est pas une vraie erreur");
        foreach (var ph in new[] { "Je n'ai trouvé aucun résultat", "je n'ai trouvé que des pubs", "Aucun résultat pour cette recherche", "Ce n'est pas celui demandé",
                                   "pas le bon compte", "Je ne vois aucun bouton", "je ne vois pas l'option", "Il faudrait peut-être se connecter" })
            check(Intent.IsFailure(ph), $"isFailure : « {ph} »");
        check(!Intent.IsFailure("C'est fait, la vidéo est en pause."), "isFailure : succès → non");

        // A4 — fermetures
        check(Guards.IsClose("ctrl+w") && Guards.IsClose("Alt + F4") && Guards.IsClose("ctrl+shift+w") && Guards.IsClose("cmd+w") && Guards.IsClose("ctrl+f4"), "fermeture : ctrl+w, alt+f4, ctrl+shift+w (cmd → ctrl)");
        check(!Guards.IsClose("ctrl+t") && !Guards.IsClose("w"), "fermeture : autre raccourci → non");

        // A5 — montrer sans agir
        check(Guards.ShowOnly("montre-moi où est le bouton paramètres") && Guards.ShowOnly("Où se trouve l'historique ?") && Guards.ShowOnly("indique-moi où cliquer sans cliquer"), "showOnly : montre-moi / où se trouve / sans cliquer");
        check(!Guards.ShowOnly("montre-moi les paramètres puis clique sur Wi-Fi") && !Guards.ShowOnly("ouvre les paramètres"), "showOnly : « puis clique » ou action → non");
        check(Guards.Acting.SetEquals(new[] { "left_click", "double_click", "triple_click", "right_click", "press", "type", "key", "menu", "left_click_drag" }), "showOnly : actions bloquées (clics, press, type, key, menu, drag)");

        // A6 — actions sensibles
        check(Guards.NormCombo("Cmd + Return") == "ctrl+enter" && Guards.NormCombo("shift+ctrl+del") == "ctrl+shift+delete" && Guards.NormCombo("Maj+Suppr") == "shift+delete", "raccourcis : forme canonique (cmd→ctrl, alias)");
        check(Guards.IsSensitiveKey("shift+delete", false) && Guards.IsSensitiveKey("ctrl+enter", false) && Guards.IsSensitiveKey("cmd+return", false)
              && Guards.IsSensitiveKey("alt+s", false) && Guards.IsSensitiveKey("ctrl+shift+delete", false), "raccourcis sensibles : Maj+Suppr, Ctrl+Entrée, Alt+S, Ctrl+Maj+Suppr");
        check(Guards.IsSensitiveKey("delete", true) && Guards.IsSensitiveKey("ctrl+d", true) && !Guards.IsSensitiveKey("delete", false) && !Guards.IsSensitiveKey("ctrl+d", false),
              "raccourcis sensibles : Suppr et Ctrl+D seulement dans l'Explorateur");
        check(!Guards.IsSensitiveKey("ctrl+c", false) && !Guards.IsSensitiveKey("enter", false) && !Guards.IsSensitiveKey("ctrl+t", true), "raccourcis ordinaires → non");
        foreach (var l in new[] { "Envoyer", "Send", "Supprimer définitivement", "Delete", "Publier", "Acheter maintenant", "Passer la commande", "Vider la Corbeille",
                                  "Corbeille", "Recycle Bin", "Ne pas enregistrer", "Don't save", "Don’t Save", "&Envoyer", "Désinstaller", "S'abonner", "Pay" })
            check(Guards.IsSensitiveLabel(l), $"libellé sensible : « {l} »");
        foreach (var l in new[] { "Enregistrer", "Ouvrir", "Rechercher", "Annuler", "Paramètres", "", "Brouillons" })
            check(!Guards.IsSensitiveLabel(l), $"libellé ordinaire : « {l} »");

        // A10 — même site
        check(Guards.Host("https://www.youtube.com/watch?v=1") == "youtube.com" && Guards.Host("youtube.com/results?q=x") == "youtube.com" && Guards.Host("mail.google.com") == "mail.google.com", "même site : hôte sans www.");

        // B1–B3 — commandes Éclair
        var off = Eclair.Parse("sound off", "1"); var on = Eclair.Parse("son on", "2");
        check(J.Str(off, "name") == "tab_sound" && J.Bool(J.Obj(off, "input"), "mute", false) && J.Str(on, "name") == "tab_sound" && !J.Bool(J.Obj(on, "input"), "mute", true), "éclair : sound off / son on → tab_sound");
        var cn = Eclair.Parse("click Messages envoyés", "3");
        check(J.Str(cn, "name") == "press" && J.Str(J.Obj(cn, "input"), "label") == "Messages envoyés", "éclair : click NOM → press NOM");
        check(Eclair.Parse("click 0,0", "4") == null && Eclair.Parse("click 12,0", "5") != null, "éclair : click 0,0 refusé");
        check(J.Str(Eclair.Parse("rclick Fichier", "6"), "name") == null, "éclair : rclick NOM reste illisible (seul click devient press)");
        var got = new System.Collections.Generic.List<JsonObject>();
        var rd = new Eclair.LineReader { OnBlock = b => got.Add(b) };
        rd.Feed("click 100,200\nclik 300,400\ndone Fini.", final: true);
        check(got.Select(b => J.Str(b, "name")).SequenceEqual(new[] { "left_click", "invalid_line", "done" }), "éclair : ligne illisible → bloc invalid_line (dans l'ordre)");
        check(J.Str(J.Obj(got[1], "input"), "line") == "clik 300,400" && rd.Unknown.Count == 1, "éclair : invalid_line garde la ligne");
        check(Eclair.FullPrompt.Contains("sound off|on") && Eclair.FullPrompt.Contains("press Principale") && Eclair.FullPrompt.Contains("@AnthropicAI")
              && Eclair.FullPrompt.Contains("scroll down 15 X,Y") && Eclair.FullPrompt.Contains("key right xN") && Eclair.FullPrompt.Contains("N'invente pas d'adresse interne"), "consigne Éclair : nouvelles règles de méthode");
        check(Prompts.Tools().Any(t => J.Str(t, "name") == "tab_sound"), "outils : tab_sound présent");

        // C2 — press : comparaison
        var want = Guards.LabelNorm("Envoyer");
        check(Guards.MatchScore("Envoyer", want) == 2 && Guards.MatchScore("&Envoyer\tCtrl+Entrée", want) == 2, "press : exact (accélérateur et raccourci retirés)");
        check(Guards.MatchScore("Envoyer maintenant", want) == 1 && Guards.MatchScore("Envoyer, 3 pièces jointes", want) == 1 && Guards.MatchScore("Renvoyer", want) == 0, "press : préfixe seulement");
        check(Guards.MatchScore("Principale (12 non lus)", Guards.LabelNorm("Princ")) == 1 && Guards.MatchScore("Pri", Guards.LabelNorm("Pr")) == 0, "press : préfixe court refusé (< 4 lettres)");

        // C3 — hors écran
        var screen = new Rectangle(0, 0, 1920, 1080); var page = new Rectangle(0, 120, 1920, 960);
        check(Guards.OffscreenLine("bouton", "Valider", new Rectangle(800, 2400, 120, 30), page, screen) == "[bouton] « Valider » en dessous de la vue → scroll down", "hors écran : en dessous → scroll down");
        check(Guards.OffscreenLine("lien", "Haut", new Rectangle(800, -300, 60, 20), page, screen)!.EndsWith("au-dessus de la vue → scroll up"), "hors écran : au-dessus → scroll up");
        check(Guards.OffscreenLine("lien", "Suivant", new Rectangle(2400, 500, 60, 20), page, screen)!.EndsWith("à droite → scroll right")
              && Guards.OffscreenLine("lien", "Préc.", new Rectangle(-400, 500, 60, 20), page, screen)!.EndsWith("à gauche → scroll left"), "hors écran : gauche / droite");
        check(Guards.OffscreenLine("bouton", "X", Rectangle.Empty, page, screen) == null, "hors écran : sans position → ignoré");

        // B1 — état du son lu sur l'onglet
        check(Guards.AudioStateFromTabName("YouTube - Audio playing") == false && Guards.AudioStateFromTabName("YouTube - Son coupé") == true
              && Guards.AudioStateFromTabName("Gmail") == null, "son d'onglet : état lu dans le nom de l'onglet");
        check(Guards.IsMuteLabel("Mute tab") && Guards.IsUnmuteLabel("Unmute tab") && !Guards.IsMuteLabel("Unmute tab") && Guards.IsMuteLabel("Couper le son de l'onglet"), "son d'onglet : bouton Mute / Unmute");
    }
}
