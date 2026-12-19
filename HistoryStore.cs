using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WindowsCleaner
{
    /// <summary>Ein einzelner Verlaufseintrag (eine Bereinigung).</summary>
    public sealed record HistoryEntry(
        DateTimeOffset Timestamp,
        string Category,
        int FilesDeleted,
        long BytesFreed,
        int FailedCount,
        string Trigger);

    /// <summary>
    /// Persistenter Verlauf unter %LocalAppData%\WindowsCleaner\history.json.
    /// Funktioniert unabhängig vom Speicherort der .exe – also sowohl aus dem
    /// Publish-Ordner als auch nach regulärer Installation, mit geteilter Historie.
    /// </summary>
    public static class HistoryStore
    {
        private static readonly object _lock = new();
        private static List<HistoryEntry>? _cache;

        private const int MaxEntries = 5000;

        private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

        public static string HistoryDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowsCleaner");

        public static string HistoryFilePath => Path.Combine(HistoryDirectory, "history.json");

        public static IReadOnlyList<HistoryEntry> Load()
        {
            lock (_lock)
            {
                return LoadLocked().ToList();
            }
        }

        public static void Add(HistoryEntry entry)
        {
            lock (_lock)
            {
                var entries = LoadLocked();
                entries.Add(entry);
                // Datei nicht endlos wachsen lassen – die ältesten Einträge fallen weg.
                if (entries.Count > MaxEntries)
                    entries.RemoveRange(0, entries.Count - MaxEntries);
                SaveLocked(entries);
            }
        }

        public static void Clear()
        {
            lock (_lock)
            {
                try
                {
                    if (File.Exists(HistoryFilePath))
                        File.Delete(HistoryFilePath);
                }
                catch
                {
                    // Datei ist gesperrt – Cache trotzdem leeren und leere Datei schreiben.
                }
                _cache = new List<HistoryEntry>();
                SaveLocked(_cache);
            }
        }

        private static List<HistoryEntry> LoadLocked()
        {
            if (_cache != null)
                return _cache;

            var entries = new List<HistoryEntry>();
            try
            {
                if (File.Exists(HistoryFilePath))
                {
                    string json = File.ReadAllText(HistoryFilePath);
                    if (!string.IsNullOrWhiteSpace(json))
                        entries = JsonSerializer.Deserialize<List<HistoryEntry>>(json, _jsonOptions)
                                  ?? new List<HistoryEntry>();
                    // Einträge aus kaputten/alten Dateien ohne Pflichtfelder aussortieren.
                    entries.RemoveAll(e => e == null || e.Category == null);
                }
            }
            catch
            {
                // Kaputte Datei nicht das Programm abstürzen lassen – als leer starten.
                entries = new List<HistoryEntry>();
            }

            _cache = entries;
            return _cache;
        }

        private static void SaveLocked(List<HistoryEntry> entries)
        {
            try
            {
                Directory.CreateDirectory(HistoryDirectory);
                string tempPath = HistoryFilePath + ".tmp";
                string json = JsonSerializer.Serialize(entries, _jsonOptions);
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, HistoryFilePath, overwrite: true);
            }
            catch
            {
                // Verlauf darf eine Bereinigung niemals fehlschlagen lassen.
            }
        }

        // ------------------------------------------------------------------
        // Auswertungen (reine Funktionen auf der Eintragsliste)
        // ------------------------------------------------------------------

        public static long TotalBytes(IEnumerable<HistoryEntry> entries) =>
            entries.Sum(e => e.BytesFreed);

        public static long BytesSince(IEnumerable<HistoryEntry> entries, DateTimeOffset from) =>
            entries.Where(e => e.Timestamp >= from).Sum(e => e.BytesFreed);

        /// <summary>Wird von außen (z. B. geplanter Lauf) geschrieben? Dann Cache neu laden.</summary>
        public static void Invalidate()
        {
            lock (_lock) { _cache = null; }
        }

        public static HistoryEntry? LastEntry(IEnumerable<HistoryEntry> entries) =>
            entries.OrderByDescending(e => e.Timestamp).FirstOrDefault();

        /// <summary>Summen pro Kalendertag der letzten <paramref name="days"/> Tage (ältester zuerst).</summary>
        public static IReadOnlyList<(DateTime Date, long Bytes)> DailyTotals(
            IEnumerable<HistoryEntry> entries, int days, DateTime today)
        {
            var totals = new Dictionary<DateTime, long>();
            foreach (var entry in entries)
            {
                DateTime day = entry.Timestamp.LocalDateTime.Date;
                totals[day] = totals.TryGetValue(day, out long sum) ? sum + entry.BytesFreed : entry.BytesFreed;
            }

            var result = new List<(DateTime, long)>();
            for (int i = days - 1; i >= 0; i--)
            {
                DateTime day = today.Date.AddDays(-i);
                result.Add((day, totals.TryGetValue(day, out long sum) ? sum : 0));
            }
            return result;
        }
    }
}
