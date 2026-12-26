using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WindowsCleaner
{
    public enum SetupMode { Install, Update, Uninstall }

    /// <param name="Program">Pfad der Setup-Datei bzw. des Deinstallationsprogramms von Inno Setup.</param>
    /// <param name="ReadyFile">Wird angelegt, sobald das Fenster zu sehen ist; fehlt sie, zeigt Inno zur Sicherheit seine eigene Oberfläche.</param>
    public sealed record SetupRequest(SetupMode Mode, string Program, string? ReadyFile, IntPtr Splash);

    public sealed record SetupOptions(string Language, bool StartMenu, bool Desktop);

    /// <summary>Startet Inno Setup unsichtbar und liest dessen Fortschritt.</summary>
    public static class SetupEngine
    {
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Windows Cleaner_is1";
        private const string RuntimeVariable = "MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY";

        public static string LogPath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsCleaner", "setup.log");

        public static string StartMenuShortcut => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Windows Cleaner.lnk");

        public static string DesktopShortcut => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Windows Cleaner.lnk");

        /// <summary>--setup=, --setup-update= oder --setup-uninstall= mit dem Pfad des Inno-Programms.</summary>
        public static SetupRequest? Parse(string[] args)
        {
            string? Value(string name) => args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))?.Substring(name.Length + 1);

            string? ready = Value("--ready");
            IntPtr splash = long.TryParse(Value("--splash"), out long handle) ? (IntPtr)handle : IntPtr.Zero;
            if (Value("--setup") is { } install) return new SetupRequest(SetupMode.Install, install, ready, splash);
            if (Value("--setup-update") is { } update) return new SetupRequest(SetupMode.Update, update, ready, splash);
            if (Value("--setup-uninstall") is { } uninstall) return new SetupRequest(SetupMode.Uninstall, uninstall, ready, splash);
            return null;
        }

        private static string? InstalledValue(string name)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
                return key?.GetValue(name) as string;
            }
            catch
            {
                return null;
            }
        }

        private static string? InstallDirectory => InstalledValue("InstallLocation")?.TrimEnd('\\');

        public static Version? InstalledVersion() =>
            Version.TryParse(InstalledValue("DisplayVersion"), out var v)
                ? new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision))
                : null;

        public static string Display(Version v) =>
            v.Revision > 0 ? v.ToString() : v.Build > 0 ? v.ToString(3) : v.ToString(2);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

        /// <summary>Meldet Inno, dass das Fenster da ist, und blendet dessen Startbildschirm aus.</summary>
        public static void SignalReady(SetupRequest request)
        {
            try
            {
                if (request.Splash != IntPtr.Zero) ShowWindowAsync(request.Splash, 0);
                if (request.ReadyFile != null) File.WriteAllText(request.ReadyFile, "1");
            }
            catch (Exception ex)
            {
                App.LogError("Setup-Fenster melden", ex);
            }
        }

        public static async Task<bool> InstallAsync(SetupRequest request, SetupOptions? options, IProgress<double> progress)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            await Task.Run(CloseRunningApp);

            string progressFile = Path.Combine(Path.GetTempPath(), $"WindowsCleaner-Setup-{Guid.NewGuid():N}.txt");
            var start = SilentStart(request.Program);
            start.ArgumentList.Add("/CLOSEAPPLICATIONS");
            start.ArgumentList.Add("/FORCECLOSEAPPLICATIONS");
            start.ArgumentList.Add("/NORESTARTAPPLICATIONS");
            start.ArgumentList.Add("/PROGRESS=" + progressFile);
            if (options != null)
            {
                string tasks = string.Join(",", new[] { options.StartMenu ? "startmenuicon" : "", options.Desktop ? "desktopicon" : "" }.Where(t => t != ""));
                start.ArgumentList.Add("/LANG=" + (options.Language == "de" ? "german" : "english"));
                start.ArgumentList.Add("/TASKS=" + tasks);
                start.ArgumentList.Add("/SAVELANG=1");
            }

            try
            {
                using var process = Process.Start(start)!;
                var exit = process.WaitForExitAsync();
                while (await Task.WhenAny(exit, Task.Delay(100)) != exit)
                    progress.Report(ReadPercent(progressFile));
                if (process.ExitCode != 0) return false;
            }
            finally
            {
                TryDelete(progressFile);
            }

            // Abgewählte Verknüpfungen einer früheren Installation entfernt Inno nicht von selbst.
            if (options is { StartMenu: false }) TryDelete(StartMenuShortcut);
            if (options is { Desktop: false }) TryDelete(DesktopShortcut);
            return true;
        }

        public static async Task<bool> UninstallAsync(SetupRequest request)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            await Task.Run(CloseRunningApp);
            using var process = Process.Start(SilentStart(request.Program))!;
            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }

        private static ProcessStartInfo SilentStart(string program)
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
            start.Environment.Remove(RuntimeVariable);
            foreach (string argument in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UI=1", "/LOG=" + LogPath })
                start.ArgumentList.Add(argument);
            return start;
        }

        private static double ReadPercent(string file)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return int.TryParse(reader.ReadToEnd().Trim(), out int percent) ? percent : 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>Schließt eine geöffnete installierte App (nicht dieses Setup-Fenster), damit keine Datei gesperrt ist.</summary>
        private static void CloseRunningApp()
        {
            string? directory = InstallDirectory;
            if (string.IsNullOrEmpty(directory)) return;
            foreach (var process in Process.GetProcessesByName("WindowsCleaner"))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == Environment.ProcessId ||
                            process.MainModule?.FileName.StartsWith(directory + "\\", StringComparison.OrdinalIgnoreCase) != true)
                            continue;
                        if (!process.CloseMainWindow() || !process.WaitForExit(3000))
                        {
                            process.Kill();
                            process.WaitForExit(3000);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"App schließen: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>Startet die installierte App und wartet, bis ihr Fenster zu sehen ist (höchstens 30 s).</summary>
        public static async Task LaunchInstalledAppAsync()
        {
            try
            {
                if (InstallDirectory is not { Length: > 0 } directory) return;
                // Diese Variable zeigt auf den entpackten Setup-Ordner und darf nicht vererbt werden.
                Environment.SetEnvironmentVariable(RuntimeVariable, null);
                using var app = Process.Start(new ProcessStartInfo(Path.Combine(directory, "WindowsCleaner.exe")) { UseShellExecute = true, WorkingDirectory = directory });
                for (int i = 0; i < 300 && app is { HasExited: false }; i++)
                {
                    app.Refresh();
                    if (app.MainWindowHandle != IntPtr.Zero) break;
                    await Task.Delay(100);
                }
            }
            catch (Exception ex)
            {
                App.LogError("App nach der Installation starten", ex);
            }
        }

        /// <summary>Beendet das Setup-Fenster. Bei der Deinstallation räumt es seine eigene Kopie im Temp-Ordner weg.</summary>
        public static void Finish(SetupRequest request, int exitCode)
        {
            try
            {
                string own = AppContext.BaseDirectory.TrimEnd('\\');
                if (request.Mode == SetupMode.Uninstall &&
                    Path.GetFileName(own).StartsWith("WindowsCleaner-Uninstall-", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c ping -n 3 127.0.0.1 >nul & rd /s /q \"{own}\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = Environment.SystemDirectory
                    });
                }
            }
            catch (Exception ex)
            {
                App.LogError("Setup aufräumen", ex);
            }
            Environment.Exit(exitCode);
        }

        private static void TryDelete(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
            }
        }
    }
}