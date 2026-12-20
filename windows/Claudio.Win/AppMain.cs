using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Point = System.Drawing.Point;

namespace Claudio;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\ClaudioWindows", out bool first);
        if (!first) return 0;   // déjà lancé
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.W("erreur : " + e.Exception); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.W("tâche : " + e.Exception.GetBaseException().Message); e.SetObserved(); };
        var c = new Controller();
        app.Startup += (_, _) => c.Start(args);
        app.Run();
        return 0;
    }
}

/// L'équivalent de l'AppDelegate de la version Mac : relie l'agent, la voix, la barre, la bulle, l'icône et les raccourcis.
sealed class Controller
{
    readonly Agent agent = new();
    Voice voice = null!;
    Bubble bubble = null!;
    InputBar input = null!;
    Annotations annotations = null!;
    Forms.NotifyIcon tray = null!;
    readonly HotKeys hotkeys = new();
    readonly Hooks hooks = new();
    Dispatcher ui = null!;
    bool session;                  // écoute continue (comme Skydive, jusqu'à ce que tu arrêtes)
    bool speak = Settings.GetBool("speak") ?? false;
    double lastEsc = -10;
    double takeoverDist, takeoverWindowAt;
    Point? takeoverLast;
    Task currentTask = Task.CompletedTask;
    Bench? bench;
    bool simulatedVoice;           // test --say : pas de vrai micro
    string[] args = Array.Empty<string>();
    Orb Orb => input.Orb;
    Window Anchor => input.Win;

    public void Start(string[] a)
    {
        args = a;
        ui = Dispatcher.CurrentDispatcher;
        agent.Mode = ModeExt.Parse(Settings.GetString("mode"));
        WinUtil.Capturable = args.Contains("--capturable");
        Apps.WatchBrowsers();
        Control.Glide = Settings.GetDouble("glide") ?? 0;
        input = new InputBar();
        bubble = new Bubble();
        annotations = new Annotations();
        voice = new Voice(ui);
        Orb.MouseLeftButtonUp += (_, e) => { OrbClicked(); e.Handled = true; };
        input.OnActivate = Hotkey;
        input.OnStop = () => { StopAgent(); EndSession(); };
        hotkeys.OnTalk = () => { if (Clock.Now - Control.LastSentAt > 0.3) Hotkey(); };   // pas nos propres frappes
        hotkeys.OnStop = () => { StopAgent(); EndSession(); };
        hotkeys.Register();
        BuildTray();
        Wire();
        Monitors();

        var cap = Capture.Shared;
        cap.MaxEdge = agent.Mode.MaxEdge();
        input.Place(false);
        _ = Capture.RequestBorderlessAsync();
        try { cap.Start(); } catch (Exception e) { Log.W("capture : " + e.Message); }
        Log.I($"lancement : écran {cap.Bounds.Width}x{cap.Bounds.Height} image {cap.ImgW}x{cap.ImgH} flux={cap.Streaming} raccourci={hotkeys.TalkLabel}");

        Task.Run(async () =>
        {
            bool auth = Auth.Available;
            if (!auth) await ui.InvokeAsync(() => bubble.Show("Add your Claude API credentials (✦ tray icon › Claude API Credentials).", Anchor, 8));
            else agent.Prewarm();
            await TestHooks();
        });
    }

    // MARK: options de test (mêmes que la version Mac)
    async Task TestHooks()
    {
        if (args.Contains("--bench-local")) await ui.InvokeAsync(BenchLocal);
        if (args.Contains("--bench")) await ui.InvokeAsync(BenchClaude);
        if (args.Contains("--dump-ui"))
        {
            await Task.Delay(1000);
            var t0 = Clock.Now; var d = Uia.Dump();
            Log.I($"read_ui {(Clock.Now - t0) * 1000:0} ms (image {Capture.Shared.ImgW}x{Capture.Shared.ImgH}, échelle {Capture.Shared.Scale:0.000})\n" + d);
        }
        // --simulate-user S : à S s, simule l'utilisateur qui bouge la souris pendant 1,5 s (test de la pause)
        int si = Array.IndexOf(args, "--simulate-user");
        if (si >= 0 && si + 1 < args.Length && double.TryParse(args[si + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var at))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(at));
                Log.I("test : simulation d'une reprise en main");
                for (int i = 0; i < 15; i++) { agent.UserActivity(); await Task.Delay(100); }
            });
        }
        // --say "texte@secondes" : simule ce que tu dirais au micro, à ce moment-là
        var says = Enumerable.Range(0, args.Length - 1).Where(i => args[i] == "--say").Select(i => args[i + 1]).ToList();
        if (says.Count > 0)
        {
            await ui.InvokeAsync(() => { session = true; simulatedVoice = true; annotations.Clear(); });
            var t0 = Clock.Now;
            foreach (var s in says)
            {
                var parts = s.Split('@');
                double when = double.TryParse(parts[^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : 0;
                var text = string.Join("@", parts.Take(parts.Length - 1));
                var wait = when - (Clock.Now - t0);
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
                // les mots arrivent un par un comme avec la vraie dictée
                var acc = "";
                foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    acc += (acc.Length == 0 ? "" : " ") + word;
                    var cur = acc;
                    await ui.InvokeAsync(() => voice.Simulate(cur));
                    await Task.Delay(180);
                }
                Log.I($"test : dit « {text} »");
            }
        }
        // --task "A" --task "B" … : demandes enchaînées (la 2e fait suite à la 1re)
        var tasks = Enumerable.Range(0, Math.Max(0, args.Length - 1)).Where(i => args[i] == "--task").Select(i => args[i + 1]).ToList();
        foreach (var t in tasks)
        {
            await Task.Delay(1500);
            await ui.InvokeAsync(() => Submit(t, null));
            await Task.Delay(500);
            while (agent.Busy) await Task.Delay(100);
        }
    }

    // MARK: icône de la zone de notification (le menu ✦ de la barre des menus sur Mac)

    static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var f = new Font("Segoe UI Symbol", 20, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var b = new SolidBrush(System.Drawing.Color.FromArgb(255, 159, 10));
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("✦", f, b, new RectangleF(0, 0, 32, 32), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    Forms.ToolStripMenuItem Item(string text, Action a)
    {
        var i = new Forms.ToolStripMenuItem(text);
        i.Click += (_, _) => a();
        return i;
    }

    void BuildTray()
    {
        var m = new Forms.ContextMenuStrip();
        m.Items.Add(Item($"Talk to Claudio  ({hotkeys.TalkLabel})", StartSession));
        m.Items.Add(Item("Stop  (Ctrl+Shift+. or Esc ×2)", () => { StopAgent(); EndSession(); }));
        var pos = new Forms.ToolStripMenuItem("Bar Position");
        foreach (var (t, v) in new[] { ("Left", "left"), ("Center", "center"), ("Right", "right") })
        {
            var it = new Forms.ToolStripMenuItem(t) { Checked = input.Anchor == v, Tag = v };
            it.Click += (_, _) => { input.Anchor = v; foreach (Forms.ToolStripMenuItem x in pos.DropDownItems) x.Checked = (string)x.Tag! == v; };
            pos.DropDownItems.Add(it);
        }
        m.Items.Add(pos);
        m.Items.Add(new Forms.ToolStripSeparator());
        var modes = new Forms.ToolStripMenuItem("Mode");
        foreach (var md in ModeExt.All)
        {
            var it = new Forms.ToolStripMenuItem(md.Title()) { Checked = md == agent.Mode, Tag = md };
            it.Click += (_, _) =>
            {
                agent.Mode = md; Settings.Set("mode", md.ToString());
                foreach (Forms.ToolStripMenuItem x in modes.DropDownItems) x.Checked = (Mode)x.Tag! == md;
                Capture.Shared.MaxEdge = md.MaxEdge(); Capture.Shared.Start();
                Task.Run(() => { if (Auth.Available) agent.Prewarm(); });
            };
            modes.DropDownItems.Add(it);
        }
        m.Items.Add(modes);
        var cur = new Forms.ToolStripMenuItem("Cursor Speed");
        foreach (var (t, v) in new[] { ("Instant (fastest)", 0.0), ("Fast", 0.08), ("Easy to follow", 0.3) })
        {
            var it = new Forms.ToolStripMenuItem(t) { Checked = v == Control.Glide, Tag = v };
            it.Click += (_, _) =>
            {
                Control.Glide = v; Settings.Set("glide", v);
                foreach (Forms.ToolStripMenuItem x in cur.DropDownItems) x.Checked = (double)x.Tag! == v;
            };
            cur.DropDownItems.Add(it);
        }
        m.Items.Add(cur);
        var vl = new Forms.ToolStripMenuItem("Voice Language");
        foreach (var (t, tag) in Lang.VoiceLanguages)
        {
            var it = new Forms.ToolStripMenuItem(t) { Checked = tag.Equals(Voice.Language, StringComparison.OrdinalIgnoreCase), Tag = tag };
            it.Click += (_, _) =>
            {
                Voice.Language = tag;
                foreach (Forms.ToolStripMenuItem x in vl.DropDownItems) x.Checked = (string)x.Tag! == tag;
                Log.I("langue de la voix : " + tag);
                if (voice.Listening) { voice.Stop(); Listen(); }
            };
            vl.DropDownItems.Add(it);
        }
        m.Items.Add(vl);
        var sp = new Forms.ToolStripMenuItem("Read Answers Aloud") { Checked = speak };
        sp.Click += (_, _) => { speak = !speak; sp.Checked = speak; Settings.Set("speak", speak); };
        m.Items.Add(sp);
        m.Items.Add(Item("New Conversation", agent.Forget));
        m.Items.Add(Item("Show Memory…", () =>
        {
            if (!System.IO.File.Exists(Memory.File)) System.IO.File.WriteAllText(Memory.File, "");
            Shell(Memory.File);
        }));
        m.Items.Add(Item("Clear Memory", () =>
        {
            if (MessageBox.Show("Everything Claudio remembered will be deleted.", "Clear Claudio’s memory?", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            { Memory.Clear(); agent.Forget(); }
        }));
        var li = new Forms.ToolStripMenuItem("Launch at Startup") { Checked = Apps.LaunchAtLogin };
        li.Click += (_, _) =>
        {
            try { Apps.LaunchAtLogin = !Apps.LaunchAtLogin; } catch (Exception e) { Log.I("démarrage auto : " + e.Message); }
            li.Checked = Apps.LaunchAtLogin;
        };
        m.Items.Add(li);
        m.Items.Add(new Forms.ToolStripSeparator());
        m.Items.Add(Item("Reaction Benchmark (Claude)", BenchClaude));
        m.Items.Add(Item("Floor Benchmark (no AI)", BenchLocal));
        m.Items.Add(Item("Open Log", () => Shell(Log.File)));
        m.Items.Add(Item("Claude API Credentials…", () =>
        {
            Shell(Paths.Data);
            bubble.Show("Option 1: run “ant auth login” in a terminal.\nOption 2: create a file named api_key in this folder containing your key (or set the ANTHROPIC_API_KEY environment variable).", Anchor, 10);
        }));
        m.Items.Add(new Forms.ToolStripSeparator());
        m.Items.Add(Item("Quit Claudio", Quit));
        tray = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "Claudio", ContextMenuStrip = m, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Hotkey(); };
    }

    static void Shell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception e) { Log.W("ouvrir : " + e.Message); }
    }

    void Quit()
    {
        agent.Stop = true;
        voice.Stop();
        hooks.Stop();
        tray.Visible = false;
        tray.Dispose();
        Application.Current.Shutdown();
    }

    // MARK: liaisons

    void Wire()
    {
        agent.OnStatus = s => ui.BeginInvoke(() =>
        {
            // comme Skydive : pas de commentaire action par action, juste l'orbe qui travaille
            Orb.Set(s == Agent.Thinking ? OrbState.Thinking : OrbState.Acting);
            if (!input.Busy) { input.Busy = true; hotkeys.StopShortcut(true); hooks.WantMouse = true; }
            if (!agent.Paused) input.SetStatus("Working…");
            bubble.Hide();
        });
        agent.OnPause = on => ui.BeginInvoke(() =>
        {
            if (on)
            {
                Log.I("pause : l'utilisateur utilise la souris ou le clavier");
                Orb.Set(OrbState.Listening);
                input.SetStatus("Paused");
                bubble.Show("Paused — I’ll resume as soon as you let go of the mouse (Esc ×2 to stop).", Anchor);
            }
            else { bubble.Hide(); Orb.Set(OrbState.Acting); input.SetStatus("Working…"); }
        });
        agent.Confirm = summary => bubble.Ask(summary, Anchor);
        agent.Annotate = a => ui.BeginInvoke(() =>
        {
            var cap = Capture.Shared;
            System.Drawing.Point? P(string k) { var v = J.Doubles(a[k]); return v.Length >= 2 ? cap.ToPoints(v) : null; }
            var kind = J.Str(a, "shape") ?? "text";
            var p1 = P("coordinate") ?? System.Drawing.Point.Empty; var p2 = p1;
            var r = J.Doubles(a["region"]);
            if (kind == "circle" && r.Length == 4) { p1 = cap.ToPoints(new[] { r[0], r[1] }); p2 = cap.ToPoints(new[] { r[2], r[3] }); }
            if (kind == "arrow") p1 = P("start") ?? p1;
            annotations.Add(kind, p1, p2, J.Str(a, "text") ?? "", Annotations.ColorOf(J.Str(a, "color")));
        });
        voice.OnPartial = t =>
        {
            // Comme Skydive : Claudio continue d'agir pendant que tu parles. Il ne se met en attente
            // que si tu le corriges (« non », « attends »…), le temps de finir ta phrase.
            if (agent.Busy && Intent.IsSpokenCorrection(t)) agent.Hold = true;
            input.Show(t, focus: input.HasKeyboard);
        };
        voice.OnSpeechBegan = () => { if (!agent.Busy) Task.Run(() => { if (Auth.Available) agent.Prewarm(); }); };
        voice.OnFinal = (t, start) => Submit(t, start);
        input.OnSubmit = t => { voice.Stop(); Submit(t, null); };
        input.OnCancel = EndSession;
    }

    // MARK: flux

    void Hotkey()
    {
        if (session || input.Visible) { EndSession(); return; }
        StartSession();
    }

    void OrbClicked()
    {
        if (agent.Busy) { StopAgent(); return; }
        Hotkey();
    }

    void StartSession()
    {
        session = true;
        annotations.Clear();
        if (!agent.Busy) Task.Run(() => { if (Auth.Available) agent.Prewarm(); });   // cache chaud pendant que tu parles ou tapes
        input.Show(focus: !agent.Busy);
        Listen();
    }

    async void Listen()
    {
        if (!session || voice.Listening || simulatedVoice) return;
        try
        {
            await voice.Start();
            if (!agent.Busy) Orb.Set(OrbState.Listening);
        }
        catch (Exception e)
        {
            Log.W("micro : " + e.Message);
            bubble.Show(e is UnauthorizedAccessException || (uint)e.HResult == 0x80070005
                ? "Microphone or dictation not allowed: type your request (Settings › Privacy & security › Microphone)."
                : "Microphone unavailable (" + e.Message + "): type your request.", Anchor, 6);
        }
    }

    void EndSession()
    {
        session = false;
        voice.Stop();
        input.Hide();
        if (!agent.Busy) Orb.Set(OrbState.Idle);
    }

    /// Le micro n'est pas coupé : tu peux continuer à parler pendant que Claudio agit.
    void Submit(string text, double? speechStart)
    {
        input.Hide();
        if (Intent.IsStop(text)) { if (agent.Busy) StopAgent(); return; }
        if (Intent.IsBye(text)) { if (agent.Busy) StopAgent(); EndSession(); bubble.Show("Bye!", Anchor, 2); return; }
        if (agent.Busy && !agent.Stop)
        {
            // comme Skydive : la suite de ce que tu dis s'ajoute à la tâche en cours, sans repartir de zéro
            Log.I("dit pendant le travail : " + text);
            agent.Steer(text);
            return;
        }
        var prev = currentTask;
        currentTask = Task.Run(async () =>
        {
            await prev;
            var msg = await agent.Run(text, speechStart);
            Log.I($"« {text} » → {msg}");
            // ce que tu as dit juste au moment où il finissait : on l'enchaîne aussitôt (même conversation)
            var left = agent.Stop ? new List<string>() : agent.TakeSteering();
            if (left.Count > 0)
            {
                await ui.InvokeAsync(() => { Log.I("enchaîne : " + string.Join(" / ", left)); Submit(string.Join(". ", left), null); });
                return;
            }
            await ui.InvokeAsync(() =>
            {
                input.Busy = false;
                input.SetStatus(null);
                hotkeys.StopShortcut(false);
                hooks.WantMouse = false;
                Orb.Set(session ? OrbState.Listening : OrbState.Idle);
                bubble.Show(msg, Anchor, Math.Max(4, msg.Length / 18.0));
                if (speak) Speaker.Speak(msg);   // voix de la langue de la réponse (anglais par défaut)
                if (session) Listen();   // ne relance l'écoute que si elle s'était arrêtée
            });
        });
    }

    void StopAgent()
    {
        Log.I("arrêt demandé (Échap, raccourci ou menu)");
        agent.Stop = true;
        bubble.Show("Stopping…", Anchor, 1.5);
    }

    // MARK: surveillance clavier/souris (Échap ×2, reprise de la main)

    void Monitors()
    {
        hooks.OnKey = (vk, ours) => { if (!ours) ui.BeginInvoke(() => Key(vk)); };
        hooks.OnMouse = (kind, x, y) => ui.BeginInvoke(() => Mouse(kind, x, y));
        hooks.Start();
    }

    void Key(int vk)
    {
        if (vk != 0x1B)
        {
            if (agent.Busy && !input.Visible && bench == null) Takeover();
            return;
        }
        var now = Clock.Now;
        if (now - lastEsc < 1.0 && (agent.Busy || session)) { StopAgent(); EndSession(); }
        lastEsc = now;
    }

    void Mouse(Hooks.MouseKind kind, int x, int y)
    {
        if (!agent.Busy) return;
        if (agent.Paused) { agent.UserActivity(); return; }   // tant que tu bouges, la pause continue
        if (kind != Hooks.MouseKind.Move) { Takeover(); return; }
        var now = Clock.Now;
        if (now - takeoverWindowAt > 0.4) { takeoverDist = 0; takeoverLast = null; takeoverWindowAt = now; }
        var p = new Point(x, y);
        if (takeoverLast is Point l) takeoverDist += Math.Sqrt(Math.Pow(p.X - l.X, 2) + Math.Pow(p.Y - l.Y, 2));
        takeoverLast = p;
        if (takeoverDist > 60) Takeover();
    }

    /// Comme Skydive : on ne s'arrête pas, on se met en pause et on reprend quand tu lâches la souris.
    /// (Échap deux fois arrête pour de bon.)
    void Takeover()
    {
        if (!agent.Busy || agent.Stop) return;
        agent.UserActivity();
    }

    // MARK: bancs d'essai

    void BenchLocal()
    {
        var b = new Bench(15); bench = b;
        b.RunLocal(r => ui.BeginInvoke(() => BenchDone(r)));
    }

    void BenchClaude()
    {
        if (!Auth.Available) { bubble.Show("You need Claude API credentials first.", Anchor, 4); return; }
        var b = new Bench(10); bench = b;
        b.OnDone = (hits, total) =>
        {
            agent.Stop = true;
            var r = Bench.Report("Claudio " + agent.Mode.Title(), hits, total, agent.Metrics);
            ui.BeginInvoke(() => BenchDone(r));
        };
        b.Open();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            Submit("Dans la fenêtre « Claudio — test de réaction », clique au centre de la cible rose « CLIQUE » dès qu'elle apparaît. Elle se déplace après chaque clic : recommence jusqu'à 10/10, le plus vite possible, sans rien dire.", null);
        };
        t.Start();
    }

    void BenchDone(string r)
    {
        bubble.Show(r, Anchor, 25);
        Console.WriteLine(r);
        if (args.Contains("--bench-local") || args.Contains("--bench"))
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            t.Tick += (_, _) => { t.Stop(); bench?.Window.Close(); };
            t.Start();
        }
        bench = null;
    }
}
