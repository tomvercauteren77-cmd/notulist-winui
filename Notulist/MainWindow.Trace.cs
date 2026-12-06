using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Notulist;

// Spoor van de handelingen van de gebruiker (klikken, tabbladen), zodat een fout in het logboek
// de laatste stappen ervoor toont (Log.Step / Log.Crash). Geen ingetypte tekst.
public sealed partial class MainWindow
{
    void HookTrace()
    {
        if (Content is UIElement root)
            root.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) => Log.Step("klik: " + Describe(e.OriginalSource as DependencyObject))), true);
        Tabs.SelectionChanged += (_, _) =>
            Log.Step("tabblad: " + (Tabs.SelectedItem is TabViewItem t ? (t.Name != "" ? t.Name : t.Header?.ToString()) : "?"));
    }

    static string Describe(DependencyObject? src)
    {
        for (var d = src; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is not (ButtonBase or ToggleSwitch or TextBox or ComboBox or TabViewItem or ListViewItem or NumberBox or Slider))
                continue;
            var fe = (FrameworkElement)d;
            var name = AutomationProperties.GetName(fe);
            if (string.IsNullOrEmpty(name)) name = fe.Name;
            if (string.IsNullOrEmpty(name) && d is ContentControl { Content: string s }) name = s;
            if (string.IsNullOrEmpty(name) && d is TextBox tb) name = tb.PlaceholderText;
            if (string.IsNullOrEmpty(name) && fe.Tag is string tag) name = tag;
            return $"{d.GetType().Name} '{name}'";
        }
        return src?.GetType().Name ?? "?";
    }

    /// <summary>
    /// Werk op de UI-thread zetten met foutafhandeling. Een fout in een DispatcherQueue-callback of -timer komt niet
    /// bij Application.UnhandledException terecht: Windows sluit de app dan meteen, zonder logboek.
    /// </summary>
    void OnUi(string where, Action work) => DispatcherQueue.TryEnqueue(() =>
    {
        try { work(); }
        catch (Exception e) { Log.Crash(where, e); ShowError(); }
    });

    string _lastTickError = "";
    DateTime _lastTickErrorAt;

    /// <summary>Fout in de timer van 300 ms: volledig loggen, maar dezelfde fout hoogstens eens per minuut.</summary>
    void TickError(Exception e)
    {
        var key = e.GetType().FullName + e.Message;
        if (key == _lastTickError && DateTime.Now - _lastTickErrorAt < TimeSpan.FromMinutes(1)) return;
        _lastTickError = key;
        _lastTickErrorAt = DateTime.Now;
        Log.Crash("bijwerken (timer)", e);
        ShowError();
    }

    /// <summary>Na een opgevangen fout: melden in plaats van stil te sluiten.</summary>
    public void ShowError()
    {
        try { SetStatus("⚠ Er liep iets mis (details in het logboek, Help › Waar staat wat). Notulist werkt verder."); }
        catch { /* niet nog eens falen */ }
    }
}
