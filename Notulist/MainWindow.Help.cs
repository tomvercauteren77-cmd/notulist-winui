using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Notulist;

/// <summary>Handleiding (Assets\Help.md) in een eigen venster; F1 of de ?-knop.</summary>
public sealed partial class MainWindow
{
    readonly Dictionary<string, Window> _docWindows = new();

    static string AssetPath(string file) => Path.Combine(AppContext.BaseDirectory, "Assets", file);

    void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();

    void ShowHelp() => ShowDoc("Help.md", "handleiding");

    /// <summary>Gids voor wie begint: bij de eerste start en via de handleiding (knop Eerste stappen).</summary>
    void ShowGuide() => ShowDoc("Starten.md", "eerste stappen");

    /// <summary>
    /// Eerste start (nog geen vergaderingen en de gids nog nooit getoond): de gids openen. Wie al vergaderingen heeft,
    /// krijgt hem na een update niet ongevraagd; hij staat dan in de handleiding. Niet in testmodus.
    /// </summary>
    void GuideOnFirstStart()
    {
        if (Config.Bool("guide_shown") || Gemini.Fake) return;
        bool fresh;
        try { fresh = Archive.Meetings().Count == 0; } catch { fresh = true; }
        Config.Set("guide_shown", true);
        if (!fresh) return;
        Log.Write("eerste start: gids getoond");
        ShowGuide();
    }

    void ShowDoc(string file, string what)
    {
        if (_docWindows.TryGetValue(file, out var open))
        {
            open.Activate();
            return;
        }
        string md;
        try { md = File.ReadAllText(AssetPath(file)); }
        catch (Exception ex)
        {
            _ = Info("Notulist", $"De {what} ontbreekt: " + ex.Message);
            return;
        }
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        var box = new RichTextBlock { IsTextSelectionEnabled = true, FontSize = 15, LineHeight = 22, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        Render.Markdown(box, md);
        var word = new Button { Content = "Openen in Word" };
        word.Click += (_, _) =>
        {
            try
            {
                var path = Path.Combine(Path.GetTempPath(), $"Notulist {what} {version}.docx");
                DocxIO.MarkdownToDocx(md, path, "Notulist: " + what);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write(what + " naar Word: " + ex.Message); }
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(24, 12, 24, 0) };
        bar.Children.Add(word);
        var other = new Button
        {
            Content = file == "Help.md" ? "Eerste stappen" : "Volledige handleiding",
        };
        other.Click += (_, _) => { if (file == "Help.md") ShowGuide(); else ShowHelp(); };
        bar.Children.Add(other);
        bar.Children.Add(new TextBlock
        {
            Text = $"Notulist {version}", VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var scroll = new ScrollViewer { Content = box, Padding = new Thickness(24, 8, 24, 24) };
        Grid.SetRow(scroll, 1);
        root.Children.Add(bar);
        root.Children.Add(scroll);
        var w = new Window { Title = "Notulist: " + what, Content = root, SystemBackdrop = new MicaBackdrop() };
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "notulist.ico");
        if (File.Exists(icon)) w.AppWindow.SetIcon(icon);
        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        w.AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min(area.Width, (int)(940 * scale)), Math.Min(area.Height - 40, (int)(1000 * scale))));
        w.Closed += (_, _) => _docWindows.Remove(file);
        _docWindows[file] = w;
        w.Activate();
    }
}
