using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace WindowsCleaner
{
    /// <summary>Zeitpunkt rund um die Adminabfrage: Windows fragt gerade / wurde bestätigt.</summary>
    public enum ElevationStep { Asking, Confirmed }

    public enum DnsFlushResult { Flushed, Empty, Cancelled, Failed }

    /// <summary>
    /// DNS-Cache leeren und vorher nachsehen, ob überhaupt etwas darin steht. Neuere Windows-Versionen
    /// verlangen schon zum Nachsehen Adminrechte; dann prüft und leert ein erhöhter Hilfsaufruf in einem Schritt.
    /// </summary>
    public static partial class CleanerService
    {
        public const string FlushDnsArgument = "--flush-dns";
        private const int DnsWasEmptyExitCode = 3;

        public static DnsFlushResult FlushDnsWithCheck(Action<ElevationStep>? onElevation = null)
        {
            if (CachedDnsEntries() == 0)
                return DnsFlushResult.Empty;
            if (TryFlushDnsDirect().ExitCode == 0)
                return DnsFlushResult.Flushed;
            if (IsElevated() || Environment.ProcessPath is not string exe)
                return DnsFlushResult.Failed;

            try
            {
                onElevation?.Invoke(ElevationStep.Asking);
                using var proc = Process.Start(new ProcessStartInfo(exe, FlushDnsArgument)
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (proc == null)
                    return DnsFlushResult.Failed;
                onElevation?.Invoke(ElevationStep.Confirmed);
                if (!proc.WaitForExit(60_000))
                {
                    App.LogError("DNS leeren (erhöht)", new TimeoutException("Keine Antwort innerhalb von 60 s."));
                    return DnsFlushResult.Failed;
                }
                return proc.ExitCode switch
                {
                    0 => DnsFlushResult.Flushed,
                    DnsWasEmptyExitCode => DnsFlushResult.Empty,
                    _ => DnsFlushResult.Failed
                };
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return DnsFlushResult.Cancelled;   // "Nein" in der Adminabfrage
            }
            catch (Exception ex)
            {
                App.LogError("DNS leeren (erhöht)", ex);
                return DnsFlushResult.Failed;
            }
        }

        /// <summary>Erhöhter Hilfsaufruf: Rückgabe ist der Exitcode.</summary>
        public static int RunElevatedDnsFlush()
        {
            if (CachedDnsEntries() == 0) return DnsWasEmptyExitCode;
            return TryFlushDnsDirect().ExitCode;
        }

        /// <summary>
        /// Zwischengespeicherte Namen; null, wenn Windows die Auskunft verweigert. Einträge aus der hosts-Datei
        /// zählen nicht mit: Windows lädt sie nach jedem Leeren sofort wieder.
        /// </summary>
        private static int? CachedDnsEntries()
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo("ipconfig.exe", "/displaydns")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = ConsoleOemEncoding
                });
                if (proc == null) return null;
                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(30_000);
                if (proc.ExitCode != 0) return null;

                // Jeder Eintrag: Name, darunter eine Linie aus Strichen (unabhängig von der Windows-Sprache).
                var lines = output.Split('\n').Select(l => l.Trim()).ToList();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Count; i++)
                    if (lines[i].Length >= 10 && lines[i].All(c => c == '-'))
                        names.Add(lines[i - 1]);
                names.ExceptWith(HostsFileNames());
                return names.Count(n => !n.EndsWith(".arpa", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return null;
            }
        }

        private static IEnumerable<string> HostsFileNames()
        {
            string path = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");
            if (!File.Exists(path)) return Array.Empty<string>();
            return File.ReadAllLines(path)
                .Select(l => l.Split('#')[0].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                .SelectMany(parts => parts.Skip(1))
                .ToList();
        }
    }
}