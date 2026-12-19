using System.Windows;

namespace AFWork;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

#if TESTMODES
        // Modes de diagnostic (sans interface) : --selftest <dossier> <rapport> / --logintest <rapport>
        if (e.Args.Length > 0 && e.Args[0] == "--selftest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = SelfTest.Run(e.Args.Skip(1).ToArray());
            Shutdown(code);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--logintest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var output = e.Args.Length > 1 ? e.Args[1] : "logintest.txt";
            Dispatcher.InvokeAsync(async () => Shutdown(await SelfTest.LoginProbeAsync(output)));
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--settingsshot")
        {
     ShutdownMode = ShutdownMode.OnExplicitShutdown;
     var output = e.Args.Length > 1 ? e.Args[1] : "settings.png";
     var page = e.Args.Length > 2 ? e.Args[2] : "general";
     Dispatcher.InvokeAsync(async () => Shutdown(await SelfTest.SettingsShotAsync(output, page)));
     return;
 }
        if (e.Args.Length > 0 && e.Args[0] == "--mainshot")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var output = e.Args.Length > 1 ? e.Args[1] : "mainshot.png";
            bool dark = e.Args.Length > 2 && e.Args[2] == "dark";
            Dispatcher.InvokeAsync(async () => Shutdown(await SelfTest.MainShotAsync(output, dark)));
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--uishot")
        {
            // capture de l'interface (paramètres, thème sombre) sans connexion ni données réelles
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var output = e.Args.Length > 1 ? e.Args[1] : "uishot.png";
            Dispatcher.InvokeAsync(async () => Shutdown(await SelfTest.UiShotAsync(output)));
            return;
        }

#endif
        DispatcherUnhandledException += (s, a) =>
        {
            MessageBox.Show(a.Exception.Message, "AF-WORK — erreur inattendue", MessageBoxButton.OK, MessageBoxImage.Warning);
            a.Handled = true;
        };
        new MainWindow().Show();
    }
}
