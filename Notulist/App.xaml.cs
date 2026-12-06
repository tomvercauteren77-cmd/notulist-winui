using Microsoft.UI.Xaml;

namespace Notulist;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        Log.Start(typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?");

        // Fout in de interface: volledig loggen en doorgaan in plaats van te sluiten (een opname mag niet verloren gaan).
        UnhandledException += (_, e) =>
        {
            Log.Crash("interface", e.Exception, e.Message);
            e.Handled = true;
            // Een layoutlus herstelt zich bij de volgende doorgang (zie MainWindow.RemoveActionRowLater): wel loggen, niet melden.
            if (e.Exception is not Microsoft.UI.Xaml.LayoutCycleException) _window?.ShowError();
        };
        // Fout buiten de interface (achtergrondthread): kan niet meer tegengehouden worden, wel gelogd.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Crash(e.IsTerminating ? "achtergrond, Notulist sluit" : "achtergrond", e.ExceptionObject as Exception, e.ExceptionObject?.ToString());
        // Vergeten taak die faalde.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Crash("taak", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
