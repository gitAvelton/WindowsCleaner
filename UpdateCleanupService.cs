using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace WindowsCleaner
{
    /// <summary>
    /// Windows-Update-Reste – nur die sichere Variante:
    /// <list type="bullet">
    /// <item>Heruntergeladene Update-Dateien (C:\Windows\SoftwareDistribution\Download).
    /// Sie werden nach der Installation nicht mehr gebraucht; fehlt doch eine,
    /// lädt Windows sie neu.</item>
    /// <item>Cache der Lieferoptimierung (wie in Windows unter Speicher →
    /// Temporäre Dateien).</item>
    /// </list>
    /// WinSxS und Windows.old werden bewusst NICHT angefasst.
    ///
    /// Braucht Adminrechte: Läuft die App nicht erhöht, startet sie sich selbst mit
    /// <see cref="ElevatedArgument"/> per UAC und liest das Ergebnis aus einer Datei.
    /// </summary>
    public static class UpdateCleanupService
    {
        public const string ElevatedArgument = "--clean-update-leftovers";

        public enum Outcome { Done, UpdatePending, Cancelled, Failed }

        public sealed record Result(Outcome Outcome, long BytesFreed, int FilesDeleted, int FailedCount);

        internal static string DownloadFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download");

        internal static string DeliveryOptimizationCache =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");

        /// <summary>
        /// true, wenn gerade ein Update installiert wird oder eines auf den Neustart
        /// wartet – dann wird nichts gelöscht.
        /// </summary>
        public static bool IsUpdatePending()
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using (var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                    if (key != null) return true;
                using (var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
                    if (key != null) return true;
            }
            catch
            {
                // Nicht lesbar → lieber vorsichtig sein.
                return true;
            }

            // TiWorker = Windows Modules Installer arbeitet gerade (Update wird installiert).
            try
            {
                if (Process.GetProcessesByName("TiWorker").Length > 0)
                    return true;
            }
            catch
            {
            }
            return false;
        }

        /// <summary>
        /// Gibt es etwas zu entfernen? Geht ohne Adminrechte. Lässt sich ein Teil nicht prüfen, lautet die
        /// Antwort vorsichtshalber "ja" – die Bereinigung selbst stellt es dann fest.
        /// </summary>
        public static bool HasLeftovers()
        {
            try
            {
                if (Directory.Exists(DownloadFolder) &&
                    Directory.EnumerateFiles(DownloadFolder, "*", SearchOption.AllDirectories).Any())
                    return true;
                // Der Ordner der Lieferoptimierung ist gesperrt; Windows nennt die Anzahl der Dateien aber jedem Nutzer.
                string output = RunHidden("powershell.exe",
                    "-NoProfile -NonInteractive -Command \"(Get-DeliveryOptimizationPerfSnap -ErrorAction Stop -WarningAction SilentlyContinue).Files\"");
                return !int.TryParse(output.Trim(), out int files) || files > 0;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>Wie viel etwa frei wird; geht ohne Adminrechte. 0, solange ein Update läuft oder auf den Neustart wartet.</summary>
        public static long MeasureLeftovers()
        {
            if (IsUpdatePending()) return 0;
            long bytes = FolderSize(DownloadFolder);
            // Der Ordner der Lieferoptimierung ist gesperrt, seine Größe nennt Windows aber jedem Nutzer.
            string output = RunHidden("powershell.exe",
                "-NoProfile -NonInteractive -Command \"(Get-DeliveryOptimizationPerfSnap -ErrorAction Stop -WarningAction SilentlyContinue).CacheSizeBytes\"");
            return bytes + (long.TryParse(output.Trim(), out long cache) ? cache : 0);
        }

        /// <summary>Aufruf aus der App (UI-Thread nicht blockieren: in Task.Run aufrufen).</summary>
        public static Result Clean(Action<ElevationStep>? onElevation = null)
        {
            if (IsUpdatePending())
                return new Result(Outcome.UpdatePending, 0, 0, 0);

            if (CleanerService.IsElevated())
                return CleanElevated();

            string resultFile = Path.Combine(Path.GetTempPath(), $"WindowsCleaner-UpdateClean-{Guid.NewGuid():N}.json");
            try
            {
                string? exe = Environment.ProcessPath;
                if (exe == null)
                    return new Result(Outcome.Failed, 0, 0, 0);

                var psi = new ProcessStartInfo(exe, $"{ElevatedArgument} \"{resultFile}\"")
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                onElevation?.Invoke(ElevationStep.Asking);
                using var proc = Process.Start(psi);   // kehrt zurück, sobald die Adminabfrage beantwortet ist
                if (proc == null)
                    return new Result(Outcome.Failed, 0, 0, 0);
                onElevation?.Invoke(ElevationStep.Confirmed);
                if (!proc.WaitForExit(10 * 60_000))
                {
                    App.LogError("Update-Reste (erhöht)", new TimeoutException("Keine Antwort innerhalb von 10 Minuten."));
                    return new Result(Outcome.Failed, 0, 0, 0);
                }

                if (!File.Exists(resultFile))
                    return new Result(Outcome.Failed, 0, 0, 0);
                var stored = JsonSerializer.Deserialize<Result>(File.ReadAllText(resultFile));
                return stored ?? new Result(Outcome.Failed, 0, 0, 0);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new Result(Outcome.Cancelled, 0, 0, 0);
            }
            catch (Exception ex)
            {
                App.LogError("Update-Reste", ex);
                return new Result(Outcome.Failed, 0, 0, 0);
            }
            finally
            {
                try { File.Delete(resultFile); } catch { }
            }
        }

        /// <summary>Erhöhter Hilfsaufruf: bereinigen und Ergebnis in die Datei schreiben.</summary>
        public static int RunElevatedAndWriteResult(string[] args)
        {
            int index = Array.FindIndex(args, a => a.Equals(ElevatedArgument, StringComparison.OrdinalIgnoreCase));
            string? resultFile = index >= 0 && index + 1 < args.Length ? args[index + 1] : null;

            Result result;
            try
            {
                result = IsUpdatePending() ? new Result(Outcome.UpdatePending, 0, 0, 0) : CleanElevated();
            }
            catch (Exception ex)
            {
                App.LogError("Update-Reste (erhöht)", ex);
                result = new Result(Outcome.Failed, 0, 0, 0);
            }

            try
            {
                if (resultFile != null && Path.GetFileName(resultFile).StartsWith("WindowsCleaner-UpdateClean-", StringComparison.Ordinal))
                    File.WriteAllText(resultFile, JsonSerializer.Serialize(result));
            }
            catch (Exception ex)
            {
                App.LogError("Update-Reste (Ergebnis schreiben)", ex);
            }
            return result.Outcome == Outcome.Done ? 0 : 1;
        }

        private static Result CleanElevated()
        {
            var total = CleanResult.Zero;

            // 1. Update-Downloads: Windows Update kurz anhalten, Ordner leeren, wieder starten.
            bool wuWasRunning = IsServiceRunning("wuauserv");
            bool bitsWasRunning = IsServiceRunning("bits");
            try
            {
                RunHidden("net.exe", "stop wuauserv /y");
                RunHidden("net.exe", "stop bits /y");
                total += CleanerService.CleanDirectory(DownloadFolder);
            }
            finally
            {
                if (bitsWasRunning) RunHidden("net.exe", "start bits");
                if (wuWasRunning) RunHidden("net.exe", "start wuauserv");
            }

            // 2. Lieferoptimierung: offizielles Cmdlet von Windows. Größe vorher/nachher messen.
            long doBefore = FolderSize(DeliveryOptimizationCache);
            int doFilesBefore = FileCount(DeliveryOptimizationCache);
            RunHidden("powershell.exe", "-NoProfile -NonInteractive -Command \"Delete-DeliveryOptimizationCache -Force\"");
            // Windows löscht im Hintergrund weiter: warten, bis der Ordner leer ist oder sich nichts mehr tut.
            int doFilesAfter = FileCount(DeliveryOptimizationCache);
            for (int i = 0, unchanged = 0; i < 60 && doFilesAfter > 0 && unchanged < 10; i++)
            {
                System.Threading.Thread.Sleep(500);
                int now = FileCount(DeliveryOptimizationCache);
                unchanged = now == doFilesAfter ? unchanged + 1 : 0;
                doFilesAfter = now;
            }
            long doAfter = FolderSize(DeliveryOptimizationCache);
            total += new CleanResult(Math.Max(0, doBefore - doAfter), Math.Max(0, doFilesBefore - doFilesAfter), 0);

            return new Result(Outcome.Done, total.BytesFreed, total.FilesDeleted, total.FailedCount);
        }

        private static bool IsServiceRunning(string name)
        {
            try
            {
                string output = RunHidden("sc.exe", $"query {name}");
                return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string RunHidden(string file, string arguments)
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return "";
            string output = proc.StandardOutput.ReadToEnd();
            proc.StandardError.ReadToEnd();
            proc.WaitForExit(120_000);
            return output;
        }

        private static long FolderSize(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return 0;
                return new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Sum(f => SizeOnDisk(f));
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>Belegter Platz: Die Lieferoptimierung legt Dateien in voller Größe an und füllt sie erst nach und nach.</summary>
        private static long SizeOnDisk(FileInfo file)
        {
            try
            {
                uint low = GetCompressedFileSize(file.FullName, out uint high);
                if (low == uint.MaxValue && System.Runtime.InteropServices.Marshal.GetLastWin32Error() != 0)
                    return file.Length;
                return ((long)high << 32) | low;
            }
            catch
            {
                return 0;
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true, EntryPoint = "GetCompressedFileSizeW")]
        private static extern uint GetCompressedFileSize(string fileName, out uint fileSizeHigh);

        private static int FileCount(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return 0;
                return new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Count();
            }
            catch
            {
                return 0;
            }
        }
    }
}
