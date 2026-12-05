using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Notulist;

/// <summary>Microfoon testen en kalibreren: stilte meten, spraak meten, eventueel het lek van de headset.</summary>
public sealed partial class MainWindow
{
    const string TestSentence = "Vandaag bespreken we de begroting, de planning voor volgend jaar en de varia. " +
                                "Wie neemt de actiepunten op?";

    MicProfile? _micProfile;
    double _micGain = 1;

    string MicName => MicBox.SelectedItem as string ?? "";

    /// <summary>Kalibratie van de gekozen microfoon toepassen op versterking, knippen, bewaking en kanaalherkenning.</summary>
    void ApplyMicProfile()
    {
        _micProfile = MicProfile.Load(MicName);
        var p = _micProfile;
        _micGain = p?.Gain ?? 1;
        _micWatch.MinLevel = p?.Threshold ?? 0.004;
        if (_chunker != null) _chunker.MinLevel = p != null ? p.Threshold * _micGain : 0.006;
        if (_system != null)
        {
            _system.MicMin = p != null ? p.Threshold * _micGain : 0.004;
            _system.LeakRatio = p?.LeakRatio ?? 0.25;
        }
        var tip = p is null
            ? "Microfoon testen en kalibreren (nog niet getest)"
            : $"Microfoon testen. Laatste test {p.When:dd-MM-yyyy}: {p.Assess().Verdict}" +
              (_micGain > 1.05 ? $", versterking {_micGain:0.0}x" : "");
        ToolTipService.SetToolTip(MicTestBtn, tip);
        MicTestDot.Fill = p is null ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : p.Assess().Ok ? OkFg : WarnFg;
    }

    async void MicTest_Click(object sender, RoutedEventArgs e)
    {
        if (_recording)
        {
            await Info("Notulist", "Test de microfoon vóór of na de opname.");
            return;
        }
        _player.Stop();
        var mic = MicName;
        var stepText = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap };
        var instr = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var level = new ProgressBar { Maximum = 100, Width = 300, VerticalAlignment = VerticalAlignment.Center };
        var levelTxt = new TextBlock { Width = 70, VerticalAlignment = VerticalAlignment.Center, Foreground = Res("TextFillColorSecondaryBrush") };
        var levelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        levelRow.Children.Add(new TextBlock { Text = "Niveau", VerticalAlignment = VerticalAlignment.Center, Width = 60 });
        levelRow.Children.Add(level);
        levelRow.Children.Add(levelTxt);
        var progress = new ProgressBar { Maximum = 100, Visibility = Visibility.Collapsed };
        var toneCheck = new CheckBox
        {
            Content = "Ook de headset testen (online vergadering): speelt kort een toon af",
            IsChecked = SystemAudioCheck.IsChecked == true,
        };
        var results = new StackPanel { Spacing = 4 };
        var forget = new HyperlinkButton { Content = "Kalibratie van deze microfoon wissen", Padding = new Thickness(0) };
        var panel = new StackPanel { Spacing = 10, MinWidth = 460 };
        foreach (var x in new UIElement[] { stepText, instr, levelRow, progress, toneCheck, results, forget }) panel.Children.Add(x);

        void ShowProfile(MicProfile? p, string? note = null)
        {
            results.Children.Clear();
            Show(forget, p != null);
            if (p is null)
            {
                stepText.Text = "Microfoon testen";
                instr.Text = $"Microfoon: {mic}\n\nDe test duurt ongeveer 12 seconden: eerst 3 s stilte, dan lees je een zin voor. " +
                             "Doe de test op de plaats en met de opstelling van de vergadering. Notulist past daarna de " +
                             "versterking en de spraakdrempel aan voor deze microfoon.";
                return;
            }
            var (ok, verdict, advice) = p.Assess();
            stepText.Text = (ok ? "✓ " : "⚠ ") + verdict;
            stepText.Foreground = ok ? OkFg : WarnFg;
            instr.Text = advice;
            void Row(string k, string v)
            {
                var g = new Grid { ColumnSpacing = 10 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(new TextBlock { Text = k, Foreground = Res("TextFillColorSecondaryBrush") });
                var t = new TextBlock { Text = v, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(t, 1);
                g.Children.Add(t);
                results.Children.Add(g);
            }
            Row("Achtergrondruis", $"{MicProfile.Db(p.Noise):0} dB");
            if (!p.Usable)
            {
                Row("Piek", $"{MicProfile.Db(p.Peak):0} dB");
                if (p.Leak > 0 || note != null) Row("Computergeluid", note == null ? "opgevangen" : "niet opgevangen");
                results.Children.Add(new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, Foreground = Res("TextFillColorSecondaryBrush"),
                    Text = _micProfile != null ? "Niet bewaard: de vorige kalibratie van deze microfoon blijft gelden."
                                               : "Niet bewaard: Notulist gebruikt de standaardinstellingen.",
                });
                if (note != null) results.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Foreground = WarnFg });
                return;
            }
            Row("Spraak", $"{MicProfile.Db(p.Speech):0} dB");
            Row("Verschil stem/ruis", $"{p.SnrDb:0} dB" + (p.SnrDb >= 20 ? " (goed)" : p.SnrDb >= 12 ? " (redelijk)" : " (te weinig)"));
            Row("Piek", $"{MicProfile.Db(p.Peak):0} dB" + (p.Clip > 0.002 ? $", {p.Clip:P1} afgekapt" : ""));
            Row("Versterking door Notulist", p.Gain > 1.05 ? $"{p.Gain:0.0}x" : "geen");
            if (p.Leak > 0) Row("Lek headset → microfoon", $"{p.Leak:P0}" + (p.Leak > 0.2 ? " (veel: zet de headset stiller of draag ze anders)" : ""));
            Row("Getest op", p.When.ToString("dd-MM-yyyy HH:mm"));
            if (note != null) results.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Foreground = WarnFg });
        }

        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Microfoon testen en kalibreren", Content = panel,
            PrimaryButtonText = _micProfile is null ? "Test starten" : "Opnieuw testen",
            SecondaryButtonText = "Opname beluisteren", CloseButtonText = "Sluiten",
            IsSecondaryButtonEnabled = false, DefaultButton = ContentDialogButton.Primary,
        };
        ShowProfile(_micProfile);
        byte[]? speech = null;
        bool running = false;
        forget.Click += (_, _) =>
        {
            MicProfile.Forget(mic);
            ApplyMicProfile();
            ShowProfile(null);
            stepText.ClearValue(TextBlock.ForegroundProperty);
            d.PrimaryButtonText = "Test starten";
        };

        d.SecondaryButtonClick += (_, a) =>
        {
            a.Cancel = true;
            if (speech is null) return;
            if (_player.Playing) { _player.Stop(); return; }
            try { _player.Play(Calibration.ApplyGain(speech, _micGain), 0); }
            catch (Exception ex) { instr.Text = "Afspelen lukt niet: " + ex.Message; }
        };
        d.Closing += (_, a) => { if (running) a.Cancel = true; };

        d.PrimaryButtonClick += async (_, a) =>
        {
            a.Cancel = true;
            if (running) return;
            running = true;
            d.IsPrimaryButtonEnabled = d.IsSecondaryButtonEnabled = false;
            d.CloseButtonText = "";
            results.Children.Clear();
            stepText.ClearValue(TextBlock.ForegroundProperty);
            Show(forget, false);
            toneCheck.IsEnabled = false;
            progress.Visibility = Visibility.Visible;
            var buf = new List<byte>();
            var lk = new object();
            double lvl = 0;
            Recorder? rec = null;
            SystemAudio? sys = null;
            try
            {
                rec = new Recorder(DeviceId(), data =>
                {
                    lock (lk) buf.AddRange(data);
                    lvl = Util.Rms(data);
                });
                rec.Start();
                byte[] Take()
                {
                    lock (lk)
                    {
                        var r = buf.ToArray();
                        buf.Clear();
                        return r;
                    }
                }
                async Task Phase(string step, string text, double seconds)
                {
                    stepText.Text = step;
                    instr.Text = text;
                    var t0 = DateTime.Now;
                    while ((DateTime.Now - t0).TotalSeconds < seconds)
                    {
                        var el = (DateTime.Now - t0).TotalSeconds;
                        progress.Value = 100 * el / seconds;
                        level.Value = lvl > 0 ? Math.Clamp((Math.Log10(lvl + 1e-5) + 3) * 45, 0, 100) : 0;
                        levelTxt.Text = $"{MicProfile.Db(lvl):0} dB";
                        await Task.Delay(100);
                    }
                }
                int steps = toneCheck.IsChecked == true ? 3 : 2;
                await Phase($"Stap 1 van {steps}: stilte", "Zeg niets en wacht even…", 0.5);
                Take();                                                        // opstarten overslaan
                await Phase($"Stap 1 van {steps}: stilte", "Zeg niets en wacht even… (de achtergrondruis wordt gemeten)", 3);
                var silence = Take();
                await Phase($"Stap 2 van {steps}: spreken", $"Lees hardop voor, op je gewone toon en afstand:\n\n\"{TestSentence}\"", 7);
                speech = Take();
                double leak = 0;
                string? note = null;
                if (steps == 3)
                {
                    stepText.Text = $"Stap 3 van {steps}: headset";
                    instr.Text = "Zeg niets: er klinkt 2 s een toon in je headset of luidsprekers.";
                    sys = new SystemAudio();
                    sys.Start();
                    await Task.Delay(400);
                    Take();
                    var sysLv = new List<double>();
                    _player.Play(Calibration.Tone(440, 2, 0.15), 0);
                    var t0 = DateTime.Now;
                    while ((DateTime.Now - t0).TotalSeconds < 2.2)
                    {
                        await Task.Delay(100);
                        sys.MixInto(new byte[3200]);
                        if ((DateTime.Now - t0).TotalSeconds > 0.4) sysLv.Add(sys.LastSysLevel);
                        progress.Value = 100 * (DateTime.Now - t0).TotalSeconds / 2.2;
                    }
                    _player.Stop();
                    var micTone = Calibration.Frames(Take()).Skip(4).DefaultIfEmpty(0).Average();
                    var sysLevel = sysLv.Count > 0 ? sysLv.OrderBy(x => x).ElementAt(sysLv.Count / 2) : 0;
                    var noise = Calibration.Frames(silence).DefaultIfEmpty(0).OrderBy(x => x).ElementAt(Math.Max(0, Calibration.Frames(silence).Count / 2));
                    leak = Calibration.Leak(micTone, noise, sysLevel);
                    if (sysLevel <= 0.002)
                        note = "⚠ De toon werd niet opgevangen als computergeluid. Staat het geluid niet gedempt? Bij een online " +
                               "vergadering komen de anderen dan misschien niet in de opname.";
                    Log.Write($"microfoontest: toon computergeluid {sysLevel:0.0000}, microfoon {micTone:0.0000}, lek {leak:P0}");
                }
                rec.Stop();
                rec = null;
                var p = Calibration.Analyze(silence, speech, leak);
                if (p.Usable)
                {
                    MicProfile.Save(mic, p);
                    ApplyMicProfile();
                }
                Log.Write($"microfoontest {mic}: ruis {p.Noise:0.0000}, spraak {p.Speech:0.0000}, piek {p.Peak:0.00}, " +
                          $"afgekapt {p.Clip:P2}, verschil {p.SnrDb:0} dB, versterking {p.Gain:0.0}x, drempel {p.Threshold:0.0000}: {p.Assess().Verdict}");
                ShowProfile(p, note);
                SetStatus((p.Assess().Ok ? "✓ Microfoon getest: " : "⚠ Microfoon getest: ") + p.Assess().Verdict);
                d.IsSecondaryButtonEnabled = p.Usable;
            }
            catch (Exception ex)
            {
                stepText.Text = "⚠ Test mislukt";
                stepText.Foreground = WarnFg;
                instr.Text = ex.Message;
                Log.Write("microfoontest: " + ex);
            }
            finally
            {
                try { rec?.Stop(); } catch { }
                sys?.Dispose();
                running = false;
                progress.Visibility = Visibility.Collapsed;
                level.Value = 0;
                levelTxt.Text = "";
                toneCheck.IsEnabled = true;
                d.IsPrimaryButtonEnabled = true;
                d.PrimaryButtonText = "Opnieuw testen";
                d.CloseButtonText = "Sluiten";
            }
        };
        await d.ShowAsync();
        _player.Stop();
    }
}
