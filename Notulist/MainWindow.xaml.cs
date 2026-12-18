using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;

namespace Notulist;

public sealed partial class MainWindow : Window
{
    const int VoiceSeconds = 8;            // stemvoorbeeld: 2 s voor de klik + 6 s erna
    const string FinalHint = "Na het stoppen maakt Notulist een transcriptie met sprekernamen en daarna de samenvatting of het verslag.";

    // kleuren per thema (licht/donker), gedefinieerd in App.xaml
    static SolidColorBrush Rec => Sc("RecTextBrush");
    static SolidColorBrush RecFaint => Sc("RecFaintBrush");
    static SolidColorBrush RecSoft => Sc("RecSoftBrush");
    static SolidColorBrush WarnBg => Sc("WarnBgBrush");
    static SolidColorBrush WarnFg => Sc("WarnFgBrush");
    static SolidColorBrush OkFg => Sc("OkFgBrush");
    static SolidColorBrush PauseBg => Sc("PauseBgBrush");
    static SolidColorBrush CurrentBg => Sc("CurrentBgBrush");
    static SolidColorBrush CurrentFg => Sc("CurrentFgBrush");
    static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    static SolidColorBrush Sc(string key) => (SolidColorBrush)Application.Current.Resources[key];

    Meeting? _meeting;
    Recorder? _recorder;
    SystemAudio? _system;
    Chunker? _chunker;
    bool _diskWarned;          // melding "audio niet op schijf" staat in beeld
    bool _recording, _paused, _stopped, _loading = true, _closing;
    int _failed, _seenVersion = -1, _ticks, _pulse;
    readonly Dictionary<string, (string Name, string Text)> _docs = new();
    readonly HashSet<string> _shownDocs = new();
    List<(uint Id, string Name)> _devices = new();
    readonly List<string> _people;
    readonly Dictionary<string, CheckBox> _present = new();
    List<AgendaItem> _agendaAll = new();     // alle punten met subpunten
    List<AgendaItem> _agendaShown = new();   // wat de lijst toont (zonder subpunten als het vinkje uit staat)
    List<string> _agendaItems = new();       // de namen (Label) van _agendaShown: tijdlijn, notities, index
    int? _agendaCurrent;
    const int AgendaMaxWithSub = 16;         // langere agenda: standaard alleen de hoofdpunten
    List<AgendaMark> _agendaPending = new();
    readonly object _voiceLock = new();
    (string Name, List<byte> Pcm, int Need)? _voiceCapture;
    string _notesSaved = "";
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

    // bewaking van de opname
    readonly SignalWatch _micWatch = new(0.004), _sysWatch = new(0.002);
    DateTime _lastAudio = DateTime.Now, _lastRestart = DateTime.MinValue;
    bool _warned;

    // naluisteren
    readonly Player _player = new();

    // acties en beslissingen (vóór de vergadering: de open acties van vorige keer)
    List<ActionItem> _actions = new();
    int _actionsSeen = -1;
    bool _actionsDirty;
    DispatcherTimer? _testCrash;

    public MainWindow()
    {
        // elke mislukte bewaring van een instelling zichtbaar maken, ook waar de aanroeper het resultaat niet nakijkt
        Config.SaveFailed += why => DispatcherQueue.TryEnqueue(() => SetStatus("⚠ Instelling niet bewaard: " + why));
        InitializeComponent();
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "notulist.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;   // titelbalk volgt licht/donker van Windows
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 900));
        if (AppWindow.Presenter is OverlappedPresenter op)
        {
            op.PreferredMinimumWidth = 1000;
            op.PreferredMinimumHeight = 640;
            op.Maximize();
        }
        AppWindow.Closing += OnClosing;

        // instellingen in de bedieningselementen
        PrepExpander.IsExpanded = true;
        _people = new();
        LoadSeriesList();
        LoadScoped();
        (Writer.IsClaude ? WriterClaude : Writer.IsOpenAI ? WriterOpenAI : WriterGemini).IsChecked = true;
        VoicesCheck.IsChecked = Config.Bool("use_voices");
        OwnNameBox.Text = Config.Str("own_name");
        SystemAudioCheck.IsChecked = Config.Bool("system_audio");
        OwnNameBox.Visibility = SystemAudioCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RebuildAttendance();
        RenderAgenda();
        Render.Placeholder(LiveView, "De transcriptie verschijnt hier tijdens de vergadering, per 15 à 30 seconden.");
        FinalText.Text = FinalHint;
        SetStatus("Klaar om te starten");
        LoadDevices();
        ApplyMicProfile();
        VoicesChanged();
        ApplySeriesDocs();
        _player.Stopped += () => OnUi("naluisteren", UpdatePlayerUi);
        UpdateAssistAvailability();
        _loading = false;
        HookTrace();

        // alleen in testmodus: NOTULIST_TEST_CRASH=<s> werpt na zoveel seconden een fout op in de interface
        // (test van de foutafhandeling en het logboek)
        if (Environment.GetEnvironmentVariable("NOTULIST_FAKE") == "1" &&
            int.TryParse(Environment.GetEnvironmentVariable("NOTULIST_TEST_CRASH"), out var crashAfter))
        {
            _testCrash = new DispatcherTimer { Interval = TimeSpan.FromSeconds(crashAfter) };
            _testCrash.Tick += (_, _) => { _testCrash.Stop(); throw new InvalidOperationException("testfout (NOTULIST_TEST_CRASH)"); };
            _testCrash.Start();
        }

        // sneltoetsen
        AddAccel(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (_recording) Stop_Click(this, new RoutedEventArgs());
            else if (!_stopped) Start_Click(this, new RoutedEventArgs());
        });
        AddAccel(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => { if (_recording) Pause_Click(this, new RoutedEventArgs()); });
        AddAccel(VirtualKey.F8, VirtualKeyModifiers.None, AgendaNext);
        AddAccel(VirtualKey.F1, VirtualKeyModifiers.None, ShowHelp);
        AddAccel((VirtualKey)188, VirtualKeyModifiers.Control, () => _ = ShowSettings());     // Ctrl+, (komma)
        AddAccel(VirtualKey.F9, VirtualKeyModifiers.None, () =>
        {
            if (!Assistant.Available || _meeting is null) return;
            Tabs.SelectedItem = TabAssist;
            _ = AskAssistant("");
        });
        var alt = new KeyboardAccelerator { Key = VirtualKey.T, Modifiers = VirtualKeyModifiers.Menu };
        alt.Invoked += (_, e) => { InsertTime(); e.Handled = true; };
        NotesBox.KeyboardAccelerators.Add(alt);
        NotesBox.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(300);
        _timer.Tick += (_, _) =>
        {
            try { UpdateTick(); }
            catch (Exception e) { TickError(e); }
        };
        _timer.Start();
        Root.Loaded += OnLoaded;
        UpdateButtons();
        UpdatePrepSummary();
    }

    void AddAccel(VirtualKey key, VirtualKeyModifiers mods, Action act)
    {
        var a = new KeyboardAccelerator { Key = key, Modifiers = mods };
        a.Invoked += (_, e) => { act(); e.Handled = true; };
        Root.KeyboardAccelerators.Add(a);
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        var demo = Environment.GetEnvironmentVariable("NOTULIST_DEMO");     // alleen voor tests: "agenda.docx;vorig_verslag.docx"
        if (!string.IsNullOrEmpty(demo))
        {
            var p = demo.Split(';');
            await LoadDoc("agenda", p[0]);
            if (p.Length > 1) await LoadDoc("vorig_verslag", p[1]);
            foreach (var cb in _present.Values.Take(2)) cb.IsChecked = true;
            AttendanceChanged();
            AgendaMark(0);
            AgendaMark(1);
        }
        // focus in het venster: zonder focus komen sneltoetsen (Ctrl+Shift+S, F8, F1) niet aan tot je eerst klikt
        TitleBox.Focus(FocusState.Programmatic);
        GuideOnFirstStart();
        if (Keys.Gemini is null && !Gemini.Fake &&
            await Ask("Geen Gemini API-sleutel", "Er is nog geen Gemini API-sleutel ingesteld. Zonder sleutel werkt de transcriptie niet. " +
                      "Nu instellen?", "Instellingen openen", "Later"))
            await ShowSettings();
        await OfferRecovery();
        if (await UpdateCheck()) return;      // update wordt geïnstalleerd: Notulist sluit af
        await StartupCheck();
        if (Config.Damaged is { } bad)
            await Info("Instellingen onleesbaar", "Het bestand met de instellingen was beschadigd; Notulist start met de standaardinstellingen. " +
                       $"Een kopie van het beschadigde bestand staat in:\n{bad}");
        else if (Config.Frozen)
            await Info("Instellingen onleesbaar", "Het bestand met de instellingen is beschadigd en kon niet apart gezet worden. Notulist start " +
                       $"met de standaardinstellingen en bewaart tot een herstart geen wijzigingen, zodat het origineel niet verloren gaat:\n{Config.Path}");
        await RetentionCleanup();
        // deze versie start goed: de terugvaloptie mag weg, maar pas na een minuut (install.ps1 kijkt de eerste 10 s na
        // of de nieuwe versie blijft draaien, en zet anders de vorige terug)
        _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromMinutes(1)); Updater.CleanupPrevious(); });
    }

    // ------------------------------------------------------------------ updates
    /// <summary>
    /// Nieuwere release op GitHub? Dan vragen of die mag worden geïnstalleerd (Updater). Alleen als er niets loopt;
    /// anders een melding in de statusregel en de vraag bij de volgende start. true = Notulist sluit af voor de update.
    /// </summary>
    async Task<bool> UpdateCheck()
    {
        if (Gemini.Fake && Environment.GetEnvironmentVariable("NOTULIST_UPDATE_FEED") is null) return false;
        if (!Updater.CanUpdate) return false;
        Updater.Release? r;
        try { r = await Updater.CheckAsync(); }
        catch (Exception e)
        {
            Log.Write("update zoeken mislukt: " + e.Message);
            return false;
        }
        if (r is null)
        {
            Log.Write($"update: {Updater.Current} is de nieuwste versie");
            return false;
        }
        Log.Write($"update: {r.Tag} beschikbaar (nu {Updater.Current})");
        if (Config.Str("skip_version") == r.Tag) return false;
        if (_recording || _meeting is not null)
        {
            SetStatus($"Notulist {r.Version} is beschikbaar; je krijgt de vraag bij de volgende start.");
            return false;
        }
        var notes = r.Notes.Replace("\r", "").Trim();
        if (notes.Length > 700) notes = notes[..700] + "…";
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = $"Notulist {r.Version} is beschikbaar",
            Content = new ScrollViewer
            {
                MaxHeight = 420,
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"Je hebt nu versie {Updater.Current}.\n\n{notes}\n\nNu installeren? Notulist sluit even af, " +
                           "installeert de nieuwe versie en start daarna opnieuw. Je vergaderingen, instellingen en sleutels blijven.",
                },
            },
            PrimaryButtonText = "Installeren", SecondaryButtonText = "Deze versie overslaan", CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Primary,
        };
        ContentDialogResult res;
        try { res = await d.ShowAsync(); }
        catch (Exception e)
        {
            Log.Write("update: vraag niet getoond: " + e.Message);
            return false;
        }
        if (res == ContentDialogResult.Secondary)
        {
            Config.Set("skip_version", r.Tag);
            Log.Write($"update: {r.Tag} overgeslagen");
            return false;
        }
        if (res != ContentDialogResult.Primary) return false;
        try
        {
            var progress = new Progress<double>(f => SetStatus($"Update downloaden… {f:P0}"));
            var script = await Updater.DownloadAsync(r, progress);
            // tijdens het downloaden kan er een vergadering begonnen zijn: dan niet afsluiten
            if (_recording || _meeting is not null)
            {
                Log.Write("update: uitgesteld, er werd intussen een vergadering gestart");
                SetStatus($"Notulist {r.Version} is gedownload; je krijgt de vraag opnieuw bij de volgende start.");
                return false;
            }
            Updater.StartInstall(script);
        }
        catch (Exception e)
        {
            Log.Write("update mislukt: " + e.Message);
            await Info("Update mislukt", "De nieuwe versie kon niet worden geïnstalleerd:\n" + e.Message +
                                         "\n\nJe kunt verder met de huidige versie.");
            SetStatus("Klaar om te starten");
            return false;
        }
        Close();
        return true;
    }

    // ------------------------------------------------------------------ controle bij opstart
    /// <summary>
    /// Sleutel, gekozen modellen en een echte proeftranscriptie nakijken (Health.Run, op de achtergrond). Is een gekozen
    /// model verdwenen, dan kan de gebruiker meteen terug naar het standaardmodel.
    /// </summary>
    async Task StartupCheck()
    {
        if (Gemini.Fake || Keys.Gemini is null) return;
        Health.Report r;
        try { r = await Task.Run(() => Health.Run()); }
        catch (Exception e)
        {
            Log.Write("controle bij opstart mislukt: " + e.Message);
            return;
        }
        bool idle = !_recording && _meeting is null;
        if (r.Offline)
        {
            if (idle) SetStatus("⚠ Controle bij opstart: Gemini is niet bereikbaar. Kijk de internetverbinding na.");
            return;
        }
        if (r.Problems.Count == 0)
        {
            if (idle) SetStatus("✓ Controle bij opstart in orde: sleutel, modellen en proeftranscriptie");
            return;
        }
        var fixable = r.Problems.Where(p => p.ConfigKey != null).ToList();
        var text = string.Join("\n\n", r.Problems.Select(p => "• " + p.Text)) +
                   "\n\nZonder oplossing kan de transcriptie of de samenvatting mislukken.";
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Controle bij opstart",
            Content = new ScrollViewer { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, MaxHeight = 420 },
            PrimaryButtonText = fixable.Count > 0 ? "Voorgesteld model gebruiken" : "",
            SecondaryButtonText = "Instellingen openen", CloseButtonText = "Later",
            DefaultButton = fixable.Count > 0 ? ContentDialogButton.Primary : ContentDialogButton.Secondary,
        };
        ContentDialogResult res;
        try { res = await d.ShowAsync(); }
        catch (Exception e)       // er stond al een ander dialoogvenster open
        {
            Log.Write("controle bij opstart: melding niet getoond: " + e.Message);
            SetStatus("⚠ Controle bij opstart: " + r.Problems[0].Text);
            return;
        }
        if (res == ContentDialogResult.Primary)
        {
            // de genoemde instelling, en elke andere Gemini-instelling met hetzelfde kapotte model, krijgt het voorgestelde model
            var changes = new Dictionary<string, string>();
            foreach (var p in fixable.Where(p => p.Replacement != null))
            {
                changes[p.ConfigKey!] = p.Replacement!;
                if (p.Model != null)
                    foreach (var k in Health.GeminiRoles.Select(r => r.Key).Where(k => Config.Str(k) == p.Model))
                        changes.TryAdd(k, p.Replacement!);
            }
            foreach (var (k, model) in changes)
            {
                Log.Write($"controle: {k} van {Config.Str(k)} naar {model}");
                Config.Set(k, model);
            }
            SetStatus("✓ Model ingesteld: " + string.Join(", ", changes.Values.Distinct()) + ". Het wordt bij de volgende start opnieuw gecontroleerd.");
            UpdatePrepSummary();
        }
        else if (res == ContentDialogResult.Secondary) await ShowSettings();
        else SetStatus("⚠ Controle bij opstart: " + r.Problems[0].Text);
    }

    // ------------------------------------------------------------------ herstel na een crash
    async Task OfferRecovery()
    {
        List<(string Dir, string Title, DateTime Created, double Seconds)> open;
        try { open = Meeting.FindUnfinished(); }
        catch (Exception e)
        {
            Log.Write("herstel zoeken: " + e.Message);
            return;
        }
        foreach (var u in open.Take(3))
        {
            var d = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = "Vergadering niet afgerond",
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"De opname van \"{u.Title}\" ({u.Created:dd-MM-yyyy HH:mm}) werd niet gestopt: Notulist of de computer " +
                           $"viel uit, of ging in slaapstand. {Util.FmtT(u.Seconds)} opname is bewaard.\n\n" +
                           "Verder opnemen: de opname loopt verder in dezelfde vergadering.\n" +
                           "Stoppen en verwerken: transcriptie en verslag maken van wat er is.\n" +
                           "Laten staan: niets doen; je kunt ze later openen via Vergadering openen.",
                },
                PrimaryButtonText = "Verder opnemen", SecondaryButtonText = "Stoppen en verwerken", CloseButtonText = "Laten staan",
                DefaultButton = ContentDialogButton.Primary,
            };
            var r = await d.ShowAsync();
            if (r == ContentDialogResult.None)
            {
                try { Meeting.Open(u.Dir).MarkStopped(); } catch (Exception e) { Log.Write("herstel: " + e.Message); }
                continue;
            }
            Meeting m;
            try { m = Meeting.Open(u.Dir, resume: true); }
            catch (Exception e)
            {
                await Info("Notulist", "Kon de vergadering niet openen:\n" + e.Message);
                continue;
            }
            LoadMeetingIntoUi(m, resume: true);
            if (r == ContentDialogResult.Secondary)
            {
                _stopped = true;
                UpdateButtons();
                _meeting!.Finalize(OutputKind);
            }
            else SetStatus("✓ Vergadering hersteld: klik Verder opnemen");
            return;
        }
    }

    // ------------------------------------------------------------------ bestaande vergadering openen
    void OpenMeetingMenu_Opening(object sender, object e)
    {
        OpenMeetingMenu.Items.Clear();
        List<(string Dir, string Title)> recent;
        try { recent = Meeting.Recent(15); }
        catch { recent = new(); }
        foreach (var (dir, title) in recent)
        {
            var date = Path.GetFileName(dir) is { Length: >= 15 } n && DateTime.TryParseExact(n[..15], "yyyy-MM-dd HHmm",
                null, System.Globalization.DateTimeStyles.None, out var dt) ? dt.ToString("dd-MM-yyyy  ") : "";
            var it = new MenuFlyoutItem { Text = date + title };
            var d = dir;
            it.Click += async (_, _) => await OpenMeeting(d);
            OpenMeetingMenu.Items.Add(it);
        }
        if (recent.Count == 0) OpenMeetingMenu.Items.Add(new MenuFlyoutItem { Text = "(nog geen vergaderingen)", IsEnabled = false });
        OpenMeetingMenu.Items.Add(new MenuFlyoutSeparator());
        var other = new MenuFlyoutItem { Text = "Andere map…", Icon = new FontIcon { Glyph = "" } };
        other.Click += async (_, _) =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var f = await picker.PickSingleFolderAsync();
            if (f != null) await OpenMeeting(f.Path);
        };
        OpenMeetingMenu.Items.Add(other);
    }

    async Task OpenMeeting(string dir)
    {
        if (_recording)
        {
            await Info("Notulist", "Stop eerst de lopende opname.");
            return;
        }
        if (_meeting is { Busy: true } && !await Ask("Notulist", "De verwerking loopt nog. Toch een andere vergadering openen?"))
            return;
        if (_meeting != null && !_stopped && _meeting.Snapshot().Chunks.Count > 0 &&
            !await Ask("Notulist", "De huidige vergadering is nog niet verwerkt. Toch een andere openen? (Ze blijft bewaard.)"))
            return;
        // eerst nakijken zonder iets te wijzigen, dan de huidige vergadering veilig verlaten, en pas dan de andere openen:
        // Meeting.Open wijzigt de vergadering (bv. een onderbroken opname wordt "gestopt", dan geen herstel meer)
        if (!File.Exists(Path.Combine(dir, "info.json")))
        {
            await Info("Notulist", "Kon de vergadering niet openen:\nin deze map staat geen Notulist-vergadering (info.json ontbreekt).");
            return;
        }
        if (!await LeaveMeeting()) return;
        try
        {
            var m = Meeting.Open(dir);
            LoadMeetingIntoUi(m, resume: false);
            SetStatus($"Geopend: {m.Title}");
        }
        catch (Exception e)
        {
            LeaveFinishedMeeting();               // de vorige is al gesloten: een lege, nieuwe vergadering tonen
            await Info("Notulist", "Kon de vergadering niet openen:\n" + e.Message);
        }
    }

    /// <summary>Een geopende of herstelde vergadering in het venster zetten.</summary>
    void LoadMeetingIntoUi(Meeting m, bool resume)
    {
        _notesError = null;                         // een fout van de vorige vergadering niet verbergen bij deze
        SaveActionsNow();
        _player.Stop();
        _loading = true;
        try
        {
            if (m.Series != "" && Series.Exists(m.Series) && Series.Current != m.Series)
            {
                // lukt het bewaren niet, dan meldt SaveFailed dat; de lijst toont dan de reeks die echt geldt
                Series.SetCurrent(m.Series);
                LoadSeriesList();
                LoadScoped();
            }
            if (_meeting != null && !ReferenceEquals(_meeting, m)) _meeting.Close();
            _meeting = m;
            TitleBox.Text = m.Title;
            if (m.OwnName != "") OwnNameBox.Text = m.OwnName;
            MergePeople(Util.Names(m.Participants), m.Absent);
            var present = Util.Names(m.Participants);
            foreach (var (n, cb) in _present) cb.IsChecked = present.Contains(n);
            GlossaryBox.Text = m.Glossary;
            NotesBox.Text = m.Notes;
            _notesSaved = m.Notes;
            _docs.Clear();
            foreach (var (k, v) in m.Docs) _docs[k] = ("uit de vergadering", v);
            foreach (var k in new[] { "agenda", "vorig_verslag", "sjabloon" }) DocUi(k);
            SetAgendaText(_docs.TryGetValue("agenda", out var ag) ? ag.Text : null);
            var marks = m.AgendaMarks;
            // laatst aangeduide punt; de naam kan van voor een hoofd-/subpunt-wijziging zijn ("3. Beslissingen" werd
            // "2. Status › 3. Beslissingen"), dan op de tekst van het punt zelf zoeken
            var last = marks.Count > 0 ? marks[^1].Item : null;
            var hit = last is null ? null : _agendaAll.FirstOrDefault(a => a.Label == last)
                ?? _agendaAll.FirstOrDefault(a => a.Text == (last.Contains(" › ") ? last[(last.LastIndexOf(" › ") + 3)..] : last));
            if (hit is { Level: > 0 } && AgendaSubCheck.IsChecked != true)
            {
                AgendaSubCheck.IsChecked = true;   // laatst aangeduid subpunt: toon de subpunten
                ApplyAgendaLevels();
            }
            _agendaCurrent = hit is null ? null : _agendaShown.FindIndex(a => ReferenceEquals(a, hit)) is int ix and >= 0 ? ix : null;
            _agendaPending = new();
            RenderAgenda();
            _actions = m.GetActions();
            _actionsSeen = -1;
            foreach (var v in new[] { TranscriptView, SummaryView, ReportView }) v.Blocks.Clear();
            _shownDocs.Clear();
            _seenVersion = -1;
            _failed = 0;
            SetFinal(FinalHint);
            var (seq, samples) = m.Position();
            TimerText.Text = Util.FmtT(samples / (double)Util.SR);
            if (resume)
            {
                _chunker = new Chunker(m.AddChunk, startSeq: seq, startSamples: samples);
                _stopped = false;
                Tabs.SelectedItem = TabLive;
            }
            else
            {
                _chunker = null;
                _stopped = true;
                Tabs.SelectedItem = m.Outputs.ContainsKey("verslag") ? TabReport : m.Outputs.ContainsKey("samenvatting") ? TabSummary : TabTranscript;
            }
        }
        finally { _loading = false; }
        RebuildVoiceButtons();
        UpdatePrepSummary();
        RebuildActions();
        if (!resume) ShowOutputs();
        UpdateTick();
        UpdateButtons();
    }

    // ------------------------------------------------------------------ dialogen en meldingen
    async Task<bool> Ask(string title, string text, string yes = "Ja", string no = "Nee")
    {
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = yes, CloseButtonText = no, DefaultButton = ContentDialogButton.Primary,
        };
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }

    async Task Info(string title, string text)
    {
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK", DefaultButton = ContentDialogButton.Close,
        };
        await d.ShowAsync();
    }

    static string Kind(string msg) =>
        msg.StartsWith('⚠') ? "warn" : msg.StartsWith('●') || msg.StartsWith("🎙") ? "rec" :
        msg.StartsWith('⏸') ? "pause" : msg.StartsWith('✓') ? "ok" : "plain";

    void SetStatus(string msg)
    {
        if (StatusText.Text == msg && StatusBorder.Tag is not null) return;
        StatusBorder.Tag = true;
        StatusText.Text = msg;
        var k = Kind(msg);
        StatusBorder.Background = k switch
        {
            "warn" => WarnBg, "rec" => RecSoft, "pause" => PauseBg, _ => new SolidColorBrush(Colors.Transparent),
        };
        StatusText.Foreground = k switch
        {
            "warn" => WarnFg, "rec" => Rec, "ok" => OkFg, "pause" => Res("TextFillColorPrimaryBrush"),
            _ => Res("TextFillColorSecondaryBrush"),
        };
        StatusText.FontWeight = k is "warn" or "rec" ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    void SetFinal(string msg, bool busy = false)
    {
        FinalText.Text = msg;
        var k = Kind(msg);
        FinalText.Foreground = k switch { "warn" => WarnFg, "ok" => OkFg, _ => Res("TextFillColorSecondaryBrush") };
        BusyRing.IsActive = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ vergaderreeksen
    const string NoSeries = "Geen reeks";

    void LoadSeriesList()
    {
        var was = _loading;
        _loading = true;
        var items = new List<string> { NoSeries };
        items.AddRange(Series.Names());
        SeriesBox.ItemsSource = items;
        SeriesBox.SelectedIndex = Math.Max(0, items.IndexOf(Series.Current));
        _loading = was;
        LoadArchiveScope();
    }

    /// <summary>Deelnemers, niet verwacht, woordenlijst en samenvatting/verslag van de huidige reeks (of de algemene).</summary>
    void LoadScoped()
    {
        var was = _loading;
        _loading = true;
        _people.Clear();
        var pl = Series.List("people");
        if (pl.Count == 0 && Series.Current == "") pl = Util.Names(Config.Str("participants"));
        _people.AddRange(pl.Distinct());
        _notExpected.Clear();
        foreach (var n in Series.List("not_expected")) _notExpected.Add(n);
        GlossaryBox.Text = Series.Str("glossary");
        (Series.Str("output") == "verslag" ? OutReport : OutSummary).IsChecked = true;
        TitleBox.PlaceholderText = Series.Current != "" ? $"{Series.Current} {DateTime.Now:d MMMM yyyy}" : "bv. Teamoverleg november";
        _loading = was;
        RebuildAttendance();
    }

    /// <summary>Vorig verslag, sjabloon en open acties van de reeks klaarzetten voor de volgende vergadering.</summary>
    void ApplySeriesDocs()
    {
        var cur = Series.Current;
        // wat de vorige reeks automatisch klaarzette, weghalen
        foreach (var k in new[] { "vorig_verslag", "sjabloon" })
            if (_docs.TryGetValue(k, out var d) && d.Name.StartsWith("reeks: ")) { _docs.Remove(k); DocUi(k); }
        if (Series.LastReport(cur) is { } rep)
        {
            _docs["vorig_verslag"] = ("reeks: " + rep.Name, rep.Text);
            DocUi("vorig_verslag");
            var (present, absent) = Parse.Attendees(rep.Text);
            MergePeople(present, absent);
        }
        if (Series.Template(cur) is { } tpl)
        {
            _docs["sjabloon"] = ("reeks: " + tpl.Name, tpl.Text);
            DocUi("sjabloon");
        }
        _actions = Actions.CarryOver(Series.LastMeetingDir(cur));
        RebuildActions();
        UpdatePrepSummary();
    }

    async void SeriesBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SeriesBox.SelectedItem is not string s) return;
        var name = s == NoSeries ? "" : s;
        if (name == Series.Current) return;
        if (!SecureAudio(out var rescued))
        {
            // audio staat nog alleen in het geheugen: niet wisselen, anders raakt de vergadering (en de audio) uit beeld
            _loading = true;
            SeriesBox.SelectedItem = Series.Current == "" ? NoSeries : Series.Current;
            _loading = false;
            _ = Info("Notulist", "Een deel van de audio staat nog niet op schijf en kon ook niet elders veiliggesteld worden. " +
                                 "Maak ruimte vrij of controleer de map; daarna kun je van reeks wisselen.");
            return;
        }
        if (rescued != null) _ = Info("Audio veiliggesteld", rescued);
        // na een afgewerkte vergadering: andere reeks = nieuwe vergadering (de vorige blijft bewaard, zie Vergadering openen)
        // eerst de keuze bewaren: lukt dat niet, dan blijft alles bij de huidige reeks (anders toont de lijst een andere reeks
        // dan die een nieuwe vergadering krijgt)
        if (!Series.SetCurrent(name))
        {
            _loading = true;
            SeriesBox.SelectedItem = Series.Current == "" ? NoSeries : Series.Current;
            _loading = false;
            _ = Info("Reeks niet gewijzigd", $"De keuze kon niet bewaard worden ({Config.LastError}). Je blijft in " +
                                             (Series.Current == "" ? "geen reeks." : $"reeks {Series.Current}."));
            return;
        }
        if (UnsavedWork) await SaveWork();      // notities en acties van de afgewerkte vergadering eerst bewaren
        var fresh = LeaveFinishedMeeting();
        LoadScoped();
        ApplySeriesDocs();
        var open = _actions.Count(a => a.IsOpen);
        SetStatus((fresh ? "Nieuwe vergadering · " : "") +
                  (name == "" ? "Geen reeks: algemene deelnemers en woordenlijst"
                              : $"Reeks {name}" + (Series.LastMeetingDir(name) != null ? $": vorig verslag klaargezet, {open} open actie(s)" : ": nog geen vorige vergadering")));
    }

    /// <summary>
    /// Eén controle voor elke overgang naar een andere vergadering (nieuw, openen, reeks wisselen, bestand inlezen):
    /// audio die nog alleen in het geheugen staat, eerst op schijf zetten, of anders elders veiligstellen. Lukt geen van
    /// beide, dan false: de vergadering blijft open, er gaat niets verloren.
    /// </summary>
    bool SecureAudio(out string? note)
    {
        note = null;
        var m = _meeting;
        if (m is null || m.SaveUnsaved() == 0) return true;
        try
        {
            var dir = m.RescueUnsaved();
            note = $"Een deel van de audio kon niet in de map van de vergadering bewaard worden. Het is veiliggesteld in\n{dir}\n\n" +
                   "Zie LEESMIJ.txt in die map om het terug bij de vergadering te zetten.";
            return true;
        }
        catch (Exception e)
        {
            Log.Write("audio veiligstellen mislukt: " + e.Message);
            return false;
        }
    }

    /// <summary>De huidige vergadering verlaten (na <see cref="SecureAudio"/>) en haar live-verwerking stoppen.</summary>
    async Task<bool> LeaveMeeting()
    {
        if (_meeting is null) return true;
        string? note;
        while (!SecureAudio(out note))
        {
            var s = _meeting.Snapshot();
            if (!await Ask("Notulist", $"{s.Unsaved} stuk(ken) audio staan nog niet op schijf ({s.DiskError}) en konden ook niet elders " +
                                      "veiliggesteld worden.\n\nMaak ruimte vrij of controleer de map en probeer opnieuw. Tot dan blijft deze " +
                                      "vergadering open, zodat de audio niet verloren gaat.", "Opnieuw proberen", "Annuleren"))
                return false;
        }
        if (note != null) await Info("Audio veiliggesteld", note);
        // notities (anders pas elke ± 2 s bewaard) en gewijzigde acties wegschrijven vóór de vergadering uit beeld gaat
        await SaveWork();
        _meeting.Close();
        return true;
    }

    /// <summary>Reeks wisselen mag zonder vergadering, of na een afgewerkte vergadering die niet meer verwerkt wordt.</summary>
    bool CanSwitchSeries => _meeting is null || (_stopped && !_recording && !_meeting.Busy);

    /// <summary>Is er een afgewerkte vergadering geladen, begin dan een nieuwe. Geeft true als dat gebeurde.</summary>
    bool LeaveFinishedMeeting()
    {
        if (_meeting is null) return false;
        if (!SecureAudio(out _))
        {
            SetStatus("⚠ Audio staat nog niet op schijf; de vergadering blijft open tot dat opgelost is");
            return false;
        }
        ResetForNewMeeting();
        return true;
    }

    void SeriesMenu_Opening(object sender, object e)
    {
        SeriesMenu.Items.Clear();
        var cur = Series.Current;
        void Add(string text, string glyph, Func<Task> act, bool enabled = true)
        {
            var it = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            it.Click += async (_, _) => await act();
            SeriesMenu.Items.Add(it);
        }
        var free = CanSwitchSeries;
        Add("Nieuwe reeks…", "", NewSeries, free);
        Add(cur != "" ? $"Reeks \"{cur}\" hernoemen…" : "Reeks hernoemen…", "", RenameSeries, free && cur != "");
        Add(cur != "" ? $"Reeks \"{cur}\" verwijderen" : "Reeks verwijderen", "", DeleteSeries, free && cur != "");
        Add($"Opnames bewaren: {RetentionLabel(Archive.RetentionDays(cur)).ToLowerInvariant()}…", "\uE74D", EditRetention);
        if (cur != "")
        {
            void Toggle(string text, string key)
            {
                var it = new ToggleMenuFlyoutItem { Text = text, IsChecked = Series.Bool(key, cur), IsEnabled = free };
                it.Click += (_, _) =>
                {
                    if (!Series.Set(cur, key, it.IsChecked)) SetStatus("⚠ Keuze van de reeks niet bewaard");
                    else Log.Write($"reeks \"{cur}\": {key} = {it.IsChecked}");
                };
                SeriesMenu.Items.Add(it);
            }
            Toggle("Live-transcriptie in deze reeks", "live_transcription");
            Toggle("Assistent meteen aan in deze reeks", "assistant_on");
        }
        SeriesMenu.Items.Add(new MenuFlyoutSeparator());
        Add("Laatste vergadering van de reeks openen", "",
            async () => { if (Series.LastMeetingDir(cur) is string d) await OpenMeeting(d); }, cur != "" && Series.LastMeetingDir(cur) != null);
        if (!free)
            SeriesMenu.Items.Add(new MenuFlyoutItem { Text = "(reeks wijzigen kan na het verwerken)", IsEnabled = false });
    }

    async Task<string?> AskName(string title, string start = "")
    {
        var box = new TextBox { Text = start, PlaceholderText = "bv. Teamoverleg, Kerkraad, Bestuur", Width = 320 };
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = title, Content = box, PrimaryButtonText = "OK", CloseButtonText = "Annuleren",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        if (await d.ShowAsync() != ContentDialogResult.Primary) return null;
        var n = box.Text.Trim();
        if (n == "" || n == NoSeries) return null;
        if (Series.Exists(n) && n != start)
        {
            await Info("Notulist", $"Er is al een reeks \"{n}\".");
            return null;
        }
        return n;
    }

    async Task NewSeries()
    {
        if (await AskName("Nieuwe vergaderreeks") is not string n) return;
        if (!await LeaveMeeting()) return;      // audio die nog niet op schijf staat eerst veiligstellen
        LeaveFinishedMeeting();
        if (!Series.Create(n, Series.Current))   // begint met de huidige deelnemers, woordenlijst en keuze
        {
            await Info("Reeks niet gemaakt", "De reeks kon niet bewaard worden" + (Config.LastError is { } why ? $" ({why})" : "") + ".");
            return;
        }
        if (!Series.SetCurrent(n))
            await Info("Reeks gemaakt, niet gekozen", $"De reeks {n} is gemaakt, maar kon niet als huidige reeks bewaard worden ({Config.LastError}). " +
                       "Kies ze later in de lijst.");
        if (_docs.TryGetValue("sjabloon", out var t))
        {
            Series.Set(n, "sjabloon", t.Text);
            Series.Set(n, "sjabloon_naam", t.Name.Replace("reeks: ", ""));
        }
        LoadSeriesList();
        LoadScoped();
        ApplySeriesDocs();
        SetStatus($"✓ Reeks {n} gemaakt met de huidige deelnemers en woordenlijst");
    }

    async Task RenameSeries()
    {
        var cur = Series.Current;
        if (cur == "" || await AskName("Reeks hernoemen", cur) is not string n || n == cur) return;
        if (Series.Rename(cur, n) is not { } failed)
        {
            await Info("Reeks niet hernoemd", $"De reeks \"{cur}\" kon niet hernoemd worden" +
                       (Config.LastError is { } why ? $" ({why})" : " (die naam bestaat al)") + ". Er is niets gewijzigd.");
            return;
        }
        LoadSeriesList();
        LoadScoped();
        // vergaderingen die hun oude reeksnaam hielden: zichtbaar melden en opnieuw laten proberen (hun opnames blijven
        // intussen bewaard, want de oude reeks bestaat niet meer)
        while (failed.Count > 0)
        {
            var names = string.Join("\n", failed.Take(8).Select(d => "• " + Path.GetFileName(d))) + (failed.Count > 8 ? $"\n… en {failed.Count - 8} meer" : "");
            if (!await Ask("Niet alle vergaderingen aangepast",
                           $"{failed.Count} vergadering(en) staan nog onder de oude naam \"{cur}\" (het bestand info.json kon niet " +
                           $"geschreven worden, bv. omdat het open staat of alleen-lezen is):\n\n{names}\n\nZe ontbreken onder \"{n}\" in het archief; " +
                           "hun opnames blijven bewaard. Los het op en probeer opnieuw.", "Opnieuw proberen", "Later"))
            {
                SetStatus($"⚠ Reeks hernoemd naar {n}, maar {failed.Count} vergadering(en) staan nog onder \"{cur}\"");
                return;
            }
            failed = await Task.Run(() => Archive.RenameSeries(cur, n).Failed);
        }
        SetStatus($"✓ Reeks hernoemd naar {n}");
    }

    async Task DeleteSeries()
    {
        var cur = Series.Current;
        if (cur == "" || !await Ask("Reeks verwijderen?", $"De reeks \"{cur}\" verwijderen? Deelnemers, woordenlijst en sjabloon van deze reeks " +
                                    "gaan verloren; de vergaderingen zelf blijven bewaard.", "Verwijderen", "Annuleren"))
            return;
        if (!await LeaveMeeting()) return;      // audio die nog niet op schijf staat eerst veiligstellen
        LeaveFinishedMeeting();
        if (!Series.Delete(cur))
        {
            await Info("Reeks niet verwijderd", "De reeks kon niet verwijderd worden" + (Config.LastError is { } why ? $" ({why})" : "") + ".");
            return;
        }
        LoadSeriesList();
        LoadScoped();
        ApplySeriesDocs();
        SetStatus($"Reeks {cur} verwijderd");
    }

    // ------------------------------------------------------------------ voorbereiding
    void PrepExpander_Changed(Expander sender, object args) => UpdatePrepSummary();

    void UpdatePrepSummary()
    {
        if (PrepSummary is null || OutReport is null) return;          // tijdens het opbouwen van het venster
        if (PrepExpander.IsExpanded)
        {
            PrepSummary.Text = "";
            return;
        }
        var parts = new List<string>();
        if (Series.Current != "") parts.Add("reeks " + Series.Current);
        parts.Add($"{PresentList().Count} aanwezig");
        var ne = _people.Count(n => _notExpected.Contains(n) && !PresentList().Contains(n));
        if (ne > 0) parts.Add($"{ne} niet verwacht");
        if (_docs.TryGetValue("agenda", out var a)) parts.Add("agenda: " + a.Name);
        if (_docs.TryGetValue("vorig_verslag", out var v)) parts.Add("vorig verslag: " + v.Name);
        if (_docs.ContainsKey("sjabloon")) parts.Add("sjabloon");
        if (_actions.Count(a => a.IsOpen) is int oa and > 0) parts.Add($"{oa} open actie(s)");
        parts.Add("na afloop: " + (OutReport.IsChecked == true ? "verslag" : "samenvatting") +
                  (WriterClaude.IsChecked == true ? " (Claude)" : WriterOpenAI.IsChecked == true ? " (ChatGPT)" : " (Gemini)"));
        PrepSummary.Text = string.Join(", ", parts);
    }

    string OutputKind => OutReport.IsChecked == true ? "verslag" : "samenvatting";

    void Output_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Series.SetScoped("output", OutputKind);
        UpdatePrepSummary();
    }

    async void Writer_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var w = WriterClaude.IsChecked == true ? "claude" : WriterOpenAI.IsChecked == true ? "openai" : "gemini";
        var name = w == "openai" ? "ChatGPT" : "Claude";
        if (w != "gemini" && !Gemini.Fake && Writer.Unavailable(w) is string reason)
        {
            _loading = true;
            WriterGemini.IsChecked = true;
            _loading = false;
            w = "gemini";
            await Info(name + " niet beschikbaar", reason + "\n\nGemini blijft de samenvatting en het verslag schrijven.");
        }
        if (!Config.Set("writer", w))
        {
            // niet bewaard: de knoppen terug op de schrijver die echt gebruikt wordt (anders gaat de tekst naar een andere
            // dienst dan de gebruiker ziet)
            _loading = true;
            WriterClaude.IsChecked = Writer.IsClaude;
            WriterOpenAI.IsChecked = Writer.IsOpenAI;
            WriterGemini.IsChecked = !Writer.IsClaude && !Writer.IsOpenAI;
            _loading = false;
            await Info("Keuze niet bewaard", $"De keuze kon niet bewaard worden ({Config.LastError}). {Writer.Name} blijft de samenvatting en het verslag schrijven.");
            return;
        }
        SetStatus($"Samenvatting en verslag worden geschreven door {Writer.Label}");
        UpdatePrepSummary();
    }

    void GlossaryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var g = GlossaryBox.Text.Replace("\r\n", "\n").Replace('\r', '\n');   // WinUI-tekstvak gebruikt \r
        Series.SetScoped("glossary", g);
        if (_meeting != null && !_meeting.Busy) _meeting.Glossary = g;
    }

    // aanwezigheid
    List<string> PresentList() => _people.Where(n => _present.TryGetValue(n, out var cb) && cb.IsChecked == true).ToList();
    List<string> AbsentList() => _people.Except(PresentList()).Where(n => !_notExpected.Contains(n)).ToList();

    // Niet verwacht: blijft in de lijst (met stemvoorbeeld), maar staat niet bij aanwezig of afwezig en komt dus niet in
    // het verslag. Wordt bewaard tot je het omdraait (rechtsklik), want dezelfde lijst dient voor verschillende vergaderingen.
    readonly HashSet<string> _notExpected = new();

    void SetNotExpected(string name, bool on)
    {
        if (on)
        {
            _notExpected.Add(name);
            if (_present.TryGetValue(name, out var cb)) cb.IsChecked = false;
        }
        else _notExpected.Remove(name);
        Series.SetScoped("not_expected", _people.Where(_notExpected.Contains));
        RebuildAttendance();
        SetStatus(on ? $"{name}: niet verwacht (komt niet in het verslag)" : $"{name}: weer verwacht");
    }
    string ParticipantsText() => string.Join("\n", PresentList());

    void RebuildAttendance()
    {
        var old = _present.ToDictionary(kv => kv.Key, kv => kv.Value.IsChecked == true);
        AttendanceGrid.Children.Clear();
        _present.Clear();
        AttendanceEmpty.Visibility = _people.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var n in _people)
        {
            var nm = n;
            var cb = new CheckBox { Content = n, IsChecked = old.GetValueOrDefault(n), MinWidth = 0 };
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true && _notExpected.Contains(nm)) SetNotExpected(nm, false);   // toch aanwezig
                else AttendanceChanged();
            };
            var menu = new MenuFlyout();
            var neItem = new ToggleMenuFlyoutItem { Text = "Niet verwacht (niet in het verslag)",IsChecked = _notExpected.Contains(n) };
            neItem.Click += (_, _) => SetNotExpected(nm, neItem.IsChecked);
            menu.Items.Add(neItem);
            menu.Items.Add(new MenuFlyoutSeparator());
            if (_notExpected.Contains(n))
            {
                cb.Opacity = 0.45;
                ToolTipService.SetToolTip(cb, $"{n} wordt niet verwacht: niet bij aanwezig of afwezig in het verslag. Rechtsklik om dat te wijzigen.");
            }
            var item = new MenuFlyoutItem { Text = $"{n} uit de lijst verwijderen", Icon = new FontIcon { Glyph = "" } };
            var name = n;
            item.Click += (_, _) => RemovePerson(name);
            menu.Items.Add(item);
            cb.ContextFlyout = menu;
            _present[n] = cb;
            AttendanceGrid.Children.Add(cb);
        }
        AttendanceChanged();
    }

    void AddPerson_Click(object sender, RoutedEventArgs e) => AddPerson(AddPersonBox.Text);

    void AddPersonBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            AddPerson(AddPersonBox.Text);
            e.Handled = true;
        }
    }

    void AddPerson(string raw)
    {
        var name = raw.Trim();
        if (name == "") return;
        if (!_people.Contains(name))
        {
            _people.Add(name);
            Series.SetScoped("people", _people);
        }
        RebuildAttendance();
        _present[name].IsChecked = true;
        AddPersonBox.Text = "";
        AttendanceChanged();
    }

    void RemovePerson(string name)
    {
        if (_people.Remove(name))
        {
            Series.SetScoped("people", _people);
            RebuildAttendance();
        }
    }

    void AttendanceChanged()
    {
        if (_meeting != null && !_meeting.Busy && !_loading)
            try { _meeting.SetAttendance(PresentList(), AbsentList()); }
            catch (Exception e) { Log.Write("aanwezigen bewaren: " + e.Message); SetStatus("⚠ Aanwezigen niet bewaard: " + e.Message); }
        RebuildVoiceButtons();
        UpdatePrepSummary();
    }

    List<string> MergePeople(List<string> present, List<string> absent)
    {
        var added = present.Concat(absent).Where(n => !_people.Contains(n)).ToList();
        if (added.Count > 0)
        {
            _people.AddRange(added);
            Series.SetScoped("people", _people);
            RebuildAttendance();
        }
        return added;
    }

    // documenten
    async void PickDoc_Click(object sender, RoutedEventArgs e)
    {
        var kind = (string)((Button)sender).Tag;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var ext in kind == "agenda" ? new[] { ".docx", ".pptx", ".txt", ".md" } : new[] { ".docx", ".txt", ".md" })
            picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var f = await picker.PickSingleFileAsync();
        if (f != null) await LoadDoc(kind, f.Path);
    }

    async Task LoadDoc(string kind, string path)
    {
        string text;
        try { text = DocxIO.ReadDocument(path); }
        catch (Exception ex)
        {
            await Info("Notulist", "Kon het bestand niet lezen:\n" + ex.Message);
            return;
        }
        if (text.Trim() == "") await Info("Notulist", "Het document lijkt leeg.");
        // eerst bij de open vergadering bewaren; lukt dat niet, dan verandert er niets (de UI mag niet doen alsof)
        if (!await SetMeetingDoc(kind, text)) return;
        _docs[kind] = (Path.GetFileName(path), text);
        DocUi(kind);
        if (kind == "sjabloon")
        {
            if (Series.Current is { Length: > 0 } cur)
            {
                if (!Series.Set(cur, "sjabloon", text) || !Series.Set(cur, "sjabloon_naam", Path.GetFileName(path)))
                {
                    SetStatus("⚠ Sjabloon gebruikt voor deze vergadering, maar niet onthouden voor " + cur + ": " + Config.LastError);
                    return;
                }
            }
            SetStatus("Sjabloon: het verslag volgt de opbouw en stijl van " + Path.GetFileName(path) +
                      (Series.Current != "" ? $" (onthouden voor {Series.Current})" : ""));
            return;
        }
        if (kind == "agenda")
        {
            _agendaCurrent = null;
            await DropAgendaOutline();   // eigen indeling hoorde bij de vorige agenda
            SetAgendaText(text);
            var main = _agendaAll.Count(a => a.Level == 0);
            var sub = _agendaAll.Count - main;
            SetStatus($"Agenda: {main} punten" + (sub == 0 ? "" : $" en {sub} subpunten" +
                      (AgendaSubCheck.IsChecked == true ? "" : _agendaAll.Count > AgendaMaxWithSub
                          ? " (lange agenda: alleen de hoofdpunten getoond; vink Subpunten aan om alles te zien)"
                          : " (vink Subpunten aan om ze te zien)")) + "; rechtsklik op een punt om het hoofd- of subpunt te maken");
            return;
        }
        var (present, absent) = Parse.Attendees(text);
        if (present.Count + absent.Count > 0)
        {
            var added = MergePeople(present, absent);
            SetStatus($"Deelnemers uit vorig verslag: {present.Count + absent.Count} namen" +
                      (added.Count > 0 ? $" ({added.Count} nieuw)" : "") + "; vink aan wie aanwezig is");
        }
        else if (Keys.Gemini != null)
        {
            SetStatus("Deelnemers zoeken in het vorig verslag…");
            List<string> p = [], a = [];
            try { (p, a) = await Parse.AttendeesAi(text); }
            catch (Exception ex) { Log.Write("deelnemers zoeken: " + ex.Message); }
            MergePeople(p, a);
            SetStatus(p.Count + a.Count > 0 ? $"Deelnemers uit vorig verslag: {p.Count + a.Count} namen"
                                            : "Geen deelnemerslijst gevonden in het vorig verslag");
        }
    }

    async void ClearDoc_Click(object sender, RoutedEventArgs e)
    {
        var kind = (string)((Button)sender).Tag;
        if (!await SetMeetingDoc(kind, null)) return;
        _docs.Remove(kind);
        DocUi(kind);
        if (kind == "sjabloon" && Series.Current is { Length: > 0 } cur) Series.Set(cur, "sjabloon", null);
        if (kind == "agenda")
        {
            _agendaCurrent = null;
            await DropAgendaOutline();
            SetAgendaText(null);
        }
    }

    /// <summary>Eigen indeling van de agendapunten (document agenda_niveaus) wissen, bij een andere of geen agenda.</summary>
    async Task DropAgendaOutline()
    {
        if (!_docs.ContainsKey(AgendaOutlineDoc)) return;
        _docs.Remove(AgendaOutlineDoc);
        // lukt wissen niet, dan blijft het bestand staan; bij heropenen wordt het genegeerd omdat het niet bij de agenda past
        if (!await SetMeetingDoc(AgendaOutlineDoc, null)) SetStatus("⚠ Oude indeling van de agenda niet gewist; ze wordt genegeerd");
    }

    /// <summary>Document bij de open vergadering bewaren of wissen; bij een fout een melding en false.</summary>
    async Task<bool> SetMeetingDoc(string kind, string? text)
    {
        if (_meeting is null) return true;
        try { _meeting.SetDoc(kind, text); return true; }
        catch (Exception ex)
        {
            Log.Write($"document {kind} bewaren: " + ex.Message);
            await Info("Notulist", (text is null ? "Het document kon niet gewist worden; de vergadering houdt het." : "Het document kon niet bij deze vergadering bewaard worden; er is niets gewijzigd.") + "\n\n" + ex.Message);
            return false;
        }
    }

    void DocUi(string kind)
    {
        var (label, clear, pick) = kind switch
        {
            "agenda" => (AgendaFile, AgendaClear, AgendaPick),
            "sjabloon" => (TemplateFile, TemplateClear, TemplatePick),
            _ => (PrevFile, PrevClear, PrevPick),
        };
        if (_docs.TryGetValue(kind, out var d))
        {
            label.Text = d.Name;
            label.Foreground = Res("TextFillColorPrimaryBrush");
            label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            clear.Visibility = Visibility.Visible;
            pick.Content = "Ander…";
        }
        else
        {
            label.Text = "nog niet gekozen";
            label.Foreground = Res("TextFillColorTertiaryBrush");
            label.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            clear.Visibility = Visibility.Collapsed;
            pick.Content = "Kies…";
        }
        UpdatePrepSummary();
    }

    // stemvoorbeelden
    void VoicesCheck_Click(object sender, RoutedEventArgs e) => VoicesChanged();

    void VoicesChanged()
    {
        var on = VoicesCheck.IsChecked == true;
        if (!_loading) Config.Set("use_voices", on);
        if (_meeting != null) _meeting.UseVoices = on;
        VoiceBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        RebuildVoiceButtons();
    }

    void RebuildVoiceButtons()
    {
        if (VoiceBar.Visibility != Visibility.Visible) return;
        VoiceButtons.Children.Clear();
        var parts = PresentList();
        var known = Voices.Known(ParticipantsText());
        if (parts.Count == 0)
            VoiceButtons.Children.Add(new TextBlock { Text = "(vink eerst de aanwezigen aan)", VerticalAlignment = VerticalAlignment.Center });
        foreach (var n in parts)
        {
            var name = n;
            var b = new Button { Content = (known.ContainsKey(n) ? "✓ " : "🎙 ") + n };
            b.Click += (_, _) => CaptureVoice(name);
            var menu = new MenuFlyout();
            var del = new MenuFlyoutItem { Text = $"Stemvoorbeeld van {n} wissen" };
            del.Click += (_, _) =>
            {
                Voices.Delete(name);
                RebuildVoiceButtons();
                SetStatus($"Stemvoorbeeld van {name} gewist");
            };
            menu.Items.Add(del);
            b.ContextFlyout = menu;
            VoiceButtons.Children.Add(b);
        }
    }

    async void CaptureVoice(string name)
    {
        if (!(_recording && !_paused && _chunker != null))
        {
            await Info("Notulist", "Start eerst de opname. Klik dan op de naam terwijl die persoon spreekt.");
            return;
        }
        lock (_voiceLock)
            _voiceCapture = (name, new List<byte>(_chunker.RecentAudio(2.0)), VoiceSeconds * Util.SR * 2);
        SetStatus($"🎙 Stem van {name} opnemen… blijf even luisteren ({VoiceSeconds - 2} s)");
    }

    void FinishVoice(string name, byte[] pcm)
    {
        if (Util.Rms(pcm) < 0.004)
        {
            SetStatus($"⚠ Stemvoorbeeld van {name} was te stil; probeer opnieuw terwijl {name} spreekt");
            return;
        }
        Voices.Save(name, pcm);
        _meeting?.SaveInfo();
        RebuildVoiceButtons();
        SetStatus($"✓ Stem van {name} bewaard; volgende stukken herkennen {name}");
    }

    // ------------------------------------------------------------------ microfoons
    void LoadDevices()
    {
        try { _devices = Recorder.ListDevices(); }
        catch (Exception e)
        {
            _devices = new();
            SetStatus("⚠ Microfoons: " + e.Message);
        }
        var was = _loading;
        _loading = true;
        MicBox.ItemsSource = _devices.Select(d => d.Name).ToList();
        var want = Config.Str("mic");
        var idx = _devices.FindIndex(d => d.Name == want);
        MicBox.SelectedIndex = idx >= 0 ? idx : (_devices.Count > 0 ? 0 : -1);
        _loading = was;
    }

    void RefreshMics_Click(object sender, RoutedEventArgs e) => LoadDevices();

    void MicBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && MicBox.SelectedItem is string s) Config.Set("mic", s);
        if (MicTestBtn is null) return;
        ApplyMicProfile();
        if (!_loading && _micProfile is null && !_recording)
            SetStatus("Tip: test deze microfoon één keer met Testen; Notulist stemt de versterking er dan op af");
    }

    uint DeviceId() => MicBox.SelectedIndex >= 0 && MicBox.SelectedIndex < _devices.Count
        ? _devices[MicBox.SelectedIndex].Id : Recorder.WaveMapper;

    // ------------------------------------------------------------------ agenda
    /// <summary>Agenda (tekst van het document, of null) inlezen. Subpunten worden getoond volgens de bewaarde keuze,
    /// behalve bij een lange agenda: dan eerst alleen de hoofdpunten.</summary>
    void SetAgendaText(string? text)
    {
        _agendaCurrent = null;
        _agendaVersion++;   // een wijziging die nog aan het bewaren is, hoort bij de vorige agenda
        // eigen indeling van de notulist (rechtsklik › hoofdpunt/subpunt) gaat voor op wat uit het document gelezen werd
        _agendaAll = text is null ? new()
            : _docs.TryGetValue(AgendaOutlineDoc, out var o) && Parse.OutlineFor(text, o.Text) is { } own ? own
            : Parse.AgendaItems(text);
        var hasSub = _agendaAll.Any(a => a.Level > 0);
        AgendaSubCheck.IsEnabled = hasSub;
        AgendaSubCheck.IsChecked = hasSub && Config.Bool("agenda_subpoints") && _agendaAll.Count <= AgendaMaxWithSub;
        ApplyAgendaLevels();
    }

    /// <summary>Getoonde punten bijwerken; het huidige punt blijft aangeduid (of zijn hoofdpunt als subpunten wegvallen).
    /// <paramref name="keep"/>: het huidige punt zoals het nu in <see cref="_agendaAll"/> staat (na een niveauwijziging).</summary>
    void ApplyAgendaLevels(AgendaItem? keep = null)
    {
        var cur = keep ?? (_agendaCurrent is int c && c < _agendaShown.Count ? _agendaShown[c] : null);
        _agendaShown = AgendaSubCheck.IsChecked == true ? _agendaAll : _agendaAll.Where(a => a.Level == 0).ToList();
        _agendaItems = _agendaShown.Select(a => a.Label).ToList();
        if (cur != null)
        {
            var ix = _agendaShown.FindIndex(a => ReferenceEquals(a, cur));
            if (ix < 0) ix = _agendaShown.IndexOf(cur);
            if (ix < 0 && cur.Level > 0) ix = _agendaShown.FindIndex(a => a.Level == 0 && a.Text == cur.Parent);
            _agendaCurrent = ix >= 0 ? ix : null;
        }
        RenderAgenda();
    }

    const string AgendaOutlineDoc = "agenda_niveaus";
    int _agendaVersion;          // telt elke nieuwe agenda (SetAgendaText)
    bool _agendaLevelBusy;       // een hoofd-/subpuntwijziging wordt bewaard

    /// <summary>Rechtsklik (of menutoets) op een agendapunt: nu bespreken, hoofdpunt maken, subpunt maken.</summary>
    void AgendaList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        DependencyObject? d = e.OriginalSource as DependencyObject;
        while (d != null && d is not ListViewItem) d = VisualTreeHelper.GetParent(d);
        int i;
        if (d is ListViewItem hitItem) i = AgendaList.IndexFromContainer(hitItem);
        else i = AgendaList.SelectedIndex;   // menutoets of Shift+F10 op de lijst zelf: het geselecteerde punt
        if (i < 0 || i >= _agendaShown.Count) return;
        var lvi = AgendaList.ContainerFromIndex(i) as ListViewItem;
        e.Handled = true;
        AgendaList.SelectedIndex = i;
        var a = _agendaShown[i];
        var all = _agendaAll.FindIndex(x => ReferenceEquals(x, a));
        var prevMain = all > 0 ? _agendaAll.Take(all).LastOrDefault(x => x.Level == 0) : null;
        var menu = new MenuFlyout();
        var now = new MenuFlyoutItem { Text = "Nu bespreken", Icon = new SymbolIcon(Symbol.Play) };
        now.Click += (_, _) => AgendaMark(i);
        var up = new MenuFlyoutItem { Text = "Hoofdpunt maken", Icon = new FontIcon { Glyph = "" }, IsEnabled = a.Level > 0 && !_agendaLevelBusy };
        up.Click += async (_, _) => await ChangeAgendaLevelSafe(a, 0);
        var down = new MenuFlyoutItem
        {
            Text = prevMain != null && a.Level == 0 ? $"Subpunt maken van \"{(prevMain.Text.Length > 40 ? prevMain.Text[..39] + "…" : prevMain.Text)}\"" : "Subpunt maken",
            Icon = new FontIcon { Glyph = "" }, IsEnabled = a.Level == 0 && prevMain != null && !_agendaLevelBusy,
        };
        down.Click += async (_, _) => await ChangeAgendaLevelSafe(a, 1);
        menu.Items.Add(now);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(up);
        menu.Items.Add(down);
        FrameworkElement target = lvi is not null ? lvi : AgendaList;
        if (e.TryGetPosition(target, out var pt)) menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = pt });
        else menu.ShowAt(target);
    }

    async Task ChangeAgendaLevelSafe(AgendaItem a, int level)
    {
        if (_agendaLevelBusy) return;
        _agendaLevelBusy = true;
        try { await ChangeAgendaLevel(a, level); }
        catch (Exception ex)
        {
            Log.Write("agendapunt hoofd-/subpunt: " + ex);
            SetStatus("⚠ Agendapunt niet aangepast: " + ex.Message);
        }
        finally { _agendaLevelBusy = false; }
    }

    /// <summary>Agendapunt hoofdpunt (0) of subpunt (1) maken; de indeling wordt bij de vergadering bewaard en gaat naar de AI.</summary>
    async Task ChangeAgendaLevel(AgendaItem a, int level)
    {
        var ix = _agendaAll.FindIndex(x => ReferenceEquals(x, a));
        if (Parse.SetAgendaLevel(_agendaAll, ix, level) is not { } upd) return;
        var version = _agendaVersion;
        var meeting = _meeting;   // de indeling hoort bij deze vergadering (of bij geen, vóór de opname)
        var outline = Parse.AgendaOutline(upd);
        if (!await SetMeetingDoc(AgendaOutlineDoc, outline)) return;
        if (version != _agendaVersion || !ReferenceEquals(meeting, _meeting) || !_docs.ContainsKey("agenda"))
        {
            // intussen een andere agenda of vergadering: alleen terugdraaien bij dezelfde vergadering (een andere
            // vergadering heeft haar eigen indeling, en een niet passende indeling wordt bij het lezen genegeerd)
            if (meeting != null && ReferenceEquals(meeting, _meeting)) await SetMeetingDoc(AgendaOutlineDoc, null);
            return;
        }
        var curIx = _agendaCurrent is int c && c < _agendaShown.Count ? _agendaAll.FindIndex(x => ReferenceEquals(x, _agendaShown[c])) : -1;
        _docs[AgendaOutlineDoc] = ("eigen indeling", outline);
        _agendaAll = upd;
        AgendaSubCheck.IsEnabled = upd.Any(x => x.Level > 0);
        if (level == 1) AgendaSubCheck.IsChecked = true;   // anders verdwijnt het punt meteen uit beeld
        else if (!AgendaSubCheck.IsEnabled) AgendaSubCheck.IsChecked = false;
        ApplyAgendaLevels(curIx >= 0 ? upd[curIx] : null);
        if (curIx < 0) _agendaCurrent = null;
        var moved = upd[ix];
        var shown = _agendaShown.FindIndex(x => ReferenceEquals(x, moved));
        if (shown >= 0) { AgendaList.SelectedIndex = shown; AgendaList.ScrollIntoView(AgendaList.Items[shown]); }
        SetStatus(level == 0 ? $"\"{moved.Text}\" is nu een hoofdpunt" : $"\"{moved.Text}\" is nu een subpunt van \"{moved.Parent}\"");
    }

    void AgendaSubCheck_Click(object sender, RoutedEventArgs e)
    {
        var on = AgendaSubCheck.IsChecked == true;
        if (!Config.Set("agenda_subpoints", on)) SetStatus("⚠ Keuze voor subpunten niet bewaard: " + Config.LastError);
        ApplyAgendaLevels();
    }

    void RenderAgenda()
    {
        AgendaList.Items.Clear();
        if (_agendaItems.Count == 0)
        {
            AgendaList.Items.Add(new TextBlock
            {
                Text = "Kies een agenda bij Voorbereiding; de punten verschijnen dan hier.",
                Foreground = Res("TextFillColorTertiaryBrush"), TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false,
            });
            return;
        }
        for (int i = 0; i < _agendaItems.Count; i++)
        {
            bool cur = i == _agendaCurrent, done = _agendaCurrent is int c && i < c;
            var sub = i < _agendaShown.Count && _agendaShown[i].Level > 0;
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(sub ? 30 : 6, 1, 6, 1), CornerRadius = new CornerRadius(4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            if (cur) row.Background = CurrentBg;
            var mark = new TextBlock { Text = cur ? "▶" : done ? "✓" : "", Foreground = cur ? Render.AgendaBrush : Res("TextFillColorSecondaryBrush") };
            var txt = new TextBlock
            {
                Text = sub ? _agendaShown[i].Text : _agendaItems[i], TextWrapping = TextWrapping.Wrap, FontSize = sub ? 14 : 15,
                FontWeight = cur ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = cur ? CurrentFg : done ? Res("TextFillColorSecondaryBrush") : Res("TextFillColorPrimaryBrush"),
            };
            Grid.SetColumn(txt, 1);
            row.Children.Add(mark);
            row.Children.Add(txt);
            AgendaList.Items.Add(row);
        }
    }

    void AgendaList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => AgendaMarkSelected();
    void AgendaMarkSelected_Click(object sender, RoutedEventArgs e) => AgendaMarkSelected();
    void AgendaNext_Click(object sender, RoutedEventArgs e) => AgendaNext();

    void AgendaMarkSelected()
    {
        if (_agendaItems.Count > 0 && AgendaList.SelectedIndex >= 0) AgendaMark(AgendaList.SelectedIndex);
    }

    void AgendaNext()
    {
        if (_agendaItems.Count == 0) return;
        AgendaMark(_agendaCurrent is int c ? Math.Min(c + 1, _agendaItems.Count - 1) : 0);
    }

    void AgendaMark(int idx)
    {
        if (idx < 0 || idx >= _agendaItems.Count) return;
        _agendaCurrent = idx;
        var item = _agendaItems[idx];
        var t = _chunker?.Seconds ?? 0;
        if (_meeting != null && !_stopped) _meeting.MarkAgenda(t, item);
        else _agendaPending = [new AgendaMark(0, item)];
        RenderAgenda();
        AgendaList.SelectedIndex = idx;
        AgendaList.ScrollIntoView(AgendaList.Items[idx]);
        // kopje in de eigen notities, zodat je notities per agendapunt staan
        // (een subpunt krijgt een kleiner kopje onder zijn hoofdpunt)
        var notes = NotesBox.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        var point = idx < _agendaShown.Count ? _agendaShown[idx] : new AgendaItem(item, 0, "");
        if (Parse.NotesWithAgendaHeading(notes, point) is string updated)
        {
            NotesBox.Text = updated;
            NotesBox.SelectionStart = NotesBox.Text.Length;
        }
        SetStatus($"Agendapunt: {item}");
    }

    // ------------------------------------------------------------------ opname
    void NewMeetingObj(string title)
    {
        if (string.IsNullOrWhiteSpace(title) && Series.Current != "") title = $"{Series.Current} {DateTime.Now:d MMMM yyyy}";
        SaveActionsNow();
        _meeting = new Meeting(title, ParticipantsText(), NormGlossary(), _docs.ToDictionary(kv => kv.Key, kv => kv.Value.Text),
                               VoicesCheck.IsChecked == true, Series.Current, _actions);
        // meteen bewaren: na een crash moet herstel weten dat er geen live-transcriptie was
        _meeting.Live = Series.Bool("live_transcription");
        _meeting.SaveInfo();
        _actionsSeen = -1;
        _meeting.SetAttendance(PresentList(), AbsentList());
        _meeting.OwnName = OwnNameBox.Text.Trim();
        Log.Write(_meeting.Live ? "live-transcriptie aan" : "zonder live-transcriptie: audio blijft lokaal tot het stoppen");
        foreach (var m in _agendaPending) _meeting.MarkAgenda(m.Seconds, m.Item);
        _agendaPending = new();
        _notesSaved = "";
        SaveNotes();                                // gooit niet; lukt het niet, dan probeert de timer opnieuw
        _chunker = new Chunker(_meeting.AddChunk);
        _seenVersion = -1;
        _shownDocs.Clear();
        _stopped = false;
    }

    string NotesText() => NotesBox.Text.Replace("\r\n", "\n").Replace('\r', '\n');
    string NormGlossary() => GlossaryBox.Text.Replace("\r\n", "\n").Replace('\r', '\n');

    void SystemAudioCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading) Config.Set("system_audio", SystemAudioCheck.IsChecked == true);
        OwnNameBox.Visibility = SystemAudioCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void OwnNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading) Config.Set("own_name", OwnNameBox.Text.Trim());
        if (_meeting != null) _meeting.OwnName = OwnNameBox.Text.Trim();
    }

    void OnAudio(byte[] data)
    {
        var now = DateTime.Now;
        _lastAudio = now;
        _micWatch.Feed(Util.Rms(data), now);
        data = Calibration.ApplyGain(data, _micGain);
        char? tag = null;
        if (_system is { } sys)                               // ook als gepauzeerd: dan loopt de achterstand niet op
        {
            data = sys.MixInto(data);
            tag = sys.LastTag;
            _sysWatch.Feed(sys.LastSysLevel, now);
        }
        if (_paused || _chunker is null) return;
        _chunker.Push(data, tag);
        (string, byte[])? done = null;
        lock (_voiceLock)
        {
            if (_voiceCapture is { } vc)
            {
                vc.Pcm.AddRange(data);
                if (vc.Pcm.Count >= vc.Need)
                {
                    done = (vc.Name, vc.Pcm.ToArray());
                    _voiceCapture = null;
                }
            }
        }
        if (done is { } d) OnUi("stemvoorbeeld", () => FinishVoice(d.Item1, d.Item2));
    }

    async void Start_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_meeting is null) NewMeetingObj(TitleBox.Text);
            _paused = false;
            string? sysNote = null;
            if (SystemAudioCheck.IsChecked == true)
            {
                var sys = new SystemAudio();
                try
                {
                    if (sys.Start() > 0) _system = sys;
                    else
                    {
                        sys.Dispose();          // anders blijft ze op de achtergrond naar apparaten zoeken
                        sysNote = "Geen afspeelapparaat gevonden: alleen de microfoon wordt opgenomen.";
                    }
                }
                catch (Exception ex)
                {
                    sys.Dispose();
                    sysNote = "Computergeluid opvangen lukt niet (" + ex.Message + "): alleen de microfoon wordt opgenomen.";
                }
            }
            _recorder = new Recorder(DeviceId(), OnAudio);
            _recorder.Start();
            if (sysNote != null) await Info("Notulist", sysNote);
        }
        catch (Exception ex)
        {
            _recorder = null;
            StopSystemAudio();
            await Info("Notulist", "Opname starten mislukt:\n" + ex.Message);
            return;
        }
        _recording = true;
        ApplyMicProfile();
        ResetWatch();
        _player.Stop();
        UpdateButtons();
        SetStatus(RecStatus);
        Tabs.SelectedItem = TabLive;
        if (_meeting is { Live: false }) AssistToggle.IsOn = false;          // geen live-tekst: niets om mee te lezen
        else if (Series.Bool("assistant_on") && Assistant.Available && !AssistToggle.IsOn) AssistToggle.IsOn = true;
        UpdateAssistHint();
        PrepExpander.IsExpanded = false;          // tijdens de vergadering: ruimte voor agenda en notities
        NotesBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Uitleg boven de live-tekst: zonder live-transcriptie, of de eindverwerking heeft het overgenomen.</summary>
    static string? LiveBanner(Meeting m, Snapshot s)
    {
        var busy = s.Final.Status == "bezig" && m.State != "opname";
        var done = !busy && FinalOwns(m, s);
        if (!m.Live)
            return busy ? "Eindverwerking bezig: de audio wordt nu in één keer uitgeschreven."
                 : done ? "De transcriptie staat in het tabblad Transcriptie (opgenomen zonder live-transcriptie)."
                 : "Opname zonder live-transcriptie: de audio blijft op deze computer en wordt na Stoppen en verwerken in één keer uitgeschreven.";
        return busy ? "Eindverwerking bezig: de live-tekst hieronder is voorlopig; wat nog ontbreekt, komt in de eindtranscriptie."
             : done ? "Live-tekst afgesloten: de definitieve transcriptie staat in het tabblad Transcriptie."
             : null;
    }

    /// <summary>De eindtranscriptie loopt of is er (ook bij een heropende vergadering): live heeft niets meer te doen.</summary>
    static bool FinalOwns(Meeting m, Snapshot s) =>
        m.State != "opname" && (s.Final.Status is "bezig" or "klaar" || File.Exists(m.TranscriptPath));

    string RecStatus => (_system != null ? "● Opname loopt (microfoon + computergeluid)" : "● Opname loopt") +
                        (_meeting is { Live: false } ? " · zonder live-transcriptie" : "");

    void StopSystemAudio()
    {
        var s = _system;
        _system = null;
        s?.Dispose();
    }

    void Pause_Click(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        if (_paused) _chunker?.Flush();
        else
        {
            ResetWatch();
            _player.Stop();
        }
        SetStatus(_paused ? "⏸ Gepauzeerd: wat nu gezegd wordt, komt niet in de opname" : RecStatus);
        UpdateButtons();
    }

    async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (!await Ask("Opname stoppen?", "Opname stoppen en de transcriptie en " +
                       (OutputKind == "verslag" ? "het verslag" : "de samenvatting") + " maken?", "Stoppen en verwerken", "Verder opnemen"))
            return;
        _paused = true;
        _recorder?.Stop();
        _recorder = null;
        StopSystemAudio();
        // een fout hier mag de verwerking niet tegenhouden: Finalize bewaart of meldt audio die nog niet op schijf staat
        try { _chunker?.Flush(); }
        catch (Exception ex) { Log.Write("stoppen: laatste audio bewaren: " + ex.Message); }
        _recording = false;
        _stopped = true;
        UpdateButtons();
        SaveNotes();                                // gooit niet; de notities staan wel in het geheugen en komen dus in het verslag
        _meeting!.Finalize(OutputKind);
    }

    async void TranscribeFile_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting != null && !_stopped)
        {
            await Info("Notulist", "Rond eerst de lopende vergadering af (Stoppen of Nieuwe vergadering).");
            return;
        }
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
        foreach (var ext in new[] { ".wav", ".mp3", ".m4a", ".mp4", ".wma", ".flac", ".ogg" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var f = await picker.PickSingleFileAsync();
        if (f is null || _importing) return;
        // eerst het hele bestand lezen, nog vóór de huidige vergadering verlaten wordt: een bestand dat niet te lezen is,
        // verandert zo niets en laat geen lege of halve vergadering achter
        _importing = true;
        var before = _meeting;
        SetStatus("Audiobestand inlezen…");
        var path = f.Path;
        string pcm;
        try { pcm = await Task.Run(() => Util.DecodeAudioFile(path)); }
        catch (Exception ex)
        {
            _importing = false;
            SetStatus("⚠ Audiobestand niet ingelezen");
            await Info("Notulist", "Kon het bestand niet lezen:\n" + ex.Message);
            return;
        }
        try
        {
            // intussen iets anders begonnen (andere vergadering geopend, opname gestart): niet zomaar vervangen
            if (!ReferenceEquals(_meeting, before) || _recording)
            {
                SetStatus("Inlezen geannuleerd: er werd intussen iets anders geopend of gestart");
                return;
            }
            if (!await LeaveMeeting())
            {
                SetStatus("Inlezen geannuleerd");
                return;
            }
            _meeting = null;
            NewMeetingObj(TitleBox.Text.Trim() != "" ? TitleBox.Text : Path.GetFileNameWithoutExtension(path));
            _stopped = true;
            UpdateButtons();
            var (m, ch, kind) = (_meeting!, _chunker!, OutputKind);
            // intussen een andere vergadering geopend of deze gesloten: inlezen stoppen, zonder foutmelding
            bool StillCurrent() => ReferenceEquals(_meeting, m) && !m.Closed;
            try
            {
                await Task.Run(() =>
                {
                    // bij het inlezen niet alles in het geheugen opsparen als de map van de vergadering niet beschrijfbaar is
                    void StopIfUnsaved()
                    {
                        if (m.UnsavedCount > 0)
                            throw new InvalidOperationException("De audio kan niet in de map van de vergadering bewaard worden " +
                                                                "(schijf vol of map onbereikbaar). Het inlezen is gestopt.");
                    }
                    // per seconde doorgeven: ook een opname van uren staat nooit helemaal in het geheugen
                    Util.StreamPcmFile(pcm, b =>
                    {
                        if (m.Closed) throw new OperationCanceledException();
                        ch.Push(b);
                        StopIfUnsaved();
                    });
                    if (m.Closed) throw new OperationCanceledException();
                    ch.Flush();
                    StopIfUnsaved();
                });
                if (!StillCurrent()) throw new OperationCanceledException();
                m.Finalize(kind);
            }
            catch (OperationCanceledException)
            {
                // de gebruiker ging naar een andere vergadering: wat ingelezen was, blijft bewaard (de vergadering is al
                // verlaten en dus veiliggesteld); geen melding over het scherm van de andere vergadering heen
                try { m.MarkStopped(); } catch (Exception e2) { Log.Write("inlezen: status bewaren: " + e2.Message); }
                Log.Write("inlezen geannuleerd: vergadering gesloten of vervangen");
                if (ReferenceEquals(_meeting, m)) SetStatus("Inlezen geannuleerd");
            }
            catch (Exception ex)
            {
                // halverwege mislukt (schijf vol): wat er is, blijft bewaard; de vergadering blijft open, zodat audio die nog
                // in het geheugen staat bij het verlaten veiliggesteld wordt (LeaveMeeting)
                // wat nog in de chunker zit, wordt een gewoon stuk (op schijf, of in het geheugen tot het veiliggesteld wordt)
                if (!m.Closed) try { ch.Flush(); } catch (Exception e2) { Log.Write("inlezen: laatste audio bewaren: " + e2.Message); }
                try { m.MarkStopped(); } catch (Exception e2) { Log.Write("inlezen: status bewaren: " + e2.Message); }
                Log.Write("inlezen mislukt: " + ex.Message);
                SetStatus("⚠ Audiobestand maar gedeeltelijk ingelezen");
                await Info("Notulist", "Het bestand kon maar gedeeltelijk ingelezen worden:\n" + ex.Message +
                                       "\n\nWat al ingelezen was, blijft bewaard in deze vergadering. Maak ruimte vrij en lees het bestand opnieuw in.");
            }
        }
        finally
        {
            _importing = false;
            try { File.Delete(pcm); } catch { }
        }
    }

    bool _importing;     // een audiobestand wordt ingelezen: niet nog eens beginnen

    // ------------------------------------------------------------------ na afloop
    void MakeSummary_Click(object sender, RoutedEventArgs e) => MakeDoc("samenvatting");
    void MakeReport_Click(object sender, RoutedEventArgs e) => MakeDoc("verslag");

    void MakeDoc(string kind)
    {
        if (_meeting is null || _meeting.Busy) return;
        SaveNotes();
        _shownDocs.Remove(kind);
        _meeting.MakeDocument(kind);
    }

    string? CurrentDoc()
    {
        if (_meeting is null) return null;
        if (ReferenceEquals(Tabs.SelectedItem, TabSummary) && _meeting.Outputs.ContainsKey("samenvatting")) return "samenvatting";
        if (ReferenceEquals(Tabs.SelectedItem, TabReport) && _meeting.Outputs.ContainsKey("verslag")) return "verslag";
        return new[] { "verslag", "samenvatting" }.FirstOrDefault(_meeting.Outputs.ContainsKey);
    }

    void Word_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentDoc() is string k) Process.Start(new ProcessStartInfo(_meeting!.Outputs[k]) { UseShellExecute = true });
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentDoc() is not string k) return;
        var dp = new DataPackage();
        dp.SetText(_meeting!.DocumentText(k));
        Clipboard.SetContent(dp);
        SetStatus($"✓ {char.ToUpper(k[0]) + k[1..]} gekopieerd");
    }

    void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting != null) Process.Start(new ProcessStartInfo(_meeting.Dir) { UseShellExecute = true });
    }

    void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting is null) return;
        foreach (var c in _meeting.Snapshot().Chunks.Where(c => c.Status == "fout")) _meeting.Retry(c.Seq);
    }

    async void New_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting is { Busy: true } && !await Ask("Notulist", "De verwerking loopt nog. Toch een nieuwe vergadering beginnen?"))
            return;
        if (!await LeaveMeeting()) return;
        ResetForNewMeeting();
    }

    void ResetForNewMeeting()
    {
        // vangnet; wie kan wachten op de gebruiker, roept eerst SaveWork aan (met opnieuw proberen)
        SaveNotes();
        SaveActionsNow();
        _notesError = null;
        _player.Stop();
        _meeting?.Close();
        _meeting = null;
        _chunker = null;
        _stopped = false;
        _failed = 0;
        _agendaCurrent = null;
        _agendaPending = new();
        RenderAgenda();
        foreach (var cb in _present.Values) cb.IsChecked = false;
        TitleBox.Text = "";
        NotesBox.Text = "";
        foreach (var v in new[] { TranscriptView, SummaryView, ReportView }) v.Blocks.Clear();
        Render.Placeholder(LiveView, "De transcriptie verschijnt hier tijdens de vergadering, per 15 à 30 seconden.");
        TimerText.Text = "00:00";
        SetFinal(FinalHint);
        PrepExpander.IsExpanded = true;
        Tabs.SelectedItem = TabLive;
        SetStatus("Klaar om te starten");
        AttendanceChanged();
        ApplySeriesDocs();                       // vorig verslag en open acties van deze reeks voor de volgende keer
        ShowTranscriptEditor(false);
        UpdateButtons();
    }

    // ------------------------------------------------------------------ notities
    void NotesBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Alt+T via de KeyboardAccelerator; dit vangt het geval waarin Alt als systeemtoets binnenkomt
        if (e.Key == VirtualKey.T && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            InsertTime();
            e.Handled = true;
        }
    }

    void InsertTime()
    {
        var s = _chunker?.Seconds ?? 0;
        var ins = $"[{Util.FmtT(s)}] ";
        var pos = Math.Min(NotesBox.SelectionStart, NotesBox.Text.Length);
        NotesBox.Text = NotesBox.Text.Insert(pos, ins);
        NotesBox.SelectionStart = pos + ins.Length;
    }

    /// <summary>
    /// Notities bewaren. Gooit nooit (ook niet vanuit de timer of Stoppen): bij een fout false, één melding in de statusbalk
    /// per nieuwe fout, en de notities blijven "niet bewaard" zodat de volgende poging ze opnieuw probeert.
    /// </summary>
    bool SaveNotes() => SaveNotes(out _);

    string? _notesError;

    bool SaveNotes(out string? error)
    {
        error = null;
        var txt = NotesText();
        if (_meeting is null || txt == _notesSaved) return true;
        try
        {
            _meeting.SetNotes(txt);
            _notesSaved = txt;
            if (_notesError != null) SetStatus("✓ Notities weer bewaard");
            _notesError = null;
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            if (_notesError != e.Message)
            {
                Log.Write("notities bewaren: " + e.Message);
                SetStatus("⚠ Notities niet bewaard: " + e.Message);
            }
            _notesError = e.Message;
            return false;
        }
    }

    // ------------------------------------------------------------------ periodiek bijwerken
    static void Show(UIElement el, bool on) => el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    void UpdateButtons()
    {
        var m = _meeting;
        var busy = m is { Busy: true };
        Show(StartBtn, !_recording && !_stopped);
        Show(PauseBtn, _recording);
        Show(StopBtn, _recording);
        Show(RecButtons, _recording || !_stopped);          // leeg vak laat anders een gat voor de timer
        Show(RecDot, _recording || !_stopped);
        StartText.Text = m != null ? "Verder opnemen" : "Opname starten";
        PauseText.Text = _paused ? "Hervatten" : "Pauze";
        PauseIcon.Glyph = _paused ? "" : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StartBtn, StartText.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PauseBtn, PauseText.Text);
        FileBtn.IsEnabled = OpenMeetingBtn.IsEnabled = !_recording;
        MicBox.IsEnabled = RefreshMics.IsEnabled = SystemAudioCheck.IsEnabled = MicTestBtn.IsEnabled = !_recording;
        SeriesBox.IsEnabled = CanSwitchSeries;
        var canDoc = m != null && _stopped && !busy;
        var hasOut = m != null && (m.Outputs.ContainsKey("samenvatting") || m.Outputs.ContainsKey("verslag"));
        MakeSummaryBtn.Content = m != null && m.Outputs.ContainsKey("samenvatting") ? "Maak samenvatting opnieuw" : "Maak samenvatting";
        MakeReportBtn.Content = m != null && m.Outputs.ContainsKey("verslag") ? "Maak verslag opnieuw" : "Maak verslag";
        RetryBtn.Content = $"⚠  Mislukte stukken opnieuw ({_failed})";
        Show(WordBtn, hasOut);
        Show(CopyBtn, hasOut);
        Show(MakeReportBtn, canDoc);
        Show(MakeSummaryBtn, canDoc);
        Show(FolderBtn, m != null);
        Show(NewBtn, m != null && _stopped);
        Show(RetryBtn, m != null && _failed > 0);
        Show(TranscriptTools, canDoc && m!.Outputs.ContainsKey("transcriptie"));
        if (EditTranscriptBtn.IsChecked != true) RedoTranscriptBtn.IsEnabled = m?.AudioDeleted == null;
        ToolTipService.SetToolTip(RedoTranscriptBtn, m?.AudioDeleted != null
            ? "De opname is verwijderd (bewaartermijn): opnieuw transcriberen kan niet meer"
            : "De transcriptie opnieuw laten maken met de huidige aanwezigen en woordenlijst");
        Show(ExtractActionsBtn, canDoc && hasOut);
        Show(SysLevelRow, _system != null);
    }

    void UpdateTick()
    {
        var ch = _chunker;
        if (ch != null) TimerText.Text = Util.FmtT(ch.Seconds);
        var live = _recording && !_paused;
        _pulse = (_pulse + 1) % 4;
        RecDot.Fill = live ? (_pulse < 2 ? Rec : RecFaint)
                           : _recording ? Res("TextFillColorTertiaryBrush") : new SolidColorBrush(Colors.Transparent);
        TimerText.Foreground = live ? Rec : Res("TextFillColorPrimaryBrush");
        static double Meter(double lvl) => lvl > 0 ? Math.Clamp((Math.Log10(lvl + 1e-5) + 3) * 45, 0, 100) : 0;
        LevelBar.Value = _recording ? Meter(_micWatch.Level) : 0;
        SysLevelBar.Value = _recording && _system != null ? Meter(_sysWatch.Level) : 0;
        if (live) CheckSignals();
        AssistTick();
        if (_player.Playing) StopPlayText.Text = $"Stop afspelen ({Util.FmtT(_player.Position)})";
        var m = _meeting;
        if (m is null) return;
        if (++_ticks % 7 == 0) SaveNotes();          // notities ongeveer elke 2 s bewaren
        // audio die niet op schijf kon: ongeveer elke 10 s opnieuw proberen (ook als er geen nieuwe stukken komen)
        if (_ticks % 33 == 0) m.SaveUnsaved();
        var snap = m.Snapshot();
        if (snap.Version == _seenVersion) return;
        _seenVersion = snap.Version;
        var atBottom = LiveScroll.VerticalOffset >= LiveScroll.ScrollableHeight - 40;
        if (snap.Chunks.Count > 0 || m.AgendaMarks.Count > 0) Render.Live(LiveView, snap.Chunks, m.AgendaMarks, PlayAt, LiveBanner(m, snap), FinalOwns(m, snap));
        if (atBottom) LiveScroll.UpdateLayout();
        if (atBottom) LiveScroll.ChangeView(null, LiveScroll.ScrollableHeight, null, true);
        _failed = snap.Chunks.Count(c => c.Status == "fout");
        if (snap.ActionsVersion != _actionsSeen)
        {
            _actionsSeen = snap.ActionsVersion;
            _actions = m.GetActions();
            RebuildActions();
        }
        var f = snap.Final;
        if (f.Status == "bezig")
        {
            SetFinal(f.Progress, busy: true);
            SetStatus("Verwerken…");
        }
        else if (f.Status == "fout")
        {
            SetFinal("⚠ Verwerking mislukt: " + f.Error);
            SetStatus("⚠ Verwerking mislukt");
        }
        else if (f.Status == "klaar" && f.Progress.StartsWith("⚠"))
        {
            SetFinal($"{f.Progress} Bewaard in de map {Path.GetFileName(m.Dir)}.");
            SetStatus("⚠ Klaar, maar onvolledig");
        }
        else if (f.Status == "klaar")
        {
            SetFinal($"✓ Klaar en bewaard in de map {Path.GetFileName(m.Dir)}");
            SetStatus("✓ Klaar");
        }
        if (f.Status is "klaar" or "fout") ShowOutputs();
        if (snap.DiskError is string de && snap.Unsaved > 0)
        {
            // gaat voor alles: zonder ingreep gaat deze audio verloren bij het afsluiten
            SetFinal($"⚠ Audio kan niet bewaard worden ({de}): {snap.Unsaved} stuk(ken) wachten in het geheugen en worden " +
                     "vanzelf opnieuw weggeschreven. Maak ruimte vrij of controleer de map van de vergadering.");
            SetStatus("⚠ Audio niet op schijf");
            _diskWarned = true;
        }
        else if (_diskWarned)
        {
            _diskWarned = false;
            SetFinal("✓ Alle audio staat weer op schijf");
            if (_recording) SetStatus(_paused ? "⏸ Gepauzeerd: wat nu gezegd wordt, komt niet in de opname" : RecStatus);
        }
        else if (f.Status is "klaar" or "fout" or "bezig") { }   // de eindvoortgang gaat voor: live wacht dan niet meer
        else if (snap.NetDown is DateTime nq && snap.Pending > 0 && snap.Quota)
            SetFinal($"⚠ Gemini weigert: tegoed of quotum op (sinds {nq:HH:mm}). Vul aan op aistudio.google.com (Billing). " +
                     $"{snap.Pending} stuk(ken) wachten en worden daarna vanzelf verwerkt" + (_recording ? "; de opname loopt gewoon door." : "."));
        else if (snap.NetDown is DateTime nd && snap.Pending > 0)
            SetFinal($"⚠ {AiException.CauseText(snap.NetCause)} ({Config.Str("live_model")}, sinds {nd:HH:mm}): {snap.Pending} stuk(ken) wachten" +
                     (snap.Chunks.Count(c => c.Status == "klaar") is > 0 and var ok ? $", {ok} verwerkt" : "") +
                     ". Ze worden vanzelf opnieuw verstuurd" + (_recording ? "; de opname loopt gewoon door." : "."));
        else if (snap.Pending > 0 && _recording) SetFinal($"In verwerking: {snap.Pending} stuk(ken)");
        UpdateButtons();
    }

    // ------------------------------------------------------------------ bewaking van de opname
    void ResetWatch()
    {
        var now = DateTime.Now;
        _micWatch.Reset(now);
        _sysWatch.Reset(now);
        _lastAudio = now;
        _warned = false;
    }

    /// <summary>
    /// Een stille fout kost de hele vergadering: waarschuw als de microfoon of het computergeluid te lang zwijgt,
    /// en start de opname opnieuw als er helemaal geen audio meer binnenkomt (slaapstand, apparaat losgekoppeld).
    /// </summary>
    void CheckSignals()
    {
        var now = DateTime.Now;
        var lim = Math.Max(10, Config.Int("silence_warn_seconds"));
        var online = _system != null;
        string? warn = null;
        var gap = (now - _lastAudio).TotalSeconds;
        if (gap > 3)
        {
            if ((now - _lastRestart).TotalSeconds > 5) RestartCapture(gap);
            warn = _recorder is null
                ? "⚠ De microfoon is niet beschikbaar; Notulist probeert ze opnieuw te openen. Kies eventueel een andere microfoon."
                : "⚠ De microfoon gaf geen geluid meer (slaapstand of losgekoppeld); de opname is opnieuw gestart";
        }
        else if (_micWatch.DeadFor(now) > 3 && _micWatch.Level == 0 && Util.MicSilenceWarns(online, _sysWatch.SilentFor(now)))
            warn = "⚠ Deze microfoon geeft geen geluid; kies een andere of controleer of ze gedempt is";
        else if (_micWatch.DeadFor(now) > lim && Util.MicSilenceWarns(online, _sysWatch.SilentFor(now)))
            warn = $"⚠ Al {_micWatch.DeadFor(now):0} s geen signaal van de microfoon: gedempt of losgekoppeld?";
        else if (!online && _micWatch.SilentFor(now) > lim)
            warn = $"⚠ Al {_micWatch.SilentFor(now):0} s geen spraak via de microfoon: is dit de juiste microfoon, staat ze niet gedempt?";
        else if (online && _sysWatch.SilentFor(now) > lim && _micWatch.SilentFor(now) > 10)
            warn = $"⚠ Al {_sysWatch.SilentFor(now):0} s geen computergeluid: hoor je de anderen nog? Dan komt hun geluid niet in de opname.";
        if (warn != null)
        {
            SetStatus(warn);
            LevelBar.Foreground = WarnFg;
            if (!_warned)
            {
                _warned = true;
                Log.Write("waarschuwing: " + warn);
                FlashTaskbar();
            }
        }
        else if (_warned)
        {
            _warned = false;
            LevelBar.ClearValue(Control.ForegroundProperty);
            SetStatus(RecStatus);
            Log.Write("opname: signaal weer in orde");
        }
    }

    void RestartCapture(double gap)
    {
        _lastRestart = DateTime.Now;
        Log.Write($"opname: {gap:0} s geen audio, opname opnieuw starten");
        try { _recorder?.Stop(); } catch { }
        _recorder = null;
        var hadSystem = _system != null || SystemAudioCheck.IsChecked == true;
        StopSystemAudio();
        try
        {
            if (hadSystem)
            {
                var sys = new SystemAudio();
                if (sys.Start() > 0) _system = sys;
                else sys.Dispose();
            }
            var rec = new Recorder(DeviceId(), OnAudio);
            rec.Start();
            _recorder = rec;
            ApplyMicProfile();
            _lastAudio = DateTime.Now;
            _micWatch.Reset(DateTime.Now);
            _sysWatch.Reset(DateTime.Now);
        }
        catch (Exception e) { Log.Write("opname opnieuw starten mislukt: " + e.Message); }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool FlashWindowEx(ref FlashInfo fi);

    /// <summary>Taakbalkknop laten knipperen tot je naar Notulist kijkt (geen geluid: dat zou in de opname komen).</summary>
    void FlashTaskbar()
    {
        try
        {
            var fi = new FlashInfo
            {
                Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashInfo>(),
                Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this), Flags = 3 | 12, Count = 0, Timeout = 0,   // ALL | TIMERNOFG
            };
            FlashWindowEx(ref fi);
        }
        catch { }
    }

    // ------------------------------------------------------------------ naluisteren
    async void PlayAt(double t)
    {
        if (_meeting is not { } m) return;
        if (_recording && !_paused)
        {
            SetStatus("⚠ Naluisteren kan tijdens de pauze of na de opname (anders komt het geluid mee in de opname)");
            return;
        }
        var from = Math.Max(0, t - 2);
        try
        {
            var pcm = await Task.Run(() => m.AudioAt(from, 90));
            if (pcm.Length == 0)
            {
                SetStatus("⚠ Geen audio op dat tijdstip");
                return;
            }
            _player.Play(pcm, from);
            SetStatus($"▶ Afspelen vanaf {Util.FmtT(from)}");
        }
        catch (Exception e)
        {
            Log.Write("afspelen: " + e);
            SetStatus("⚠ Afspelen lukt niet: " + e.Message);
        }
        UpdatePlayerUi();
    }

    void UpdatePlayerUi()
    {
        Show(StopPlayBtn, _player.Playing);
        if (_player.Playing) StopPlayText.Text = $"Stop afspelen ({Util.FmtT(_player.Position)})";
    }

    void StopPlay_Click(object sender, RoutedEventArgs e) => _player.Stop();

    // ------------------------------------------------------------------ uitvoer tonen, transcriptie verbeteren
    void ShowOutputs()
    {
        var m = _meeting!;
        if (File.Exists(m.TranscriptPath) && _shownDocs.Add("transcriptie"))
            RenderTranscript();
        foreach (var k in new[] { "samenvatting", "verslag" })
        {
            if (!m.Outputs.ContainsKey(k) || !_shownDocs.Add(k)) continue;
            Render.Markdown(k == "samenvatting" ? SummaryView : ReportView, m.DocumentText(k));
            Tabs.SelectedItem = k == "samenvatting" ? TabSummary : TabReport;
        }
    }

    void RenderTranscript()
    {
        if (_meeting is not { } m) return;
        var md = m.TranscriptMarkdown();
        var times = Timing.Estimate(md, m.Snapshot().Chunks);
        Render.Transcript(TranscriptView, md, times, m.AudioDeleted == null ? PlayAt : null);
    }

    void ShowTranscriptEditor(bool on)
    {
        EditTranscriptBtn.IsChecked = on;
        EditTranscriptText.Text = on ? "Bewaren" : "Bewerken";
        Show(TranscriptEdit, on);
        Show(TranscriptScroll, !on);
        SpeakersBtn.IsEnabled = SpeakTimeBtn.IsEnabled = !on;
        RedoTranscriptBtn.IsEnabled = !on && _meeting?.AudioDeleted == null;
    }

    async void EditTranscript_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting is not { } m) return;
        if (EditTranscriptBtn.IsChecked == true)
        {
            TranscriptEdit.Text = m.TranscriptMarkdown();
            ShowTranscriptEditor(true);
            TranscriptEdit.Focus(FocusState.Programmatic);
            return;
        }
        try
        {
            m.SaveTranscript(TranscriptEdit.Text);
        }
        catch (Exception ex)
        {
            await Info("Notulist", "Bewaren mislukt:\n" + ex.Message);
            EditTranscriptBtn.IsChecked = true;
            return;
        }
        ShowTranscriptEditor(false);
        RenderTranscript();
        SetStatus("✓ Transcriptie bewaard; klik Maak verslag opnieuw om het verslag bij te werken");
    }

    async void Speakers_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting is not { } m) return;
        var md = m.TranscriptMarkdown();
        var speakers = Meeting.Speakers(md);
        if (speakers.Count == 0)
        {
            await Info("Notulist", "Geen sprekernamen gevonden in de transcriptie.");
            return;
        }
        var names = PresentList().Concat(Util.Names(m.Participants)).Append(m.OwnName).Append("Onbekend")
            .Where(n => n.Trim() != "").Distinct().ToList();
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Res("TextFillColorSecondaryBrush"),
            Text = "Kies of typ voor elke naam in de transcriptie wie het werkelijk is. Alle spreekbeurten met die naam worden aangepast.",
        });
        var boxes = new List<(string From, ComboBox Box)>();
        foreach (var (name, n) in speakers)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            row.Children.Add(new TextBlock { Text = $"{name}  ({n}×)", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var cb = new ComboBox { IsEditable = true, ItemsSource = names, Text = name, Width = 200 };
            Grid.SetColumn(cb, 1);
            row.Children.Add(cb);
            panel.Children.Add(row);
            boxes.Add((name, cb));
        }
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Sprekers hernoemen",
            Content = new ScrollViewer { Content = panel, MaxHeight = 480 },
            PrimaryButtonText = "Toepassen", CloseButtonText = "Annuleren", DefaultButton = ContentDialogButton.Primary,
        };
        if (await d.ShowAsync() != ContentDialogResult.Primary) return;
        var changes = boxes.Select(b => (b.From, To: (b.Box.Text ?? "").Trim())).Where(x => x.To != "" && x.To != x.From).ToList();
        if (changes.Count == 0) return;
        // eerst naar tijdelijke namen, zodat ook omwisselen (A <-> B) klopt
        for (int i = 0; i < changes.Count; i++) md = Meeting.RenameSpeaker(md, changes[i].From, $"\u0001{i}");
        for (int i = 0; i < changes.Count; i++) md = Meeting.RenameSpeaker(md, $"\u0001{i}", changes[i].To);
        m.SaveTranscript(md);
        RenderTranscript();
        SetStatus($"✓ {changes.Count} spreker(s) aangepast; klik Maak verslag opnieuw om het verslag bij te werken");
    }

    async void RedoTranscript_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting is not { } m || m.Busy) return;
        if (!await Ask("Opnieuw transcriberen?", "De transcriptie opnieuw laten maken met de huidige aanwezigen en woordenlijst? " +
                       "De huidige versie blijft bewaard als transcriptie.vorige.md. Daarna kun je het verslag opnieuw maken.",
                       "Opnieuw transcriberen", "Annuleren"))
            return;
        try { m.SetAttendance(PresentList(), AbsentList()); }
        catch (Exception ex)
        {
            await Info("Niet opnieuw getranscribeerd", "De aanwezigen konden niet bewaard worden (" + ex.Message + "). Er is niets gewijzigd.");
            return;
        }
        m.Glossary = NormGlossary();
        _shownDocs.Remove("transcriptie");
        TranscriptView.Blocks.Clear();
        m.RedoTranscript();
        UpdateButtons();
    }

    // ------------------------------------------------------------------ acties en beslissingen
    static readonly string[] StatusOptions = ["open", "lopend", "afgerond"];

    void RebuildActions()
    {
        ActionsPanel.Children.Clear();
        UpdateActionsHint();
        if (_actions.Count == 0) return;
        var head = ActionRow(null);
        ActionsPanel.Children.Add(head);
        foreach (var a in _actions.OrderBy(a => a.Soort == "beslissing").ThenBy(a => a.Status == "afgerond"))
            ActionsPanel.Children.Add(ActionRow(a));
    }

    void UpdateActionsHint()
    {
        var open = _actions.Count(a => a.IsOpen);
        ActionsHint.Text = _meeting is null
            ? (_actions.Count > 0
                ? $"{open} open actie(s) van de vorige vergadering{(Series.Current != "" ? " van " + Series.Current : "")}. Ze gaan mee naar het verslag, dat de stand van zaken geeft."
                : Series.Current != "" ? "Geen open acties van de vorige vergadering van deze reeks."
                                       : "Na het verslag staan hier de acties en beslissingen. Met een vergaderreeks gaan open acties vanzelf mee naar de volgende vergadering.")
            : $"{_actions.Count(a => a.Soort == "actie")} acties ({open} open), {_actions.Count(a => a.Soort == "beslissing")} beslissingen. " +
              "Bewaard in acties.json en acties.md; open acties gaan mee naar de volgende vergadering van de reeks.";
    }

    Grid ActionRow(ActionItem? a)
    {
        var g = new Grid { ColumnSpacing = 6 };
        foreach (var w in new[] { 26.0, -1, 130, 120, 110, 34 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        void Put(FrameworkElement el, int col) { Grid.SetColumn(el, col); g.Children.Add(el); }
        if (a is null)
        {
            var hdr = new[] { "", "Wat", "Wie", "Tegen wanneer", "Status" };
            for (int i = 0; i < hdr.Length; i++)
                Put(new TextBlock { Text = hdr[i], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Res("TextFillColorSecondaryBrush") }, i);
            return g;
        }
        var icon = new FontIcon { FontSize = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
        void SetIcon()
        {
            icon.Glyph = a.Soort == "beslissing" ? "\uE73E" : a.Status == "afgerond" ? "\uE930" : "\uE8FB";
            icon.Foreground = a.Soort == "beslissing" ? Render.AgendaBrush : a.Status == "afgerond" ? OkFg : Render.NameBrush;
        }
        SetIcon();
        Put(icon, 0);
        ToolTipService.SetToolTip(icon, a.Soort == "beslissing" ? "Beslissing" : "Actie");
        var wat = new StackPanel { Spacing = 2 };
        var watBox = new TextBox { Text = a.Wat, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, PlaceholderText = a.Soort == "beslissing" ? "Wat werd beslist" : "Wat moet er gebeuren" };        watBox.TextChanged += (_, _) => { a.Wat = watBox.Text; ActionEdited(a); };
        wat.Children.Add(watBox);
        var info = new List<string>();
        if (a.Overgenomen) info.Add($"van vorige keer: {a.Bron}{(a.Sinds != "" ? " (" + a.Sinds + ")" : "")}");
        if (a.Opmerking != "") info.Add(a.Opmerking);
        if (info.Count > 0)
            wat.Children.Add(new TextBlock { Text = string.Join(" · ", info), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Res("TextFillColorSecondaryBrush") });
        Put(wat, 1);
        if (a.Soort == "actie")
        {
            var wie = new TextBox { Text = a.Wie, PlaceholderText = "Wie", VerticalAlignment = VerticalAlignment.Top };
            wie.TextChanged += (_, _) => { a.Wie = wie.Text; ActionEdited(a); };
            Put(wie, 2);
            var tegen = new TextBox { Text = a.Tegen, PlaceholderText = "Tegen wanneer", VerticalAlignment = VerticalAlignment.Top };
            tegen.TextChanged += (_, _) => { a.Tegen = tegen.Text; ActionEdited(a); };
            Put(tegen, 3);
            var st = new ComboBox { ItemsSource = StatusOptions, SelectedItem = a.Status, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(st, "Status");
            st.SelectionChanged += (_, _) =>
            {
                if (st.SelectedItem is string v && v != a.Status)
                {
                    a.Status = v;
                    ActionEdited(a);
                    Log.Step("actie status: " + v);
                    SaveActionsNow();
                    // Alleen icoon en uitleg bijwerken, niet de tabel herbouwen terwijl de keuzelijst nog dichtklapt.
                    // De volgorde (afgerond onderaan) volgt bij de volgende keer tonen.
                    SetIcon();
                    UpdateActionsHint();
                }
            };
            Put(st, 4);
        }
        var del = new Button { Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Top, Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 } };
        ToolTipService.SetToolTip(del, "Weghalen");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(del, "Weghalen");
        del.Click += (_, _) =>
        {
            if (!_actions.Remove(a)) return;            // dubbelklik: al weg
            Log.Write($"{a.Soort} weggehaald");
            _actionsDirty = true;
            SaveActionsNow();
            del.IsEnabled = false;
            RemoveActionRowLater(g);                    // niet de knop weghalen binnen zijn eigen klik
        };
        Put(del, 5);
        foreach (var tb in g.Children.OfType<TextBox>()) tb.LostFocus += (_, _) => SaveActionsNow();
        foreach (var sp in g.Children.OfType<StackPanel>())
            foreach (var tb in sp.Children.OfType<TextBox>()) tb.LostFocus += (_, _) => SaveActionsNow();
        return g;
    }

    /// <summary>
    /// Eén rij weghalen ná de lopende klik (focus eerst naar een vaste knop), niet de hele tabel herbouwen binnen de
    /// klik van een knop die zelf in die tabel staat.
    /// Let op: de ScrollViewer rond ActionsPanel mag geen Padding hebben (zie MainWindow.xaml). Daarmee gaf het eerste
    /// weghalen van een rij een LayoutCycleException; vóór 2.8.1 sloot Notulist daardoor af, tot 2.8.4 kon het vastlopen.
    /// </summary>
    void RemoveActionRowLater(Grid row)
    {
        AddActionBtn.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                ActionsPanel.Children.Remove(row);
                if (_actions.Count == 0) ActionsPanel.Children.Clear();     // ook de kopregel
                UpdateActionsHint();
            }
            catch (Exception e) { Log.Crash("actie weghalen", e); }
        });
    }

    void ActionEdited(ActionItem a)
    {
        a.Bewerkt = true;
        _actionsDirty = true;
    }

    /// <summary>Aanpassingen aan de acties bewaren (in de vergadering; vóór de vergadering blijven ze in het geheugen).</summary>
    /// <summary>Gewijzigde acties bewaren. False als dat mislukte: dan blijven ze "gewijzigd" (volgende poging), met de reden.</summary>
    bool SaveActionsNow() => SaveActionsNow(out _);

    bool SaveActionsNow(out string? error)
    {
        error = null;
        if (!_actionsDirty || _meeting is null) return true;
        try
        {
            _meeting.SetActions(_actions);
            _actionsSeen = _meeting.Snapshot().ActionsVersion;
            _actionsDirty = false;                 // pas na een gelukte bewaring
        }
        catch (Exception e)
        {
            error = e.Message;
            Log.Write("acties bewaren: " + e.Message);
            SetStatus("⚠ Acties niet bewaard: " + e.Message);
        }
        UpdatePrepSummary();
        return error is null;
    }

    /// <summary>Staat er nog iets alleen in het venster (notities, gewijzigde acties)?</summary>
    bool UnsavedWork => _meeting != null && (_actionsDirty || NotesText() != _notesSaved);

    /// <summary>
    /// Notities en gewijzigde acties wegschrijven voor een vergadering uit beeld gaat (verlaten, reeks wisselen, afsluiten).
    /// Mislukt het, dan opnieuw proberen of bewust verdergaan (de laatste wijzigingen gaan dan verloren).
    /// </summary>
    async Task SaveWork()
    {
        while (_meeting != null)
        {
            string? error = null;
            if (!SaveNotes(out var ne)) error = "notities: " + ne;
            if (!SaveActionsNow(out var ae)) error = (error != null ? error + "; " : "") + "acties: " + ae;
            if (error is null) return;
            if (!await Ask("Notulist", $"Niet alles kon bewaard worden ({error}).\n\nKopieer je notities eventueel eerst; " +
                                      "zonder bewaren gaan de laatste wijzigingen verloren.", "Opnieuw proberen", "Toch verder"))
                return;
        }
    }

    void AddAction_Click(object sender, RoutedEventArgs e)
    {
        var kind = (string)((Button)sender).Tag;
        var a = new ActionItem
        {
            Soort = kind, Bewerkt = true,
            Sinds = (_meeting?.Created ?? DateTime.Now).ToString("dd-MM-yyyy"), Bron = _meeting?.Title ?? TitleBox.Text,
        };
        _actions.Add(a);
        Log.Write($"{kind} toegevoegd");
        _actionsDirty = true;
        SaveActionsNow();
        RebuildActions();
        Tabs.SelectedItem = TabActions;
        var row = ActionsPanel.Children.OfType<Grid>().LastOrDefault(r => r.Children.OfType<StackPanel>().Any());
        if (row?.Children.OfType<StackPanel>().First().Children.OfType<TextBox>().FirstOrDefault() is TextBox tb)
            tb.Focus(FocusState.Programmatic);
    }

    async void ExtractActions_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting is not { } m || m.Busy) return;
        SaveActionsNow();
        SetStatus("Acties en beslissingen ophalen…");
        await m.ExtractActions();
        _actions = m.GetActions();
        _actionsSeen = m.Snapshot().ActionsVersion;
        RebuildActions();
        var f = m.Snapshot().Final;
        SetStatus(f.Status == "fout" ? "⚠ " + f.Error : $"✓ {_actions.Count} acties en beslissingen");
    }
    async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closing) return;
        if (_recording)
        {
            args.Cancel = true;
            if (!await Ask("Notulist", "De opname loopt nog. Toch afsluiten?", "Afsluiten", "Annuleren")) return;
        }
        _closing = true;
        _paused = true;
        _recorder?.Stop();
        _recorder = null;
        StopSystemAudio();
        // het lopende stuk (tot 30 s) staat nog alleen in het geheugen: wegschrijven, zodat herstel het terugvindt
        try { _chunker?.Flush(); }
        catch (Exception e) { Log.Write("afsluiten: laatste audio bewaren: " + e.Message); }
        // zoals bij wisselen: eerst in de map van de vergadering, anders veiligstellen in %LOCALAPPDATA%\Notulist\gered;
        // pas als allebei mislukken, kan de gebruiker kiezen om de audio op te geven
        string? note;
        if (!SecureAudio(out note))
        {
            args.Cancel = true;
            while (!SecureAudio(out note) &&
                   await Ask("Notulist", $"{_meeting!.Snapshot().Unsaved} stuk(ken) audio staan nog niet op schijf ({_meeting.Snapshot().DiskError}) " +
                                         "en konden ook niet elders veiliggesteld worden.\n\n" +
                                         "Maak ruimte vrij of controleer de map en probeer opnieuw. Afsluiten gooit deze audio weg.",
                             "Opnieuw proberen", "Toch afsluiten")) { }
        }
        if (note != null)
        {
            args.Cancel = true;
            await Info("Audio veiliggesteld", note);
        }
        if (UnsavedWork)
        {
            args.Cancel = true;                    // wachten op de gebruiker kan alleen met een geannuleerd sluiten
            await SaveWork();
        }
        _player.Dispose();
        foreach (var dw in _docWindows.Values.ToList()) dw.Close();
        _timer.Stop();
        if (args.Cancel) Close();
    }
}
