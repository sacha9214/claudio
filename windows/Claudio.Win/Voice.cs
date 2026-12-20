using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Globalization;
using Windows.Media.SpeechRecognition;
using Windows.Media.SpeechSynthesis;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Claudio;

/// Reconnaissance vocale continue en fr-FR (Windows.Media.SpeechRecognition), comme Skydive :
/// le micro reste ouvert pendant que Claudio travaille, et chaque bout de phrase part dès une
/// courte pause (`Silence`), plus longue après un mot « ouvert » (« ouvre », « va sur »…).
/// Tous les rappels arrivent sur le fil de l'interface.
sealed class Voice
{
    readonly Dispatcher ui;
    SpeechRecognizer? rec;
    int gen;
    readonly DispatcherTimer endTimer;
    string committed = "", hypo = "";
    int sentWords;     // mots de la phrase en cours déjà envoyés (si on a coupé avant le moteur)
    public double Silence = 0.65;
    public bool Listening { get; private set; }
    public double? SpeechStart { get; private set; }

    public Action<string> OnPartial = _ => { };
    /// Un bout de consigne terminé (après une courte pause). L'écoute continue.
    public Action<string, double?> OnFinal = (_, _) => { };
    public Action OnSpeechBegan = () => { };

    public Voice(Dispatcher ui)
    {
        this.ui = ui;
        endTimer = new DispatcherTimer(DispatcherPriority.Normal, ui);
        endTimer.Tick += (_, _) => Segment();
    }

    public async Task Start()
    {
        Stop();
        var lang = SpeechRecognizer.SupportedTopicLanguages.FirstOrDefault(l => l.LanguageTag.StartsWith("fr", StringComparison.OrdinalIgnoreCase))
            ?? throw new CError("reconnaissance vocale française absente : Paramètres › Heure et langue › Langue et région › Français › Options › Reconnaissance vocale");
        var r = new SpeechRecognizer(lang);
        r.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictee"));
        var c = await r.CompileConstraintsAsync();
        if (c.Status != SpeechRecognitionResultStatus.Success) throw new CError("dictée indisponible : " + c.Status);
        // le moteur clôt une phrase vite ; c'est notre minuterie (Silence / mots ouverts) qui décide d'envoyer
        try { r.Timeouts.EndSilenceTimeout = TimeSpan.FromSeconds(0.45); } catch { }
        try { r.ContinuousRecognitionSession.AutoStopSilenceTimeout = TimeSpan.FromHours(4); } catch { }
        int g = ++gen;
        r.HypothesisGenerated += (_, e) => { var t = e.Hypothesis?.Text ?? ""; ui.BeginInvoke(() => { if (g == gen && Listening) OnHypothesis(t); }); };
        r.ContinuousRecognitionSession.ResultGenerated += (_, e) =>
        {
            var t = e.Result?.Text ?? "";
            var st = e.Result?.Status;
            ui.BeginInvoke(() => { if (g == gen && Listening && st == SpeechRecognitionResultStatus.Success) OnResult(t); });
        };
        r.ContinuousRecognitionSession.Completed += (_, e) =>
        {
            // silence trop long, erreur passagère : on relance l'écoute
            ui.BeginInvoke(async () =>
            {
                if (g != gen || !Listening) return;
                await Task.Delay(300);
                if (g == gen && Listening) { try { await rec!.ContinuousRecognitionSession.StartAsync(); } catch (Exception ex) { Log.W("dictée : " + ex.Message); } }
            });
        };
        rec = r;
        Listening = true;
        try { await r.ContinuousRecognitionSession.StartAsync(); }
        catch (Exception ex) when ((uint)ex.HResult == 0x80045509)
        {
            Listening = false;
            throw new CError("active « Reconnaissance vocale en ligne » dans Paramètres › Confidentialité et sécurité › Voix");
        }
        catch { Listening = false; throw; }
    }

    static string[] Words(string t) => t.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    string Current => (committed + " " + hypo).Trim();

    void OnHypothesis(string t)
    {
        var w = Words(t);
        hypo = sentWords > 0 ? string.Join(" ", w.Skip(sentWords)) : t;
        Got();
    }

    void OnResult(string t)
    {
        var w = Words(t);
        var fresh = sentWords > 0 ? string.Join(" ", w.Skip(sentWords)) : t;
        sentWords = 0;
        hypo = "";
        committed = (committed + " " + fresh).Trim();
        if (Current.Length > 0) Got();
    }

    void Got()
    {
        var t = Current;
        if (SpeechStart == null && t.Length > 0) { SpeechStart = Clock.Now; OnSpeechBegan(); }
        OnPartial(t);
        endTimer.Stop();
        endTimer.Interval = TimeSpan.FromSeconds(Intent.Pause(t, Silence));
        endTimer.Start();
    }

    /// Envoie le bout de phrase terminé et continue d'écouter.
    void Segment()
    {
        endTimer.Stop();
        var t = Current;
        var s = SpeechStart;
        // le moteur n'a peut-être pas fini sa phrase : ses mots déjà envoyés seront retirés de la suite
        if (hypo.Length > 0) sentWords += Words(hypo).Length;
        committed = ""; hypo = ""; SpeechStart = null;
        if (t.Length > 0) OnFinal(t, s);
    }

    public void Finish() => Segment();

    /// Pour les tests : fait comme si cette phrase venait d'être dite.
    public void Simulate(string t) { committed = t; hypo = ""; Got(); }

    public void Stop()
    {
        endTimer.Stop();
        gen++;
        Listening = false;
        committed = ""; hypo = ""; sentWords = 0; SpeechStart = null;
        var r = rec; rec = null;
        if (r != null)
        {
            _ = Task.Run(async () =>
            {
                try { await r.ContinuousRecognitionSession.CancelAsync(); } catch { }
                try { r.Dispose(); } catch { }
            });
        }
    }
}

/// Lecture des réponses à voix haute (voix française de Windows si installée).
static class Speaker
{
    static SpeechSynthesizer? synth;
    static MediaPlayer? player;

    public static async void Speak(string text)
    {
        try
        {
            synth ??= new SpeechSynthesizer();
            player ??= new MediaPlayer();
            var v = SpeechSynthesizer.AllVoices.FirstOrDefault(x => x.Language.StartsWith("fr", StringComparison.OrdinalIgnoreCase));
            if (v != null) synth.Voice = v;
            var stream = await synth.SynthesizeTextToStreamAsync(text);
            player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            player.Play();
        }
        catch (Exception e) { Log.W("voix de lecture : " + e.Message); }
    }
}
