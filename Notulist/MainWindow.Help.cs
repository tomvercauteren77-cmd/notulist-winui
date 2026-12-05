using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Notulist;

/// <summary>Handleiding (Assets\Help.md) in een eigen venster; F1 of de ?-knop.</summary>
public sealed partial class MainWindow
{
    Window? _help;

    static string HelpPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Help.md");

    void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();

    void ShowHelp()
    {
        if (_help != null)
        {
            _help.Activate();
            return;
        }
        string md;
        try { md = File.ReadAllText(HelpPath); }
        catch (Exception ex)
        {
            _ = Info("Notulist", "De handleiding ontbreekt: " + ex.Message);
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
                var path = Path.Combine(Path.GetTempPath(), $"Notulist handleiding {version}.docx");
                DocxIO.MarkdownToDocx(md, path, "Notulist: handleiding");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Write("handleiding naar Word: " + ex.Message); }
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(24, 12, 24, 0) };
        bar.Children.Add(word);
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
        var w = new Window { Title = "Notulist: handleiding", Content = root, SystemBackdrop = new MicaBackdrop() };
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "notulist.ico");
        if (File.Exists(icon)) w.AppWindow.SetIcon(icon);
        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        w.AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min(area.Width, (int)(940 * scale)), Math.Min(area.Height - 40, (int)(1000 * scale))));
        w.Closed += (_, _) => _help = null;
        _help = w;
        w.Activate();
    }
}
