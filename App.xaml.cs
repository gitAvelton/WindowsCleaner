using Microsoft.UI.Xaml;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace WindowsCleaner
{
    public partial class App : Application
    {
        private Window? m_window;

        private static bool _startupFinished;

        public App()
        {
            // Während des Starts jede Ausnahme mitschreiben – so lässt sich auch ein
            // Absturz finden, der vor der normalen Fehlerbehandlung passiert.
            LogStartup("App startet");
            AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
            {
                if (!_startupFinished)
                    LogStartup($"Ausnahme: {e.Exception.GetType().FullName}: {e.Exception.Message}\n{e.Exception.StackTrace}");
            };

            Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
            this.InitializeComponent();
            LogStartup("App.InitializeComponent ok");

            // Unerwartete Fehler protokollieren statt die App kommentarlos zu beenden.
            this.UnhandledException += (s, e) =>
            {
                LogError("Unbehandelter UI-Fehler", e.Exception);
                e.Handled = true;
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                LogError("Unbeobachteter Task-Fehler", e.Exception);
                e.SetObserved();
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                    LogError("Schwerer Fehler", ex);
            };
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            // Bei nicht paketierten Apps enthält args.Arguments nicht zuverlässig alle Parameter.
            string[] cmdArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();

            // Aus der Setup-Datei gestartet: nur das Fenster für Installation, Update oder Deinstallation zeigen.
            if (SetupEngine.Parse(cmdArgs) is { } setupRequest)
            {
                m_window = new SetupWindow(setupRequest);
                m_window.Activate();
                return;
            }

            // Geplante Bereinigung: ohne Fenster arbeiten und danach beenden.
            if (AutoCleanRunner.IsAutoCleanRequest(cmdArgs))
            {
                int code = await Task.Run(() => AutoCleanRunner.Run(cmdArgs));
                Environment.Exit(code);
                return;
            }

            // Erhöhter Hilfsaufruf: Anpassung in HKLM schreiben (z. B. Verknüpfungspfeil).
            if (cmdArgs.Any(a => a.Equals(TweakService.ElevatedArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(TweakService.RunElevated(cmdArgs));
                return;
            }

            // Erhöhter Helfer: führt Anpassungen aus, solange die App läuft (nur eine Adminabfrage).
            if (cmdArgs.Any(a => a.Equals(TweakAdminSession.HelperArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(await Task.Run(() => TweakAdminSession.RunHelper(cmdArgs)));
                return;
            }

            // Erhöhter Hilfsaufruf: DNS-Cache prüfen und leeren.
            if (cmdArgs.Any(a => a.Equals(CleanerService.FlushDnsArgument, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.Exit(await Task.Run(CleanerService.RunElevatedDnsFlush));
                return;
            }

            // Erhöhter Hilfsaufruf: Windows-Update-Reste bereinigen.
            if (cmdArgs.Any(a => a.Equals(UpdateCleanupService.ElevatedArgument, StringComparison.OrdinalIgnoreCase)))
            {
                int code = await Task.Run(() => UpdateCleanupService.RunElevatedAndWriteResult(cmdArgs));
                Environment.Exit(code);
                return;
            }

            // Erhöhter Hilfsaufruf aus der Planung: Task mit Adminrechten anlegen.
            if (cmdArgs.Any(a => a.Equals(ScheduleManager.RegisterScheduleArgument, StringComparison.OrdinalIgnoreCase)))
            {
                int code = await Task.Run(() =>
                {
                    try
                    {
                        var result = ScheduleManager.RegisterTask(ScheduleStore.Load());
                        return result.IsError ? 1 : 0;
                    }
                    catch (Exception ex)
                    {
                        LogError("Planung (erhöht)", ex);
                        return 1;
                    }
                });
                Environment.Exit(code);
                return;
            }

            // Erhöhter Hilfsaufruf aus der Planung: mit Adminrechten angelegten Task entfernen.
            if (cmdArgs.Any(a => a.Equals(ScheduleManager.RemoveScheduleArgument, StringComparison.OrdinalIgnoreCase)))
            {
                int code = await Task.Run(() =>
                {
                    try
                    {
                        var result = ScheduleManager.RemoveTask();
                        return result.IsError ? 1 : 0;
                    }
                    catch (Exception ex)
                    {
                        LogError("Planung entfernen (erhöht)", ex);
                        return 1;
                    }
                });
                Environment.Exit(code);
                return;
            }

            try
            {
                LogStartup("MainWindow wird erstellt");
                m_window = new MainWindow();
                LogStartup("MainWindow erstellt, Activate");
                m_window.Activate();
                LogStartup("Fenster aktiviert");
            }
            catch (Exception ex)
            {
                LogError("Start des Hauptfensters", ex);
                LogStartup($"FEHLER beim Start: {ex}");
                throw;
            }
            finally
            {
                // Kurz nach dem Start die Startprotokollierung beenden.
                _ = Task.Delay(5000).ContinueWith(_ => _startupFinished = true);
            }
        }

        /// <summary>Startprotokoll: %LocalAppData%\WindowsCleaner\startup.log (wird bei jedem Start neu geschrieben).</summary>
        private static bool _startupLogReset;
        private static readonly object _startupLogLock = new();

        public static void LogStartup(string message)
        {
            try
            {
                lock (_startupLogLock)
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsCleaner");
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, "startup.log");
                    string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}";
                    if (!_startupLogReset)
                    {
                        File.WriteAllText(path, line);
                        _startupLogReset = true;
                    }
                    else
                    {
                        File.AppendAllText(path, line);
                    }
                }
            }
            catch
            {
                // Protokoll darf nie selbst stören.
            }
        }

        /// <summary>Schreibt Fehler nach %LocalAppData%\WindowsCleaner\error.log (max. ~1 MB).</summary>
        public static void LogError(string context, Exception ex)
        {
            try
            {
                string dir = HistoryStore.HistoryDirectory;
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "error.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                    File.Delete(path);
                File.AppendAllText(path, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {context}: {ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch
            {
                // Protokollieren darf niemals selbst einen Fehler auslösen.
            }
        }
    }
}
