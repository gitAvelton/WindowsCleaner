using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace WindowsCleaner
{
    /// <summary>Ein Eintrag im Reparatur-Verlauf.</summary>
    public sealed record RepairHistoryEntry(
        DateTimeOffset Timestamp,
        string Tool,           // z. B. "DISM /RestoreHealth"
        string Status,         // "Erfolg" oder "Fehler"
        string Output          // Vollständige Ausgabe (gekürzt für Anzeige)
    );

    public static class RepairHistoryStore
    {
        private static readonly string HistoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowsCleaner", "repair_history.json");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        private static readonly SemaphoreSlim Lock = new(1, 1);

        public static void Add(RepairHistoryEntry entry)
        {
            Lock.Wait();
            try
            {
                var list = LoadInternal();
                list.Insert(0, entry);
                // Nur letzte 100 Einträge behalten
                if (list.Count > 100) list.RemoveRange(100, list.Count - 100);
                SaveInternal(list);
            }
            finally { Lock.Release(); }
        }

        public static IReadOnlyList<RepairHistoryEntry> Load()
        {
            Lock.Wait();
            try { return LoadInternal(); }
            finally { Lock.Release(); }
        }

        private static List<RepairHistoryEntry> LoadInternal()
        {
            try
            {
                if (File.Exists(HistoryPath))
                {
                    var json = File.ReadAllText(HistoryPath);
                    var list = JsonSerializer.Deserialize<List<RepairHistoryEntry>>(json, JsonOptions)
                               ?? new List<RepairHistoryEntry>();
                    list.RemoveAll(e => e == null || e.Tool == null);
                    return list;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"RepairHistoryStore.Load fehlgeschlagen: {ex.Message}");
            }
            return new List<RepairHistoryEntry>();
        }

        private static void SaveInternal(List<RepairHistoryEntry> list)
        {
            try
            {
                var dir = Path.GetDirectoryName(HistoryPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(list, JsonOptions);
                var tmp = HistoryPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, HistoryPath, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"RepairHistoryStore.Save fehlgeschlagen: {ex.Message}");
            }
        }

        public static void Clear()
        {
            Lock.Wait();
            try
            {
                if (File.Exists(HistoryPath))
                    File.Delete(HistoryPath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"RepairHistoryStore.Clear fehlgeschlagen: {ex.Message}");
            }
            finally { Lock.Release(); }
        }
    }
}
