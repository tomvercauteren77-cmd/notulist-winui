using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Notulist;

/// <summary>
/// AI-assistent (tabblad Assistent, met een Anthropic- of OpenAI-sleutel). Actief: telkens als er nieuwe live-tekst is, en
/// hoogstens om de assistant_interval_seconds, leest Claude of ChatGPT de vergadering tot nu toe en doet suggesties over het laatste
/// onderwerp. "Nu vragen" (F9) of een eigen vraag kan altijd.
/// </summary>
public sealed partial class MainWindow
{
    readonly List<Suggestion> _suggestions = new();
    CancellationTokenSource? _assistCts;
    bool _assistBusy;
    DateTime _assistLast = DateTime.MinValue;
    string _assistSeen = "";                 // transcriptie bij de laatste automatische vraag
    Meeting? _assistMeeting;                 // de vergadering waarvan de suggesties getoond worden

    /// <summary>Tabblad tonen of verbergen naargelang er een Anthropic- of OpenAI-sleutel is.</summary>
    void UpdateAssistAvailability()
    {
        var ok = Assistant.Available;
        if (!ok)
        {
            if (AssistToggle.IsOn) AssistToggle.IsOn = false;
            if (ReferenceEquals(Tabs.SelectedItem, TabAssist)) Tabs.SelectedItem = TabLive;
        }
        Show(TabAssist, ok);
        UpdateAssistHint();
    }

    void UpdateAssistHint()
    {
        var every = Math.Max(20, Config.Int("assistant_interval_seconds"));
        AssistHint.Text = _meeting is null
            ? $"Start een vergadering. Daarna leest de assistent ({Assistant.Vendor}, {Assistant.Model}) de live-transcriptie mee."
            : _meeting is { Live: false }
                ? "Deze vergadering loopt zonder live-transcriptie (Instellingen of menu Vergaderreeks): de assistent heeft dan niets om mee te lezen."
            : AssistToggle.IsOn
                ? $"Actief: bij nieuwe tekst hoogstens om de {every} s een suggestie over het laatste onderwerp. De transcriptie gaat naar {Assistant.Company}."
                : $"Zet de assistent aan om automatisch suggesties te krijgen, of klik Nu vragen. De transcriptie gaat dan naar {Assistant.Company}.";
        AssistNowBtn.IsEnabled = _meeting != null && !_assistBusy;
        AssistBusy.IsActive = _assistBusy;
    }

    void AssistToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (AssistToggle.IsOn && (!Assistant.Available || _meeting is { Live: false }))
        {
            AssistToggle.IsOn = false;
            return;
        }
        if (AssistToggle.IsOn)
        {
            _assistLast = DateTime.MinValue;          // meteen een eerste suggestie als er al tekst is
            Log.Write("assistent aan");
        }
        else
        {
            _assistCts?.Cancel();
            Log.Write("assistent uit");
        }
        UpdateAssistHint();
    }

    void AssistNow_Click(object sender, RoutedEventArgs e) => _ = AskAssistant("");

    void AssistQuestion_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || AssistQuestion.Text.Trim() == "") return;
        e.Handled = true;
        var q = AssistQuestion.Text.Trim();
        AssistQuestion.Text = "";
        _ = AskAssistant(q);
    }

    /// <summary>Vanuit de klok (elke 300 ms): automatisch vragen als de assistent actief is en er nieuwe tekst is.</summary>
    void AssistTick()
    {
        var m = _meeting;
        if (!ReferenceEquals(m, _assistMeeting)) ResetAssistant(m);
        if (!AssistToggle.IsOn || _assistBusy || m is null || !m.Live) return;
        if ((DateTime.Now - _assistLast).TotalSeconds < Math.Max(20, Config.Int("assistant_interval_seconds"))) return;
        var snap = m.Snapshot();
        var text = Assistant.Transcript(snap.Chunks, m.AgendaMarks);
        if (text == "" || text == _assistSeen) return;
        _ = AskAssistant("", text);
    }

    /// <summary>Andere vergadering: suggesties leegmaken (ze staan in assistent.md van de vorige).</summary>
    void ResetAssistant(Meeting? m)
    {
        _assistCts?.Cancel();
        _assistMeeting = m;
        _suggestions.Clear();
        _assistSeen = "";
        _assistLast = DateTime.MinValue;
        AssistPanel.Children.Clear();
        UpdateAssistHint();
    }

    async Task AskAssistant(string question, string? transcript = null)
    {
        var m = _meeting;
        if (m is null || _assistBusy || !Assistant.Available) return;
        transcript ??= Assistant.Transcript(m.Snapshot().Chunks, m.AgendaMarks);
        if (transcript == "")
        {
            SetStatus("Assistent: nog geen tekst in de live-transcriptie");
            return;
        }
        SaveNotes();
        _assistBusy = true;
        _assistLast = DateTime.Now;
        if (question == "") _assistSeen = transcript;
        _assistCts = new CancellationTokenSource();
        var ct = _assistCts.Token;
        var seconds = _chunker?.Seconds ?? 0;
        var (card, body) = AssistCard(question, seconds);
        AssistPanel.Children.Insert(0, card);
        UpdateAssistHint();

        var sb = new StringBuilder();
        var dirty = 0;
        void OnText(string t)
        {
            lock (sb) sb.Append(t);
            if (Interlocked.Exchange(ref dirty, 1) == 1) return;
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    await Task.Delay(150);
                    Interlocked.Exchange(ref dirty, 0);
                    string now;
                    lock (sb) now = sb.ToString();
                    if (!ct.IsCancellationRequested) Render.Markdown(body, now);
                }
                catch (Exception e) { Log.Crash("assistent tonen", e); }
            });
        }
        try
        {
            var prev = _suggestions.ToList();
            var text = await Task.Run(() => Assistant.Ask(m, transcript, prev, question, OnText, ct), ct);
            if (!ReferenceEquals(m, _meeting)) return;
            Render.Markdown(body, text);
            var s = new Suggestion(DateTime.Now, seconds, question, text);
            _suggestions.Add(s);
            Assistant.Save(m, s);
            SetStatus("✓ Assistent: " + (question != "" ? "antwoord" : "nieuwe suggestie"));
        }
        catch (OperationCanceledException)
        {
            Render.Markdown(body, "*(gestopt)*");
        }
        catch (Exception ex)
        {
            Log.Write("assistent: " + ex.Message);
            Render.Markdown(body, "⚠ " + (ex is AiException ? ex.Message : "Fout: " + ex.Message));
            if (ex is AiException { Message: var msg } && (msg.Contains("401") || msg.Contains("authentication", StringComparison.OrdinalIgnoreCase)))
                AssistToggle.IsOn = false;
            _assistLast = DateTime.Now;        // bij een fout niet meteen opnieuw proberen
        }
        finally
        {
            _assistBusy = false;
            UpdateAssistHint();
        }
    }

    (Border Card, RichTextBlock Body) AssistCard(string question, double seconds)
    {
        var head = new TextBlock { FontSize = 12, Foreground = Res("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap };
        head.Text = $"{DateTime.Now:HH:mm} · opname {Util.FmtT(seconds)}" + (question != "" ? $" · vraag: {question}" : "");
        var body = new RichTextBlock { IsTextSelectionEnabled = true, FontSize = 15, LineHeight = 22 };
        Render.Markdown(body, "*denkt na…*");
        var sp = new StackPanel { Spacing = 4 };
        sp.Children.Add(head);
        sp.Children.Add(body);
        var card = new Border
        {
            Child = sp, Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            BorderBrush = Res("CardStrokeColorDefaultBrush"), Background = Res("CardBackgroundFillColorDefaultBrush"),
        };
        return (card, body);
    }
}
