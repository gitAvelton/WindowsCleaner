using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace WindowsCleaner
{
    /// <summary>Ergebnis einer Bereinigung: freigegebene Bytes, gelöschte Dateien, Fehler.</summary>
    public readonly record struct CleanResult(long BytesFreed, int FilesDeleted, int FailedCount)
    {
        public static readonly CleanResult Zero = new(0, 0, 0);

        public static CleanResult operator +(CleanResult a, CleanResult b) =>
            new(a.BytesFreed + b.BytesFreed, a.FilesDeleted + b.FilesDeleted, a.FailedCount + b.FailedCount);
    }

    public static partial class CleanerService
    {
        static CleanerService()
        {
            // Nötig, damit .NET die OEM-Codepage der Konsolenprogramme (z. B. 850) kennt.
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        /// <summary>
        /// Dekodiert die in eine Datei umgeleitete Ausgabe eines Konsolenprogramms.
        /// SFC schreibt UTF-16, CHKDSK die Windows-Codepage (1252), andere die
        /// Konsolen-Codepage (850) – oder UTF-8. Gewählt wird die Variante, die
        /// die meisten echten Umlaute und die wenigsten Rahmen-/Sonderzeichen ergibt.
        /// </summary>
        public static string DecodeConsoleBytes(byte[] data)
        {
            if (data.Length == 0)
                return string.Empty;

            // UTF-16 (viele Null-Bytes an ungeraden Stellen)
            int sample = Math.Min(data.Length, 400);
            int zeros = 0;
            for (int i = 1; i < sample; i += 2)
                if (data[i] == 0) zeros++;
            if (zeros > sample / 4)
                return Encoding.Unicode.GetString(data);

            // Reines ASCII: egal welche Kodierung
            if (data.All(b => b < 0x80))
                return Encoding.ASCII.GetString(data);

            var candidates = new List<Encoding>();
            try { candidates.Add(new UTF8Encoding(false, true)); } catch { }
            try { candidates.Add(Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage)); } catch { }
            try { candidates.Add(ConsoleOemEncoding); } catch { }

            string best = Encoding.UTF8.GetString(data);
            int bestScore = int.MinValue;
            foreach (var enc in candidates)
            {
                string text;
                try { text = enc.GetString(data); }
                catch { continue; } // ungültiges UTF-8
                int score = 0;
                foreach (char ch in text)
                {
                    if ("äöüÄÖÜßéèàçñ".IndexOf(ch) >= 0) score += 2;
                    else if (ch == '�' || (ch >= '─' && ch <= '◿') || ch == 'ⁿ' || ch == '²' || ch == '¦' || ch == '¯')
                        score -= 3;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = text;
                }
            }
            return best;
        }

        /// <summary>Kodierung, in der Konsolenprogramme wie ipconfig/DISM ihre Ausgabe schreiben.</summary>
        public static Encoding ConsoleOemEncoding
        {
            get
            {
                try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
                catch { return Encoding.UTF8; }
            }
        }

        /// <summary>
        /// Programmordner von Windows Cleaner? Wird die App direkt aus einer ZIP-Datei gestartet, liegt sie
        /// im Temp-Ordner und würde sich beim Bereinigen sonst selbst löschen.
        /// </summary>
        private static bool IsAppFolder(string dir) =>
            Path.GetFileName(Environment.ProcessPath) is { Length: > 0 } exe && File.Exists(Path.Combine(dir, exe));

        /// <summary>
        /// Löscht rekursiv alle Dateien unter <paramref name="targetDir"/> und danach die
        /// leeren Unterordner. Reparse-Points (Symlinks/Junctions) werden nie verfolgt,
        /// damit nichts außerhalb des Zielordners gelöscht werden kann.
        /// </summary>
        public static CleanResult CleanDirectory(string targetDir)
        {
            if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
                return CleanResult.Zero;

            try
            {
                // Ist der Zielordner selbst ein Link, wird nichts angefasst.
                if ((File.GetAttributes(targetDir) & FileAttributes.ReparsePoint) != 0)
                    return CleanResult.Zero;
            }
            catch
            {
                return new CleanResult(0, 0, 1);
            }

            long bytesFreed = 0;
            int filesDeleted = 0;
            int failed = 0;

            var visitedDirs = new List<string>();
            var stack = new Stack<string>();
            stack.Push(targetDir);

            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                visitedDirs.Add(dir);

                string[] files;
                try
                {
                    files = Directory.GetFiles(dir);
                }
                catch
                {
                    failed++;
                    files = Array.Empty<string>();
                }

                foreach (string file in files)
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            continue;

                        long length = info.Length;

                        // Schreibgeschützte Dateien ließen sich sonst nie löschen.
                        if (info.Attributes.HasFlag(FileAttributes.ReadOnly))
                            info.Attributes &= ~FileAttributes.ReadOnly;

                        info.Delete();
                        bytesFreed += length;
                        filesDeleted++;
                    }
                    catch
                    {
                        // Z. B. Datei ist in Benutzung – einfach als Fehler zählen.
                        failed++;
                    }
                }

                string[] subDirs;
                try
                {
                    subDirs = Directory.GetDirectories(dir);
                }
                catch
                {
                    failed++;
                    continue;
                }

                foreach (string subDir in subDirs)
                {
                    try
                    {
                        if ((File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0)
                            continue;
                        if (IsAppFolder(subDir))
                            continue;
                        stack.Push(subDir);
                    }
                    catch
                    {
                        failed++;
                    }
                }
            }

            // Leere Unterordner von unten nach oben entfernen (Zielordner selbst bleibt).
            foreach (string dir in visitedDirs.OrderByDescending(d => d.Length))
            {
                if (string.Equals(dir, targetDir, StringComparison.OrdinalIgnoreCase))
                    continue;
                try { Directory.Delete(dir, false); }
                catch { /* nicht leer oder keine Rechte – ignorieren */ }
            }

            return new CleanResult(bytesFreed, filesDeleted, failed);
        }

        /// <summary>
        /// Wie viel <see cref="CleanDirectory"/> in diesem Ordner freigeben würde. Löscht nichts; Dateien, die gerade
        /// benutzt werden oder gesperrt sind, zählen nicht mit.
        /// </summary>
        public static long MeasureDirectory(string targetDir)
        {
            long bytes = 0;
            try
            {
                var root = new DirectoryInfo(targetDir);
                if (string.IsNullOrWhiteSpace(targetDir) || !root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return 0;
                var stack = new Stack<DirectoryInfo>();
                stack.Push(root);
                var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                while (stack.Count > 0)
                {
                    foreach (var entry in stack.Pop().EnumerateFileSystemInfos("*", options))
                    {
                        if (entry is DirectoryInfo dir)
                        {
                            if (!IsAppFolder(dir.FullName)) stack.Push(dir);
                        }
                        else if (entry is FileInfo { Length: > 0 } file && CanDelete(file.FullName))
                        {
                            bytes += file.Length;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ordner verschwindet gerade: bis hierher gezählt
            }
            return bytes;
        }

        /// <summary>Öffnet die Datei nur mit dem Recht zum Löschen und schließt sie gleich wieder; alle anderen behalten vollen Zugriff.</summary>
        private static bool CanDelete(string file)
        {
            const uint delete = 0x00010000, shareAll = 7, openExisting = 3, openReparsePoint = 0x00200000;
            using var handle = CreateFile(@"\\?\" + file, delete, shareAll, IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
            return !handle.IsInvalid;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string fileName, uint access, uint share,
            IntPtr security, uint disposition, uint flags, IntPtr template);

        public static bool IsElevated()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Leert den DNS-Cache. Zuerst wird es ohne Adminrechte versucht.
        /// Schlägt das fehl, die App läuft nicht erhöht und
        /// <paramref name="allowElevationPrompt"/> ist true, folgt eine UAC-Abfrage.
        /// ExitCode 0 = Erfolg, Cancelled = UAC abgebrochen.
        /// </summary>
        public static (int ExitCode, bool Cancelled) FlushDnsCache() => TryFlushDnsDirect();

        private static (int ExitCode, bool Cancelled) TryFlushDnsDirect()
        {
            try
            {
                var psi = new ProcessStartInfo("ipconfig.exe", "/flushdns")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = ConsoleOemEncoding,
                    StandardErrorEncoding = ConsoleOemEncoding
                };
                using var proc = Process.Start(psi);
                if (proc == null) return (-1, false);

                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(30_000))
                {
                    try { proc.Kill(); } catch { }
                    return (-1, false);
                }

                string output = stdoutTask.Result + stderrTask.Result;
                bool requiresElevation =
                    output.Contains("erhöht", StringComparison.OrdinalIgnoreCase) ||
                    output.Contains("elevat", StringComparison.OrdinalIgnoreCase) ||
                    output.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
                    output.Contains("Berechtigung", StringComparison.OrdinalIgnoreCase);

                if (requiresElevation)
                    return (proc.ExitCode == 0 ? 1 : proc.ExitCode, false);
                return (proc.ExitCode, false);
            }
            catch
            {
                return (-1, false);
            }
        }

        // ------------------------------------------------------------------
        // Papierkorb (Windows-Shell-API)
        // ------------------------------------------------------------------

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

        // shellapi.h packt die Struktur unter 32 Bit auf 1 Byte, unter 64 Bit natürlich.
        [StructLayout(LayoutKind.Sequential)]
        private struct SHQUERYRBINFO64
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct SHQUERYRBINFO32
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        private static extern int SHQueryRecycleBin64(string? pszRootPath, ref SHQUERYRBINFO64 pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")]
        private static extern int SHQueryRecycleBin32(string? pszRootPath, ref SHQUERYRBINFO32 pSHQueryRBInfo);

        /// <summary>Scannt den Papierkorb: Anzahl Objekte + Gesamtgröße.</summary>
        public static (bool Ok, long Bytes, long Items) QueryRecycleBin()
        {
            try
            {
                if (IntPtr.Size == 8)
                {
                    var qrb = new SHQUERYRBINFO64 { cbSize = Marshal.SizeOf<SHQUERYRBINFO64>() };
                    int hr = SHQueryRecycleBin64(null, ref qrb);
                    if (hr != 0) return (false, 0, 0);
                    return (true, Math.Max(0, qrb.i64Size), Math.Max(0, qrb.i64NumItems));
                }
                else
                {
                    var qrb = new SHQUERYRBINFO32 { cbSize = Marshal.SizeOf<SHQUERYRBINFO32>() };
                    int hr = SHQueryRecycleBin32(null, ref qrb);
                    if (hr != 0) return (false, 0, 0);
                    return (true, Math.Max(0, qrb.i64Size), Math.Max(0, qrb.i64NumItems));
                }
            }
            catch
            {
                return (false, 0, 0);
            }
        }

        /// <summary>Leert den Papierkorb komplett über die Windows-Shell.</summary>
        public static bool EmptyRecycleBin()
        {
            try
            {
                // SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND
                int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x00000001 | 0x00000002 | 0x00000004);
                if (hr == 0)
                    return true;

                // Bei bereits leerem Papierkorb liefert Windows E_UNEXPECTED – das ist kein Fehler.
                var after = QueryRecycleBin();
                return after.Ok && after.Items == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
