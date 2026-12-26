using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;

namespace WindowsCleaner
{
    /// <summary>
    /// Eine Adminabfrage für alle Anpassungen: Ein erhöhter Helfer (dieselbe EXE, ohne Fenster) bleibt über
    /// eine Pipe verbunden, solange die App läuft, und führt nur die bekannten Schalter aus <see cref="TweakService"/> aus.
    /// Ohne Helfer (abgelehnt) fragt Windows wie bisher beim einzelnen Schalter.
    /// </summary>
    public static class TweakAdminSession
    {
        public const string HelperArgument = "--tweak-helper";

        private static readonly object Gate = new();
        private static NamedPipeServerStream? _pipe;
        private static StreamReader? _reader;
        private static StreamWriter? _writer;

        public static bool IsConnected => _pipe?.IsConnected == true;

        /// <summary>Zeigt die Windows-Abfrage und wartet auf den Helfer. Im Hintergrund aufrufen.</summary>
        public static TweakService.ApplyOutcome Start()
        {
            lock (Gate)
            {
                if (IsConnected) return TweakService.ApplyOutcome.Done;
                Close();
                try
                {
                    string? exe = Environment.ProcessPath;
                    if (exe == null) return TweakService.ApplyOutcome.Failed;
                    string name = $"WindowsCleaner-{Guid.NewGuid():N}";
                    _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    using var proc = Process.Start(new ProcessStartInfo(exe, $"{HelperArgument} {name} {TweakService.UserSid}")
                    {
                        Verb = "runas",
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    _pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
                    _reader = new StreamReader(_pipe, leaveOpen: true);
                    _writer = new StreamWriter(_pipe, leaveOpen: true) { AutoFlush = true };
                    return TweakService.ApplyOutcome.Done;
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    Close();
                    return TweakService.ApplyOutcome.Cancelled;
                }
                catch (Exception ex)
                {
                    App.LogError("Adminrechte für Anpassungen", ex);
                    Close();
                    return TweakService.ApplyOutcome.Failed;
                }
            }
        }

        /// <summary>Schalter über den Helfer setzen; null = kein Helfer verbunden.</summary>
        public static bool? TryApply(string id, bool on)
        {
            lock (Gate)
            {
                if (!IsConnected || _writer == null || _reader == null) return null;
                try
                {
                    _writer.WriteLine($"{id} {(on ? "1" : "0")}");
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    string? answer = _reader.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
                    if (answer != null) return answer == "ok";
                }
                catch (Exception ex)
                {
                    App.LogError($"Anpassung {id} (Helfer)", ex);
                }
                Close();
                return null;
            }
        }

        private static void Close()
        {
            _reader = null;
            _writer = null;
            try { _pipe?.Dispose(); } catch { }
            _pipe = null;
        }

        /// <summary>Im erhöhten Prozess: Befehle ausführen, bis die App die Verbindung schließt.</summary>
        public static int RunHelper(string[] args)
        {
            int index = Array.FindIndex(args, a => a.Equals(HelperArgument, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 2 >= args.Length) return 1;
            string name = args[index + 1];
            if (!name.StartsWith("WindowsCleaner-", StringComparison.Ordinal) || !name.All(c => char.IsLetterOrDigit(c) || c == '-')) return 1;
            try
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                pipe.Connect(10_000);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                while (reader.ReadLine() is { } line)
                {
                    string[] parts = line.Split(' ');
                    bool ok = parts.Length == 2 && TweakService.ApplyAsAdmin(parts[0], parts[1] == "1", args[index + 2]);
                    writer.WriteLine(ok ? "ok" : "fail");
                }
                return 0;
            }
            catch (IOException)
            {
                return 0;   // App beendet
            }
            catch (Exception ex)
            {
                App.LogError("Helfer für Anpassungen", ex);
                return 1;
            }
        }
    }
}
