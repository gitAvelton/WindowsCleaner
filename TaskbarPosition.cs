using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace WindowsCleaner
{
    /// <summary>Bildschirmkante der Taskleiste; die Zahlen sind die Werte, die Windows selbst speichert.</summary>
    public enum TaskbarEdge { Left = 0, Top = 1, Right = 2, Bottom = 3 }

    /// <summary>
    /// Position der Taskleiste. Neuere Windows-11-Versionen können das selbst und übernehmen den Wert sofort,
    /// ohne Neustart des Explorers.
    /// </summary>
    public static class TaskbarPosition
    {
        private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        private const string ValueName = "TaskbarLocation";

        private static readonly Lazy<bool> KnownToWindows = new(() =>
        {
            try
            {
                if (Environment.OSVersion.Version.Build < 26100) return false;
                // Kennt die Taskleiste dieser Windows-Version die Einstellung? Zuverlässiger als eine Versionsnummer,
                // weil Microsoft sie nach und nach per Update verteilt.
                byte[] taskbar = File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "Taskbar.dll"));
                return taskbar.AsSpan().IndexOf(Encoding.Unicode.GetBytes(ValueName)) >= 0;
            }
            catch
            {
                return false;
            }
        });

        public static bool Supported => KnownToWindows.Value;

        private static int? Stored()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Advanced);
                return key?.GetValue(ValueName) as int?;
            }
            catch
            {
                return null;
            }
        }

        public static TaskbarEdge Get() =>
            Supported && Stored() is { } value and >= 0 and <= 3 ? (TaskbarEdge)value : TaskbarEdge.Bottom;

        public static bool IsVertical(TaskbarEdge edge) => edge is TaskbarEdge.Left or TaskbarEdge.Right;

        /// <summary>
        /// Taskleiste verschieben. Folgt sie nicht (z. B. weil Windows die Funktion hier noch nicht freigeschaltet hat),
        /// wird der alte Wert wiederhergestellt.
        /// </summary>
        public static bool Set(TaskbarEdge edge)
        {
            int? before = Stored();
            using var key = Registry.CurrentUser.CreateSubKey(Advanced);
            key.SetValue(ValueName, (int)edge, RegistryValueKind.DWord);

            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 2500)
            {
                if (IsAt(edge)) return true;
                Thread.Sleep(40);
            }
            if (before is { } value) key.SetValue(ValueName, value, RegistryValueKind.DWord);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            return false;
        }

        private static bool IsAt(TaskbarEdge edge)
        {
            IntPtr bar = FindWindow("Shell_TrayWnd", null);
            if (bar == IntPtr.Zero) return true;   // Explorer startet gerade neu und liest den Wert dabei
            var monitor = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetWindowRect(bar, out var r) || !GetMonitorInfo(MonitorFromWindow(bar, 2), ref monitor)) return false;
            bool vertical = r.Bottom - r.Top > r.Right - r.Left;
            if (vertical != IsVertical(edge)) return false;
            var m = monitor.rcMonitor;
            return vertical
                ? (r.Left + r.Right < m.Left + m.Right) == (edge == TaskbarEdge.Left)
                : (r.Top + r.Bottom < m.Top + m.Bottom) == (edge == TaskbarEdge.Top);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string? windowName);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    }
}
