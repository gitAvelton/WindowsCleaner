using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WindowsCleaner
{
    /// <summary>
    /// Führt die geplante Bereinigung ohne Fenster aus (Aufruf durch die
    /// Windows-Aufgabenplanung mit "--auto-clean --junk --browser ...").
    /// Es erscheint keine UAC-Abfrage – DNS und Windows-Update-Cache werden nur
    /// geleert, wenn die Aufgabe bereits mit Adminrechten läuft.
    /// </summary>
    public static class AutoCleanRunner
    {
        public const string AutoCleanArgument = "--auto-clean";
        private const string Trigger = HistoryTriggers.Scheduled;

        /// <summary>Eintrag, wenn ein geplanter Lauf nichts zu löschen fand – so sieht man im Verlauf trotzdem, dass er stattgefunden hat.</summary>
        public const string NothingToCleanCategory = HistoryCategories.Scheduled;

        private static bool _recorded;
        private static long _bytes;
        private static int _files;

        public static bool IsAutoCleanRequest(IReadOnlyCollection<string> args) =>
            args.Any(a => a.Equals(AutoCleanArgument, StringComparison.OrdinalIgnoreCase));

        public static int Run(IReadOnlyCollection<string> args)
        {
            bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

            _recorded = false;
            _bytes = 0;
            _files = 0;
            var areas = new List<string>();
            try
            {
                // Bereiche für die Benachrichtigung (in der Sprache der Oberfläche).
                if (Has("--junk"))
                    areas.Add(Loc.Get("Category_Junk"));
                if (Has("--browser"))
                    areas.Add(Loc.Get("Category_BrowserCache"));
                if (Has("--explorer"))
                    areas.Add(Loc.Get("Category_Explorer"));
                if (Has("--dns"))
                    areas.Add(Loc.Get("Category_Dns"));
                if (Has("--updates"))
                    areas.Add(Loc.Get("Category_Updates"));
                if (Has("--recyclebin"))
                    areas.Add(Loc.Get("Category_RecycleBin"));

                if (Has("--junk"))
                    Record(HistoryCategories.Junk, CleanerService.CleanDirectory(Path.GetTempPath()));

                if (Has("--browser"))
                {
                    foreach (string browser in BrowserCacheService.Names)
                    {
                        var result = CleanResult.Zero;
                        foreach (string path in BrowserCacheService.GetCachePaths(browser))
                            result += CleanerService.CleanDirectory(path);
                        Record(HistoryCategories.Browser(browser), result);
                    }
                }

                if (Has("--explorer"))
                {
                    string recent = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"Microsoft\Windows\Recent");
                    Record(HistoryCategories.Explorer, CleanerService.CleanDirectory(recent));
                }

                if (Has("--dns"))
                {
                    var (exitCode, _) = CleanerService.FlushDnsCache();
                    if (exitCode == 0)
                    {
                        HistoryStore.Add(new HistoryEntry(DateTimeOffset.Now, HistoryCategories.Dns, 0, 0, 0, Trigger));
                        _recorded = true;
                    }
                }

                // Wird gerade ein Update installiert oder wartet eines auf den Neustart, bleibt der Cache unangetastet.
                if (Has("--updates") && CleanerService.IsElevated())
                {
                    var updates = UpdateCleanupService.Clean();
                    if (updates.Outcome == UpdateCleanupService.Outcome.Done)
                        Record(HistoryCategories.Updates, new CleanResult(updates.BytesFreed, updates.FilesDeleted, updates.FailedCount));
                }

                if (Has("--recyclebin"))
                {
                    var query = CleanerService.QueryRecycleBin();
                    if (query.Ok && query.Items > 0 && CleanerService.EmptyRecycleBin())
                        Record(HistoryCategories.RecycleBin, new CleanResult(query.Bytes, (int)Math.Min(int.MaxValue, query.Items), 0));
                }

                // Nichts gefunden? Trotzdem einen Eintrag schreiben, damit der Lauf sichtbar ist.
                if (!_recorded)
                    HistoryStore.Add(new HistoryEntry(DateTimeOffset.Now, NothingToCleanCategory, 0, 0, 0, Trigger));

                // Kurze Windows-Benachrichtigung mit dem Ergebnis.
                CleanNotification.ShowScheduledResult(_bytes, _files, areas);

                return 0;
            }
            catch (Exception ex)
            {
                App.LogError("Geplante Bereinigung", ex);
                return 1;
            }
        }

        private static void Record(string category, CleanResult result)
        {
            if (result.FilesDeleted == 0 && result.BytesFreed == 0)
                return;
            HistoryStore.Add(new HistoryEntry(DateTimeOffset.Now, category, result.FilesDeleted,
                result.BytesFreed, result.FailedCount, Trigger));
            _recorded = true;
            _bytes += result.BytesFreed;
            _files += result.FilesDeleted;
        }
    }
}
