using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Globalization;
using Windows.Media.SpeechRecognition;
using Windows.Media.SpeechSynthesis;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Claudio;

/// Reconnaissance vocale continue (Windows.Media.SpeechRecognition) dans la langue du menu ✦ › Voice Language :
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

    /// Langue de la reconnaissance : le choix du menu (settings.json « voiceLang »), sinon la langue de Windows
    /// si la reconnaissance la prend en charge, sinon en-US.
    public static string Language
    {
        get
        {
            List<string>? supported = null;
            try { supported = SpeechRecognizer.SupportedTopicLanguages.Select(l => l.LanguageTag).ToList(); } catch { }
            return Lang.DefaultVoiceLanguage(Settings.GetString("voiceLang"), CultureInfo.CurrentUICulture.Name, supported);
        }
        set => Settings.Set("voiceLang", value);
    }

    public Voice(Dispatcher ui)
    {
        this.ui = ui;
        endTimer = new DispatcherTimer(DispatcherPriority.Normal, ui);
        endTimer.Tick += (_, _) => Segment();
    }

    public async Task Start()
    {
        Stop();
        var want = Language;
        var langs = SpeechRecognizer.SupportedTopicLanguages;
        var lang = langs.FirstOrDefault(l => l.LanguageTag.Equals(want, StringComparison.OrdinalIgnoreCase))
            ?? langs.FirstOrDefault(l => l.LanguageTag.StartsWith(want.Split('-')[0] + "-", StringComparison.OrdinalIgnoreCase))
            ?? throw new CError($"speech recognition unavailable for {want}: Settings › Time & language › Language & region › add the language with Speech recognition");
        Log.I("dictée : " + lang.LanguageTag);
        var r = new SpeechRecognizer(lang);
        r.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictee"));
        var c = await r.CompileConstraintsAsync();
        if (c.Status != SpeechRecognitionResultStatus.Success) throw new CError("dictation unavailable: " + c.Status);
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
            throw new CError("turn on “Online speech recognition” in Settings › Privacy & security › Speech");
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

/// Lecture des réponses à voix haute, avec une voix de Windows dans la langue de la réponse (anglais par défaut).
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
            var tag = Lang.VoiceFor(text);
            var voices = SpeechSynthesizer.AllVoices;
            var v = voices.FirstOrDefault(x => x.Language.Equals(tag, StringComparison.OrdinalIgnoreCase))
                ?? voices.FirstOrDefault(x => x.Language.StartsWith(tag.Split('-')[0] + "-", StringComparison.OrdinalIgnoreCase))
                ?? voices.FirstOrDefault(x => x.Language.StartsWith("en-", StringComparison.OrdinalIgnoreCase));
            if (v != null) synth.Voice = v;
            var stream = await synth.SynthesizeTextToStreamAsync(text);
            player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
            player.Play();
        }
        catch (Exception e) { Log.W("voix de lecture : " + e.Message); }
    }
}
