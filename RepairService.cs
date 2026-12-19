using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WindowsCleaner
{
    /// <summary>Ergebnis eines Reparatur-Werkzeugs.</summary>
    public sealed record RepairToolResult(bool Success, bool Cancelled, int ExitCode, string Output);

    /// <summary>
    /// Führt DISM, SFC und CHKDSK mit Adminrechten aus. Da sich die Ausgabe
    /// eines per UAC erhöhten Prozesses nicht umleiten lässt, schreibt
    /// eine versteckte cmd.exe sie in eine temporäre Datei, die danach gelesen wird.
    /// </summary>
    public static class RepairService
    {
        public static Task<RepairToolResult> RunDismAsync(bool repair, CancellationToken token, IProgress<double>? progress = null) =>
            RunElevatedAsync("DISM.exe", $"/Online /Cleanup-Image {(repair ? "/RestoreHealth" : "/CheckHealth")}", token, progress: progress);

        public static Task<RepairToolResult> RunSfcAsync(bool repair, CancellationToken token, IProgress<double>? progress = null) =>
            RunElevatedAsync("sfc.exe", repair ? "/SCANNOW" : "/VERIFYONLY", token, progress: progress);

        /// <summary>Scan: Online-Prüfung von C: ohne Neustart (nur lesend).</summary>
        public static Task<RepairToolResult> RunChkdskScanAsync(CancellationToken token, IProgress<double>? progress = null) =>
            RunElevatedAsync("chkdsk.exe", "C: /scan", token, progress: progress);

        /// <summary>
        /// Reparatur: plant CHKDSK /F /R für C: beim nächsten Neustart. Die Rückfrage
        /// von CHKDSK wird automatisch in der Sprache des Systems beantwortet,
        /// anschließend wird geprüft, ob die Prüfung wirklich eingeplant ist.
        /// </summary>
        public static async Task<RepairToolResult> ScheduleChkdskAsync(CancellationToken token)
        {
            string answer = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName switch
            {
                "de" => "J",
                "fr" => "O",
                "es" or "it" => "S",
                "nl" => "J",
                _ => "Y"
            };

            var result = await RunElevatedAsync("chkdsk.exe", "C: /F /R", token, stdinAnswer: answer);
            if (result.Cancelled)
                return result;

            bool scheduled = IsChkdskScheduled();
            string text = scheduled
                ? "CHKDSK wurde für den nächsten Neustart geplant.\n\nBeim nächsten Start wird das Laufwerk C: auf Dateisystemfehler und defekte Sektoren geprüft. Das kann einige Zeit dauern."
                : "CHKDSK konnte nicht eingeplant werden.";

            if (!string.IsNullOrWhiteSpace(result.Output))
                text += "\n\n" + result.Output;

            return new RepairToolResult(scheduled, false, result.ExitCode, text);
        }

        /// <summary>Prüft, ob in BootExecute eine CHKDSK-Prüfung für C: eingetragen ist.</summary>
        private static bool IsChkdskScheduled()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
                if (key?.GetValue("BootExecute") is string[] entries)
                    return entries.Any(e => e.Contains("autochk", StringComparison.OrdinalIgnoreCase) &&
                                            e.Contains("C:", StringComparison.OrdinalIgnoreCase));
            }
            catch { }
            return false;
        }

        private static async Task<RepairToolResult> RunElevatedAsync(string exe, string args, CancellationToken token, string? stdinAnswer = null, IProgress<double>? progress = null)
        {
            string outFile = Path.Combine(Path.GetTempPath(), $"WindowsCleaner_{Guid.NewGuid():N}.log");
            string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string exePath = Path.Combine(system32, exe);

            // Beispiel: /d /c ""C:\Windows\System32\sfc.exe" /SCANNOW > "C:\...\x.log" 2>&1"
            string inner = $"\"{exePath}\" {args} > \"{outFile}\" 2>&1";
            if (stdinAnswer != null)
                inner = $"echo {stdinAnswer}| {inner}";

            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(system32, "cmd.exe"),
                Arguments = $"/d /c \"{inner}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            Process? proc;
            try
            {
                proc = Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new RepairToolResult(false, true, -1, "Abgebrochen – keine Adminrechte erteilt.");
            }

            if (proc == null)
                return new RepairToolResult(false, false, -1, "Prozess konnte nicht gestartet werden.");

            using (proc)
            {
                try
                {
                    // Während das Werkzeug läuft, die Ausgabedatei mitlesen und den
                    // echten Fortschritt (DISM/SFC/CHKDSK schreiben Prozentwerte) melden.
                    Task exited = proc.WaitForExitAsync(token);
                    double best = 0;
                    while (!exited.IsCompleted)
                    {
                        await Task.WhenAny(exited, Task.Delay(300));
                        if (progress == null) continue;
                        double? pct = ReadProgress(outFile);
                        if (pct.HasValue && pct.Value > best)
                        {
                            best = pct.Value;
                            progress.Report(best);
                        }
                    }
                    await exited;
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    TryDelete(outFile);
                    return new RepairToolResult(false, true, -1, "Abgebrochen.");
                }

                string output = ReadToolOutput(outFile);
                TryDelete(outFile);
                return new RepairToolResult(proc.ExitCode == 0, false, proc.ExitCode, output);
            }
        }

        /// <summary>
        /// SFC schreibt UTF-16, DISM/CHKDSK in der OEM-Codepage. Die Kodierung
        /// wird anhand der Null-Bytes erkannt.
        /// </summary>
        private static string ReadToolOutput(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return string.Empty;

                byte[] data = File.ReadAllBytes(path);
                if (data.Length == 0)
                    return string.Empty;

                // Kodierung je Werkzeug verschieden (SFC: UTF-16, CHKDSK: 1252, sonst 850/UTF-8).
                string text = CleanerService.DecodeConsoleBytes(data);

                // Fortschrittsbalken von DISM/SFC (\r-Überschreibungen) entfernen.
                var lines = text.Replace("\0", string.Empty)
                    .Split('\n')
                    .Select(l => l.Contains('\r') ? l.Split('\r', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty : l)
                    .Select(l => l.TrimEnd())
                    .Where(l => l.Length > 0);
                return string.Join("\n", lines);
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Liest den aktuellen Fortschritt aus der laufend geschriebenen Ausgabe.
        /// DISM: "[====  45.3%  ]", SFC: "Überprüfung 45 % abgeschlossen",
        /// CHKDSK /scan: "Phase: 80 %, Gesamt: 23 %" (es zählt der Gesamtwert).
        /// </summary>
        private static double? ReadProgress(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                byte[] data;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    // Nur das Ende lesen – dort steht der neueste Stand.
                    long start = Math.Max(0, fs.Length - 4096);
                    start -= start % 2; // UTF-16 nicht mitten im Zeichen anschneiden
                    fs.Seek(start, SeekOrigin.Begin);
                    data = new byte[fs.Length - start];
                    int read = 0;
                    while (read < data.Length)
                    {
                        int n = fs.Read(data, read, data.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < data.Length) Array.Resize(ref data, read);
                }
                if (data.Length == 0)
                    return null;

                string text = CleanerService.DecodeConsoleBytes(data).Replace("\0", string.Empty);

                // CHKDSK: Gesamtfortschritt bevorzugen.
                var total = System.Text.RegularExpressions.Regex.Matches(text, @"(?:Total|Gesamt)\w*\s*:?\s*(\d{1,3}(?:[.,]\d+)?)\s*%", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var matches = total.Count > 0
                    ? total
                    : System.Text.RegularExpressions.Regex.Matches(text, @"(\d{1,3}(?:[.,]\d+)?)\s*%");
                if (matches.Count == 0)
                    return null;

                string value = matches[^1].Groups[1].Value.Replace(',', '.');
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct) && pct >= 0 && pct <= 100)
                    return pct;
            }
            catch { }
            return null;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
