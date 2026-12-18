using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Notulist;

/// <summary>Instellingen: API-sleutels, opname, taal, schrijver en modellen, opslagmap (knop Instellingen of Ctrl+,).</summary>
public sealed partial class MainWindow
{
    bool _settingsOpen;

    void Settings_Click(object sender, RoutedEventArgs e) => _ = ShowSettings();

    static readonly string[] GeminiModels = ["gemini-3.8-flash", "gemini-3.7-flash", "gemini-3.6-flash", "gemini-3.5-flash", "gemini-3.5-flash-lite", "gemini-3.1-pro-preview", "gemini-2.5-pro", "gemini-2.5-flash"];
    static readonly string[] ClaudeModels = ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-2"];
    static readonly string[] OpenAIModels = ["gpt-6.3-astra", "gpt-6.2-sol", "gpt-6.1-terra", "gpt-6-luna"];
    static readonly (string Code, string Label)[] Efforts =
        [("low", "Laag (snel)"), ("medium", "Middel"), ("high", "Hoog (standaard)"), ("xhigh", "Zeer hoog"), ("max", "Maximaal (traag)")];

    async Task ShowSettings()
    {
        if (_settingsOpen) return;
        _settingsOpen = true;
        try { await SettingsDialog(); }
        catch (Exception ex) { Log.Write("instellingen: " + ex); }
        finally { _settingsOpen = false; }
    }

    async Task SettingsDialog()
    {
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var panel = new StackPanel { Spacing = 10, Width = 640 };

        TextBlock Section(string t)
        {
            var tb = new TextBlock { Text = t, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 14, 0, 0) };
            panel.Children.Add(tb);
            return tb;
        }
        TextBlock Hint(string t, StackPanel? into = null)
        {
            var tb = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Foreground = secondary, FontSize = 13 };
            (into ?? panel).Children.Add(tb);
            return tb;
        }
        static StackPanel Row(params UIElement[] items)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var i in items) r.Children.Add(i);
            return r;
        }

        // ---------------------------------------------------------------- API-sleutels
        Section("API-sleutels");
        Hint("Bewaard als Windows-omgevingsvariabele van deze gebruiker (GEMINI_API_KEY, ANTHROPIC_API_KEY, OPENAI_API_KEY), niet in een bestand. " +
             "Een bewaarde sleutel wordt nooit getoond; typ een nieuwe om hem te vervangen." +
             (Keys.ProcessOnly ? " (Testmodus: sleutels blijven alleen in dit proces.)" : ""));
        var pending = new Dictionary<string, string?>();          // naam → nieuwe waarde (null = verwijderen)

        PasswordBox KeyRow(string label, string env, Func<string?> current, Func<string, Task<string?>> check, string url, string urlText)
        {
            var box = new PasswordBox { Header = label, Width = 380, PlaceholderText = "plak hier een nieuwe sleutel" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, "Key_" + env);
            var state = new TextBlock { Foreground = secondary, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(state, "KeyState_" + env);
            void ShowState()
            {
                var now = pending.TryGetValue(env, out var p) ? p : current();
                state.Text = pending.ContainsKey(env)
                    ? (p is null ? "wordt verwijderd bij Bewaren" : "nieuwe sleutel, wordt bewaard bij Bewaren")
                    : "Huidige sleutel: " + Keys.Describe(now);
            }
            var test = new Button { Content = "Testen", VerticalAlignment = VerticalAlignment.Bottom };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(test, "KeyTest_" + env);
            var del = new Button { Content = "Verwijderen", VerticalAlignment = VerticalAlignment.Bottom };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(del, "KeyDel_" + env);
            box.PasswordChanged += (_, _) =>
            {
                if (box.Password.Trim() != "") pending[env] = box.Password.Trim();
                else pending.Remove(env);
                ShowState();
            };
            test.Click += async (_, _) =>
            {
                var key = box.Password.Trim() is { Length: > 0 } typed ? typed : current();
                if (key is null) { state.Text = "Geen sleutel om te testen."; return; }
                test.IsEnabled = false;
                state.Text = "Testen…";
                var err = await check(key);
                state.Text = err is null ? "✓ De sleutel werkt." : "⚠ " + err;
                test.IsEnabled = true;
            };
            del.Click += (_, _) =>
            {
                box.Password = "";
                pending[env] = null;
                ShowState();
            };
            panel.Children.Add(Row(box, test, del));
            var link = new HyperlinkButton { Content = urlText, NavigateUri = new Uri(url), Padding = new Thickness(0) };
            panel.Children.Add(Row(state, link));
            ShowState();
            return box;
        }
        KeyRow("Gemini (transcriptie, nodig)", "GEMINI_API_KEY", () => Keys.Gemini, Gemini.CheckKey,
               "https://aistudio.google.com/apikey", "Sleutel aanmaken");
        Hint("Zet facturering aan op het Google-project: in het gratis abonnement gebruikt Google je audio om zijn producten te verbeteren.");
        KeyRow("Anthropic (Claude, optioneel)", "ANTHROPIC_API_KEY", () => Keys.Anthropic, Claude.CheckKey,
               "https://console.anthropic.com/settings/keys", "Sleutel aanmaken");
        Hint("Alleen nodig als Claude de samenvatting of het verslag schrijft, of als assistent. Een Claude Pro/Max-abonnement dekt API-gebruik niet.");
        KeyRow("OpenAI (ChatGPT, optioneel)", "OPENAI_API_KEY", () => Keys.OpenAI, ChatGpt.CheckKey,
               "https://platform.openai.com/api-keys", "Sleutel aanmaken");
        Hint("Alleen nodig als ChatGPT de samenvatting of het verslag schrijft, of als assistent. Een ChatGPT Plus/Pro-abonnement dekt API-gebruik niet; de API heeft een eigen betaalaccount.");

        // ---------------------------------------------------------------- opname
        Section("Opname");
        var mics = _devices.Select(d => d.Name).ToList();
        var micBox = new ComboBox { Header = "Voorkeursmicrofoon", ItemsSource = mics, Width = 380, IsEnabled = !_recording };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(micBox, "SetMic");
        micBox.SelectedIndex = Math.Max(0, mics.IndexOf(Config.Str("mic")));
        panel.Children.Add(micBox);
        if (_recording) Hint("De microfoon kies je na de opname.");
        var sysCheck = new CheckBox { Content = "Standaard ook computergeluid opnemen (online vergaderingen)", IsChecked = Config.Bool("system_audio"), IsEnabled = !_recording };
        panel.Children.Add(sysCheck);
        var ownBox = new TextBox { Header = "Jouw naam (wie via deze microfoon spreekt)", Text = Config.Str("own_name"), Width = 380, PlaceholderText = "bv. Tom" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(ownBox, "SetOwnName");
        panel.Children.Add(ownBox);
        var silence = new NumberBox
        {
            Header = "Waarschuwen als een kanaal zo lang stil blijft (seconden)", Value = Math.Max(10, Config.Int("silence_warn_seconds")),
            Minimum = 10, Maximum = 600, SmallChange = 5, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 380,
        };
        panel.Children.Add(silence);

        // ---------------------------------------------------------------- taal
        Section("Taal");
        var langBox = new ComboBox { Header = "Taal van de vergadering", Width = 380, DisplayMemberPath = "Label", ItemsSource = Language.Spoken };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(langBox, "SetLanguage");
        langBox.SelectedItem = Language.Meeting;
        panel.Children.Add(langBox);
        var outBox = new ComboBox { Header = "Taal van de samenvatting, het verslag en de acties", Width = 380, DisplayMemberPath = "Label", ItemsSource = Language.Written };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(outBox, "SetOutputLanguage");
        outBox.SelectedItem = Language.Written.FirstOrDefault(o => o.Code == Config.Str("output_language")) ?? Language.Written[0];
        panel.Children.Add(outBox);
        Hint("De transcriptie blijft in de gesproken taal; er wordt niets vertaald. Een meertalige vergadering wordt standaard in het Nederlands samengevat.");

        // ---------------------------------------------------------------- AI
        Section("Samenvatting en verslag");
        var wGemini = new RadioButton { Content = "Gemini", GroupName = "SetWriter", IsChecked = !Writer.IsClaude && !Writer.IsOpenAI };
        var wClaude = new RadioButton { Content = "Claude (Anthropic-sleutel nodig)", GroupName = "SetWriter", IsChecked = Writer.IsClaude };
        var wOpenAI = new RadioButton { Content = "ChatGPT (OpenAI-sleutel nodig)", GroupName = "SetWriter", IsChecked = Writer.IsOpenAI };
        panel.Children.Add(new TextBlock { Text = "Geschreven door" });
        panel.Children.Add(Row(wGemini, wClaude, wOpenAI));
        ComboBox Model(string header, string key, string[] options)
        {
            var c = new ComboBox { Header = header, IsEditable = true, Width = 300, ItemsSource = options.Contains(Config.Str(key)) ? options : options.Prepend(Config.Str(key)).ToArray() };
            c.SelectedItem = Config.Str(key);
            return c;
        }
        var claudeModel = Model("Claude-model", "claude_model", ClaudeModels);
        var effort = new ComboBox { Header = "Claude: hoe grondig nadenken", Width = 200, DisplayMemberPath = "Item2", ItemsSource = Efforts.Select(x => Tuple.Create(x.Code, x.Label)).ToList() };
        effort.SelectedIndex = Math.Max(0, Array.FindIndex(Efforts, x => x.Code == Config.Str("claude_effort")));
        panel.Children.Add(Row(claudeModel, effort));
        var openaiModel = Model("ChatGPT-model", "openai_model", OpenAIModels);
        var oEffort = new ComboBox { Header = "ChatGPT: hoe grondig nadenken", Width = 200, DisplayMemberPath = "Item2", ItemsSource = Efforts.Select(x => Tuple.Create(x.Code, x.Label)).ToList() };
        oEffort.SelectedIndex = Math.Max(0, Array.FindIndex(Efforts, x => x.Code == Config.Str("openai_effort")));
        panel.Children.Add(Row(openaiModel, oEffort));
        var finalModel = Model("Gemini: eindtranscriptie", "final_model", GeminiModels);
        var summaryModel = Model("Gemini: samenvatting/verslag", "summary_model", GeminiModels);
        panel.Children.Add(Row(finalModel, summaryModel));
        var liveModel = Model("Gemini: live-transcriptie en acties", "live_model", GeminiModels);
        panel.Children.Add(liveModel);
        Hint("Een model dat niet in de lijst staat, kun je zelf intypen.");
        var strictActions = new CheckBox { Content = "Actiepunten alleen bij een concrete afspraak of opdracht", IsChecked = Config.Bool("actions_strict") };
        panel.Children.Add(strictActions);
        Hint("Aan: het verslag en de lijst met acties nemen alleen op wat iemand echt op zich nam of toegewezen kreeg; ideeën, wensen en \"we zouden eens moeten\" worden geen actiepunt. Uit (standaard): alle toezeggingen en voorstellen tot actie, ook kleine.");

        Section("Tijdens de opname");
        var liveOn = new CheckBox { Content = "Live-transcriptie", IsChecked = Config.Bool("live_transcription") };
        var assistOn = new CheckBox { Content = "Assistent meteen aan (met een Anthropic- of OpenAI-sleutel)", IsChecked = Config.Bool("assistant_on") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(liveOn, "SetLiveOn");
        panel.Children.Add(liveOn);
        panel.Children.Add(assistOn);
        Hint("Geldt voor losse vergaderingen en voor reeksen zonder eigen keuze (menu Vergaderreeks). Zonder live-transcriptie blijft de audio tijdens de vergadering op deze computer en gaat ze pas na Stoppen en verwerken één keer naar Gemini: goedkoper, maar dan geen live-tekst en geen assistent tijdens de opname. Verslag en transcriptie zijn even goed.");

        Section("Assistent (Claude of ChatGPT)");
        Hint("Tabblad Assistent, met een Anthropic- of OpenAI-sleutel: het gekozen model (Claude of ChatGPT) leest de live-transcriptie mee en doet suggesties over het laatste onderwerp.");
        var assistModel = Model("Model van de assistent", "assistant_model", [.. ClaudeModels, .. OpenAIModels]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(assistModel, "SetAssistModel");
        var assistEvery = new NumberBox
        {
            Header = "Hoogstens om de zoveel seconden een suggestie", Value = Math.Max(20, Config.Int("assistant_interval_seconds")),
            Minimum = 20, Maximum = 900, SmallChange = 10, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 300,
        };
        panel.Children.Add(Row(assistModel, assistEvery));

        // ---------------------------------------------------------------- opslag en netwerk
        Section("Opslag en netwerk");
        var dirBox = new TextBox { Header = "Map voor de vergaderingen", Text = Config.Str("data_dir"), Width = 450 };
        var pick = new Button { Content = "Kies…", VerticalAlignment = VerticalAlignment.Bottom };
        pick.Click += async (_, _) =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFolderAsync() is { } f) dirBox.Text = f.Path;
        };
        panel.Children.Add(Row(dirBox, pick));
        if (Environment.GetEnvironmentVariable("NOTULIST_DATA") is { Length: > 0 })
            Hint("(Testmodus: NOTULIST_DATA gaat voor op deze map.)");
        Hint("Bestaande vergaderingen blijven in de oude map staan; je opent ze via Vergadering openen › Andere map.");
        var netWait = new NumberBox
        {
            Header = "Zonder internet de eindverwerking zo lang laten wachten (minuten)", Value = Math.Max(1, Config.Int("network_wait_seconds") / 60),
            Minimum = 1, Maximum = 240, SmallChange = 5, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 380,
        };
        panel.Children.Add(netWait);

        var cfg = new HyperlinkButton { Content = "Instellingenbestand openen (config.json)", Padding = new Thickness(0), Margin = new Thickness(0, 14, 0, 0) };
        cfg.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(Config.Path) { UseShellExecute = true }); } catch { } };
        panel.Children.Add(cfg);

        foreach (var c in panel.Children.OfType<FrameworkElement>().Where(c => c is TextBox or NumberBox or ComboBox or PasswordBox))
            c.HorizontalAlignment = HorizontalAlignment.Left;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Instellingen",
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(400, Root.ActualHeight - 220), Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = "Bewaren", CloseButtonText = "Annuleren", DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        // ---------------------------------------------------------------- bewaren
        var changed = new List<string>();
        foreach (var (env, val) in pending)
        {
            Keys.Set(env, val);
            changed.Add(env.StartsWith("GEMINI") ? "Gemini-sleutel" : env.StartsWith("OPENAI") ? "OpenAI-sleutel" : "Anthropic-sleutel");
        }
        void SetIf(string key, JsonNode value, string label)
        {
            if (Config.Node(key)?.ToJsonString() == value.ToJsonString()) return;
            Config.Set(key, value);
            changed.Add(label);
        }
        if (micBox.SelectedItem is string mic) SetIf("mic", mic, "microfoon");
        SetIf("system_audio", sysCheck.IsChecked == true, "computergeluid");
        SetIf("actions_strict", strictActions.IsChecked == true, "actiepunten alleen bij een concrete afspraak");
        SetIf("live_transcription", liveOn.IsChecked == true, "live-transcriptie");
        SetIf("assistant_on", assistOn.IsChecked == true, "assistent meteen aan");
        SetIf("own_name", ownBox.Text.Trim(), "jouw naam");
        if (!double.IsNaN(silence.Value)) SetIf("silence_warn_seconds", (int)Math.Clamp(silence.Value, 10, 600), "stiltewaarschuwing");
        if (langBox.SelectedItem is Language.Option lo) SetIf("language", lo.Code, "taal van de vergadering");
        if (outBox.SelectedItem is Language.Option wo) SetIf("output_language", wo.Code, "schrijftaal");
        string Text(ComboBox c) => (c.Text is { Length: > 0 } t ? t : c.SelectedItem as string ?? "").Trim();
        if (Text(claudeModel) is { Length: > 0 } cm) SetIf("claude_model", cm, "Claude-model");
        if (effort.SelectedItem is Tuple<string, string> ef) SetIf("claude_effort", ef.Item1, "Claude-denkniveau");
        if (Text(openaiModel) is { Length: > 0 } om) SetIf("openai_model", om, "ChatGPT-model");
        if (oEffort.SelectedItem is Tuple<string, string> oe) SetIf("openai_effort", oe.Item1, "ChatGPT-denkniveau");
        if (Text(finalModel) is { Length: > 0 } fm) SetIf("final_model", fm, "model eindtranscriptie");
        if (Text(summaryModel) is { Length: > 0 } sm) SetIf("summary_model", sm, "model samenvatting");
        if (Text(liveModel) is { Length: > 0 } lm) SetIf("live_model", lm, "model live");
        if (Text(assistModel) is { Length: > 0 } am) SetIf("assistant_model", am, "model assistent");
        if (!double.IsNaN(assistEvery.Value)) SetIf("assistant_interval_seconds", (int)Math.Clamp(assistEvery.Value, 20, 900), "interval assistent");
        if (dirBox.Text.Trim() is { Length: > 0 } dir) SetIf("data_dir", dir, "map");
        if (!double.IsNaN(netWait.Value)) SetIf("network_wait_seconds", (int)Math.Clamp(netWait.Value, 1, 240) * 60, "wachttijd netwerk");
        string? warn = null;
        var writer = wClaude.IsChecked == true ? "claude" : wOpenAI.IsChecked == true ? "openai" : "gemini";
        var wname = writer == "openai" ? "ChatGPT" : "Claude";
        if (writer != "gemini" && !Gemini.Fake && Writer.Unavailable(writer) is string reason)
        {
            writer = "gemini";
            warn = reason + " Gemini blijft schrijven.";
        }
        SetIf("writer", writer, "schrijver");

        ApplySettingsToUi();
        SetStatus(changed.Count == 0 ? "Instellingen: niets gewijzigd" : "✓ Instellingen bewaard: " + string.Join(", ", changed));
        if (warn != null) await Info(wname + " niet beschikbaar", warn);
    }

    /// <summary>Gewijzigde instellingen overnemen in het hoofdvenster.</summary>
    void ApplySettingsToUi()
    {
        var was = _loading;
        _loading = true;
        try
        {
            if (!_recording)
            {
                LoadDevices();
                SystemAudioCheck.IsChecked = Config.Bool("system_audio");
                OwnNameBox.Visibility = SystemAudioCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            }
            OwnNameBox.Text = Config.Str("own_name");
            (Writer.IsClaude ? WriterClaude : Writer.IsOpenAI ? WriterOpenAI : WriterGemini).IsChecked = true;
        }
        finally { _loading = was; }
        if (!_recording) ApplyMicProfile();
        UpdatePrepSummary();
        UpdateAssistAvailability();
    }
}
