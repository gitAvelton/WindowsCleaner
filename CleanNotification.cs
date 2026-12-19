using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace WindowsCleaner
{
    /// <summary>
    /// Windows-Benachrichtigung nach einer geplanten Bereinigung, z. B.:
    ///   [Logo]  Geplante Bereinigung abgeschlossen
    ///           1,24 GB freigegeben · 1.532 Dateien
    ///           Junk-Dateien · Browser-Cache · Papierkorb
    /// </summary>
    public static class CleanNotification
    {
        private static readonly CultureInfo DeDe = CultureInfo.GetCultureInfo("de-DE");

        public static void ShowScheduledResult(long bytesFreed, int filesDeleted, IReadOnlyCollection<string> areas)
        {
            try
            {
                string logo = Path.Combine(AppContext.BaseDirectory, "Assets", "AppLogo.png");
                Uri? logoUri = File.Exists(logo) ? new Uri(logo) : null;

                var manager = AppNotificationManager.Default;
                // Klick auf die Meldung öffnet einfach das Programm – kein eigener Handler nötig,
                // er muss aber vor Register() gesetzt sein.
                manager.NotificationInvoked += (s, e) => { };
                if (logoUri != null)
                    manager.Register("Windows Cleaner", logoUri);
                else
                    manager.Register();

                var builder = new AppNotificationBuilder();
                if (logoUri != null)
                    builder.SetAppLogoOverride(logoUri, AppNotificationImageCrop.Default);

                builder.AddText("Geplante Bereinigung abgeschlossen");
                if (filesDeleted > 0 || bytesFreed > 0)
                {
                    string line = $"{FormatSize(bytesFreed)} freigegeben";
                    if (filesDeleted > 0)
                        line += $" · {filesDeleted.ToString("N0", DeDe)} {(filesDeleted == 1 ? "Datei" : "Dateien")}";
                    builder.AddText(line);
                    if (areas.Count > 0)
                        builder.AddText(string.Join(" · ", areas));
                }
                else
                {
                    builder.AddText("Es gab nichts zu bereinigen – alles ist sauber.");
                    if (areas.Count > 0)
                        builder.AddText(string.Join(" · ", areas));
                }

                manager.Show(builder.BuildNotification());
            }
            catch (Exception ex)
            {
                // Eine fehlende Benachrichtigung darf die Bereinigung nicht stören.
                App.LogError("Benachrichtigung", ex);
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024L * 1024) return $"{(bytes / 1024.0).ToString("N1", DeDe)} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{(bytes / (1024.0 * 1024)).ToString("N1", DeDe)} MB";
            return $"{(bytes / (1024.0 * 1024 * 1024)).ToString("N2", DeDe)} GB";
        }
    }
}
