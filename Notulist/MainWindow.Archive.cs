using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Notulist;

/// <summary>
/// Tabblad Archief: zoeken in alle vergaderingen (zonder AI) en een vraag stellen over meerdere vergaderingen (met de
/// gekozen schrijver, met bronnen). Een treffer opent de vergadering en speelt de opname af vanaf dat moment.
/// Ook: spreektijd per deelnemer (tabblad Transcriptie) en de bewaartermijn van de opnames (menu ⋯ bij de reeks).
/// </summary>
public sealed partial class MainWindow
{
    const string ScopeAll = "Alle vergaderingen";
    CancellationTokenSource? _archiveCts;

    // ------------------------------------------------------------------ bereik
    void LoadArchiveScope()
    {
        var keep = ArchiveScope.SelectedItem as string;
        var items = new List<string> { ScopeAll };
        items.AddRange(Series.Names().Select(n => "Reeks: " + n));
        items.Add("Zonder reeks");
        ArchiveScope.ItemsSource = items;
        var cur = Series.Current;
        ArchiveScope.SelectedItem = keep != null && items.Contains(keep) ? keep : cur != "" ? "Reeks: " + cur : ScopeAll;
        if (ArchiveHint.Text == "")
            ArchiveHint.Text = $"{Archive.Meetings().Count} vergaderingen in {Config.DataDir}. Zoek op woorden (\"tussen aanhalingstekens\" " +
                               "voor een exacte zin), of stel een vraag.";
    }

    /// <summary>null = alle, "" = zonder reeks, anders de naam van de reeks.</summary>
    string? ArchiveSeries => ArchiveScope.SelectedItem switch
    {
        string s when s.StartsWith("Reeks: ") => s["Reeks: ".Length..],
        "Zonder reeks" => "",
        _ => null,
    };

    void ArchiveQuery_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        // een zin die op een vraag lijkt, gaat naar de AI; anders gewoon zoeken
        var q = ArchiveQuery.Text.Trim();
        if (q.EndsWith('?') && q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3) ArchiveAsk_Click(sender, e);
        else ArchiveSearch_Click(sender, e);
    }

    // ------------------------------------------------------------------ zoeken
    async void ArchiveSearch_Click(object sender, RoutedEventArgs e)
    {
        var q = ArchiveQuery.Text.Trim();
        if (q == "") return;
        Log.Step("archief: zoeken");
        var series = ArchiveSeries;
        ArchiveBusy.IsActive = true;
        List<ArchiveHit> hits;
        try { hits = await Task.Run(() => Archive.Search(q, series, 301)); }
        catch (Exception ex)
        {
            ArchiveBusy.IsActive = false;
            ArchiveHint.Text = "⚠ Zoeken lukt niet: " + ex.Message;
            return;
        }
        ArchiveBusy.IsActive = false;
        ArchivePanel.Children.Clear();
        var meetings = hits.Select(h => h.Meeting.Dir).Distinct().Count();
        ArchiveHint.Text = hits.Count == 0 ? $"Niets gevonden voor \"{q}\"."
            : $"{Math.Min(hits.Count, 300)}{(hits.Count > 300 ? "+" : "")} treffers in {meetings} vergadering(en). Klik een regel om de vergadering " +
              "te openen en vanaf dat moment te beluisteren.";
        var terms = Archive.Terms(q);
        foreach (var g in hits.Take(300).GroupBy(h => h.Meeting.Dir))
        {
            var m = g.First().Meeting;
            ArchivePanel.Children.Add(new TextBlock
            {
                Text = $"{m.Title} · {m.Created:dd-MM-yyyy}{(m.Series != "" ? " · " + m.Series : "")}", FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 2), TextWrapping = TextWrapping.Wrap,
            });
            foreach (var h in g) ArchivePanel.Children.Add(HitButton(h, terms));
        }
    }

    Button HitButton(ArchiveHit h, IReadOnlyList<string> terms)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        var where = h.Where == "transcriptie" ? (h.Seconds is double t ? $"▶ {Util.FmtT(t)}  " : "") : $"[{h.Where}]  ";
        tb.Inlines.Add(new Run { Text = where, Foreground = Res("TextFillColorSecondaryBrush") });
        if (h.Speaker != "") tb.Inlines.Add(new Run { Text = h.Speaker + ": ", FontWeight = FontWeights.SemiBold, Foreground = Render.NameBrush });
        AddHighlighted(tb.Inlines, Snippet(h.Text, terms), terms);
        var b = new Button
        {
            Content = tb, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Res("SubtleFillColorTransparentBrush"), BorderThickness = new Thickness(0), Padding = new Thickness(8, 4, 8, 4),
        };
        ToolTipService.SetToolTip(b, h.Where == "transcriptie" ? "Vergadering openen en hier beginnen af te spelen" : $"Vergadering openen ({h.Where})");
        b.Click += async (_, _) => await OpenArchiveHit(h.Meeting, h.Where, h.Seconds);
        return b;
    }

    static string Snippet(string text, IReadOnlyList<string> terms, int max = 260)
    {
        if (text.Length <= max) return text;
        var f = Archive.Fold(text);
        var at = terms.Select(t => f.IndexOf(t, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        var from = Math.Max(0, Math.Min(at - 80, text.Length - max));
        return (from > 0 ? "…" : "") + text.Substring(from, Math.Min(max, text.Length - from)) + (from + max < text.Length ? "…" : "");
    }

    static void AddHighlighted(InlineCollection inl, string text, IReadOnlyList<string> terms)
    {
        // Fold behoudt de lengte voor gewone Latijnse tekst; anders gewoon zonder markering
        var f = Archive.Fold(text);
        if (f.Length != text.Length)
        {
            inl.Add(new Run { Text = text });
            return;
        }
        var mark = new bool[text.Length];
        foreach (var t in terms)
            for (int i = f.IndexOf(t, StringComparison.Ordinal); i >= 0; i = f.IndexOf(t, i + t.Length, StringComparison.Ordinal))
                for (int k = i; k < i + t.Length; k++) mark[k] = true;
        int s = 0;
        for (int i = 1; i <= text.Length; i++)
        {
            if (i < text.Length && mark[i] == mark[s]) continue;
            var run = new Run { Text = text[s..i] };
            if (mark[s]) run.FontWeight = FontWeights.Bold;
            inl.Add(run);
            s = i;
        }
    }

    async Task OpenArchiveHit(ArchiveMeeting am, string where, double? seconds)
    {
        if (_meeting?.Dir is not string cur || !string.Equals(Path.GetFullPath(cur), Path.GetFullPath(am.Dir), StringComparison.OrdinalIgnoreCase))
        {
            await OpenMeeting(am.Dir);
            if (_meeting?.Dir is not string now || !string.Equals(Path.GetFullPath(now), Path.GetFullPath(am.Dir), StringComparison.OrdinalIgnoreCase))
                return;                              // niet geopend (opname loopt, geweigerd ...)
        }
        Tabs.SelectedItem = where switch
        {
            "verslag" when _meeting!.Outputs.ContainsKey("verslag") => TabReport,
            "samenvatting" when _meeting!.Outputs.ContainsKey("samenvatting") => TabSummary,
            _ => TabTranscript,
        };
        if (seconds is double t)
        {
            if (_meeting!.AudioDeleted != null) SetStatus($"Geopend: {am.Title}. De opname is verwijderd (bewaartermijn); naluisteren kan niet meer.");
            else PlayAt(t);
        }
    }

    // ------------------------------------------------------------------ vraag over meerdere vergaderingen
    async void ArchiveAsk_Click(object sender, RoutedEventArgs e)
    {
        var q = ArchiveQuery.Text.Trim();
        if (q == "") return;
        Log.Step("archief: vraag");
        var series = ArchiveSeries;
        // gekozen schrijver niet beschikbaar: nooit stilzwijgend een andere dienst; de gebruiker kiest zelf
        var writer = Config.Str("writer") is "claude" or "openai" ? Config.Str("writer") : "gemini";
        if (Writer.Unavailable(writer) is string why)
        {
            if (!await Ask("Andere AI-dienst?", $"{why}\n\nDe vraag met {Archive.WriterLabel("gemini")} stellen? Dan gaan de gegevens " +
                                               "uit het archief naar Google.", "Met Gemini", "Annuleren"))
                return;
            writer = "gemini";
        }
        Archive.AskPlan plan;
        ArchiveBusy.IsActive = true;
        try { plan = await Task.Run(() => Archive.Plan(q, series, writer)); }
        catch (Exception ex)
        {
            ArchiveBusy.IsActive = false;
            ArchiveHint.Text = "⚠ " + ex.Message;
            return;
        }
        ArchiveBusy.IsActive = false;
        // eerst tonen wat er naar wie gaat (vertrouwelijke vergaderingen), tenzij de gebruiker dat niet meer wil zien
        if (plan.Labels.Count > 0 && !Config.Bool("archive_no_confirm"))
        {
            var again = new CheckBox { Content = "Dit niet meer vragen" };
            var sp = new StackPanel { Spacing = 10, MaxWidth = 480 };
            sp.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"Naar {plan.WriterLabel} gaan gegevens uit {plan.Labels.Count} vergadering(en) " +
                       $"({(series is null ? "alle vergaderingen" : series == "" ? "vergaderingen zonder reeks" : "reeks " + series)}):\n\n" +
                       $"• {plan.Docs} volledige verslag(en) of samenvatting(en)\n" +
                       $"• {plan.Passages} passage(s) uit de transcripties, alleen waar je vraag aan bod komt\n\n" +
                       $"Samen ongeveer {plan.Chars / 1000.0:0.#} duizend tekens. Audio wordt niet verstuurd.",
            });
            sp.Children.Add(again);
            var d = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = "Vraag versturen?", Content = sp, PrimaryButtonText = "Versturen",
                CloseButtonText = "Annuleren", DefaultButton = ContentDialogButton.Primary,
            };
            if (await d.ShowAsync() != ContentDialogResult.Primary) return;
            if (again.IsChecked == true) Config.Set("archive_no_confirm", true);
        }
        _archiveCts?.Cancel();
        var cts = _archiveCts = new CancellationTokenSource();
        ArchiveBusy.IsActive = true;
        ArchiveAskBtn.IsEnabled = false;
        ArchiveHint.Text = $"{plan.WriterLabel} leest {plan.Labels.Count} vergadering(en)…";
        ArchivePanel.Children.Clear();
        try
        {
            var a = await Task.Run(() => Archive.Ask(plan, cts.Token));
            if (cts.IsCancellationRequested) return;
            ArchiveHint.Text = a.Meetings == 0 ? "" : $"Antwoord van {a.Writer}, op basis van {a.Meetings} vergadering(en). " +
                                                     "Controleer belangrijke punten in de bron.";
            var labels = a.Labels;
            // [M3 12:34] wordt leesbaar: [titel 12-03 · 12:34]
            var shown = System.Text.RegularExpressions.Regex.Replace(a.Text, @"\b(M\d+)\b", mt =>
                labels.TryGetValue(mt.Value, out var m) ? $"{Short(m.Title)} {m.Created:dd-MM-yyyy}" : mt.Value);
            var body = new RichTextBlock { IsTextSelectionEnabled = true, FontSize = 15, LineHeight = 22 };
            Render.Markdown(body, shown);
            ArchivePanel.Children.Add(new Border
            {
                Child = body, Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                BorderBrush = Res("CardStrokeColorDefaultBrush"), Background = Res("CardBackgroundFillColorDefaultBrush"),
            });
            var cites = Archive.Citations(a.Text, labels);
            if (cites.Count > 0)
            {
                ArchivePanel.Children.Add(new TextBlock { Text = "Bronnen", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
                foreach (var (_, m, t) in cites)
                {
                    var b = new Button
                    {
                        Content = $"{(t is double s ? "▶ " + Util.FmtT(s) + "  " : "")}{m.Title} · {m.Created:dd-MM-yyyy}",
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = Res("SubtleFillColorTransparentBrush"), BorderThickness = new Thickness(0), Padding = new Thickness(8, 4, 8, 4),
                    };
                    b.Click += async (_, _) => await OpenArchiveHit(m, "transcriptie", t);
                    ArchivePanel.Children.Add(b);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("archief: vraag mislukt: " + ex.Message);
            ArchiveHint.Text = "⚠ " + (ex is AiException ? ex.Message : "De vraag lukte niet: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_archiveCts, cts))
            {
                ArchiveBusy.IsActive = false;
                ArchiveAskBtn.IsEnabled = true;
            }
        }
    }

    static string Short(string s) => s.Length <= 40 ? s : s[..38] + "…";

    // ------------------------------------------------------------------ spreektijd
    async void SpeakTime_Click(object sender, RoutedEventArgs e)
    {
        if (_meeting is not { } m) return;
        var chunks = m.Snapshot().Chunks;
        var list = Archive.SpeakingTime(m.TranscriptMarkdown(), chunks.Count > 0 ? chunks : Archive.LoadChunks(m.Dir));
        if (list.Count == 0)
        {
            await Info("Spreektijd", "Er staan geen sprekernamen in de transcriptie.");
            return;
        }
        bool timed = list.Any(x => x.Seconds > 0);
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < list.Count; i++)
        {
            var x = list[i];
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = x.Name, VerticalAlignment = VerticalAlignment.Center };
            var bar = new ProgressBar { Value = x.Share * 100, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
            var val = new TextBlock
            {
                Text = timed ? $"{Util.FmtT(x.Seconds)}  ({x.Share:P0})" : $"{x.Share:P0}  ({x.Words} woorden)",
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(name, i);
            Grid.SetRow(bar, i);
            Grid.SetColumn(bar, 1);
            Grid.SetRow(val, i);
            Grid.SetColumn(val, 2);
            grid.Children.Add(name);
            grid.Children.Add(bar);
            grid.Children.Add(val);
        }
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(grid);
        sp.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Res("TextFillColorSecondaryBrush"),
            Text = "Geschat uit de transcriptie: per deel van ± 3 minuten verdeeld naar het aantal woorden van elke spreker. " +
                   "Pauzes tellen mee bij wie toen sprak. Klopt een sprekernaam niet, gebruik dan eerst Sprekers hernoemen.",
        });
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = $"Spreektijd: {m.Title}", Content = new ScrollViewer { Content = sp, MaxHeight = 480 },
            CloseButtonText = "Sluiten",
        };
        await d.ShowAsync();
    }

    // ------------------------------------------------------------------ bewaartermijn
    static readonly (int Days, string Label)[] RetentionChoices =
        [(0, "Altijd bewaren"), (7, "1 week"), (30, "1 maand"), (90, "3 maanden"), (182, "6 maanden"), (365, "1 jaar")];

    static string RetentionLabel(int days) =>
        RetentionChoices.FirstOrDefault(c => c.Days == days).Label ?? $"{days} dagen";

    async Task EditRetention()
    {
        var cur = Series.Current;
        var days = Archive.RetentionDays(cur);
        var box = new ComboBox { ItemsSource = RetentionChoices.Select(c => c.Label).ToList(), MinWidth = 200 };
        box.SelectedItem = RetentionLabel(days);
        if (box.SelectedItem is null) box.SelectedIndex = 0;
        var sp = new StackPanel { Spacing = 10, MaxWidth = 460 };
        sp.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = (cur != "" ? $"Voor de reeks \"{cur}\": " : "Voor vergaderingen zonder reeks: ") +
                   "hoelang blijft de opname (de audio) van een afgewerkte vergadering bewaard?",
        });
        sp.Children.Add(box);
        sp.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Res("TextFillColorSecondaryBrush"),
            Text = "Daarna verwijdert Notulist bij het opstarten opname.wav en de audiostukken naar de prullenbak. Transcriptie, " +
                   "samenvatting, verslag, notities en acties blijven. Naluisteren en opnieuw transcriberen kan dan niet meer. " +
                   "Alleen vergaderingen met een transcriptie én een verslag of samenvatting komen in aanmerking.",
        });
        var d = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Opnames bewaren", Content = sp, PrimaryButtonText = "Bewaren", CloseButtonText = "Annuleren",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await d.ShowAsync() != ContentDialogResult.Primary) return;
        var nd = RetentionChoices.FirstOrDefault(c => c.Label == box.SelectedItem as string).Days;
        var old = days;
        if (!Archive.SetRetentionDays(cur, nd))
        {
            // niet bewaard: ook niets verwijderen op basis van een termijn die na herstarten niet meer bestaat
            await Info("Bewaartermijn niet gewijzigd", "De instelling kon niet bewaard worden" + (Config.LastError is { } why ? $" ({why})" : "") +
                       ". Er is niets verwijderd.");
            return;
        }
        Log.Write($"bewaartermijn {(cur != "" ? "reeks " + cur : "zonder reeks")}: {RetentionLabel(nd)}");
        if (nd == 0)
        {
            SetStatus("✓ Opnames worden altijd bewaard");
            return;
        }
        // meteen tonen wat er nu zou verdwijnen, en pas na een bevestiging verwijderen
        var now = DateTime.Now;
        var exp = Archive.Expired(now, _meeting?.Dir);
        if (exp.Count == 0)
        {
            SetStatus($"✓ Opnames bewaren: {RetentionLabel(nd)}; er is nu nog niets ouder");
            return;
        }
        var mb = exp.Sum(x => x.Bytes) / 1_000_000.0;
        var list = string.Join("\n", exp.Take(8).Select(x => $"• {x.Created:dd-MM-yyyy} {x.Title}")) + (exp.Count > 8 ? $"\n• … en nog {exp.Count - 8}" : "");
        if (await Ask("Opnames verwijderen?", $"Volgens de bewaartermijn mag nu de audio van {exp.Count} vergadering(en) weg ({mb:0} MB):\n\n{list}\n\n" +
                                             "Ze gaan naar de prullenbak; transcripties en verslagen blijven.", "Nu verwijderen", "Annuleren"))
        {
            var (n, bytes) = await Task.Run(() => Archive.DeleteExpired(now, _meeting?.Dir));
            SetStatus($"✓ Audio van {n} vergadering(en) naar de prullenbak ({bytes / 1_000_000.0:0} MB)");
        }
        else
        {
            if (Archive.SetRetentionDays(cur, old)) SetStatus("Bewaartermijn niet gewijzigd");
            else await Info("Bewaartermijn niet teruggezet", $"De vorige termijn ({RetentionLabel(old).ToLowerInvariant()}) kon niet teruggezet worden " +
                            $"({Config.LastError}); de nieuwe termijn ({RetentionLabel(nd).ToLowerInvariant()}) blijft gelden. Zet hem via " +
                            "Opnames bewaren terug zodra dat kan.");
        }
    }

    /// <summary>Bij het opstarten: opnames die volgens de bewaartermijn weg mogen, verwijderen.</summary>
    async Task RetentionCleanup()
    {
        try
        {
            var (n, bytes) = await Task.Run(() => Archive.DeleteExpired(DateTime.Now, _meeting?.Dir));
            if (n > 0) SetStatus($"Bewaartermijn: audio van {n} vergadering(en) naar de prullenbak ({bytes / 1_000_000.0:0} MB)");
        }
        catch (Exception e) { Log.Write("bewaartermijn: " + e.Message); }
    }
}
