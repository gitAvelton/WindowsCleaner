using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WindowsCleaner
{
    /// <summary>
    /// Merkt sich, welche Anpassungen noch auf einen Explorer-Neustart warten (auch über einen
    /// Neustart des Programms hinweg). Erledigt ist ein Eintrag, wenn der Explorer danach neu
    /// gestartet wurde – egal wodurch – oder wenn der alte Wert wieder eingestellt wird.
    /// </summary>
    internal static class ExplorerRestartTracker
    {
        private const string KeyPath = @"Software\WindowsCleaner\PendingRestart";

        public static bool IsPending => Load().Count > 0;

        public static void Changed(string id, string before, string now, bool restartNeeded)
        {
            var pending = Load();
            if (pending.TryGetValue(id, out string? original))
            {
                if (original == now)
                    Delete(id);
                return;
            }
            if (!restartNeeded || before == now) return;
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            key.SetValue(id, $"{DateTime.UtcNow.Ticks}|{before}", RegistryValueKind.String);
        }

        public static void Clear() => Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);

        /// <summary>Offene Einträge: Id -> Wert, mit dem der laufende Explorer gestartet ist.</summary>
        private static Dictionary<string, string> Load()
        {
            var result = new Dictionary<string, string>();
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
                if (key == null) return result;
                DateTime? shellStart = ShellStartUtc();
                foreach (string id in key.GetValueNames())
                {
                    string[] parts = (key.GetValue(id) as string ?? "").Split('|', 2);
                    if (parts.Length < 2 || !long.TryParse(parts[0], out long ticks)) continue;
                    if (shellStart.HasValue && shellStart.Value.Ticks > ticks) continue;
                    result[id] = parts[1];
                }
            }
            catch (Exception ex)
            {
                App.LogError("Ausstehender Explorer-Neustart", ex);
            }
            return result;
        }

        private static void Delete(string id)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            key?.DeleteValue(id, throwOnMissingValue: false);
        }

        /// <summary>Startzeit des Explorers, der Taskleiste und Desktop anzeigt.</summary>
        private static DateTime? ShellStartUtc()
        {
            try
            {
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero) return null;
                GetWindowThreadProcessId(shell, out uint pid);
                using var process = Process.GetProcessById((int)pid);
                return process.StartTime.ToUniversalTime();
            }
            catch
            {
                return null;
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    }
}