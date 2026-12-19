using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace WindowsCleaner
{
    /// <summary>Speichert die Einstellungen für die geplante Bereinigung.</summary>
    public sealed class ScheduleSettings
    {
        public bool CleanJunk { get; set; } = true;
        public bool CleanBrowser { get; set; } = true;
        public bool CleanExplorer { get; set; } = true;
        public bool CleanDns { get; set; } = false; // DNS braucht evtl. Admin
        public bool CleanRecycleBin { get; set; } = false; // Papierkorb (aus Sicherheitsgründen standardmäßig aus)

        // Reparatur-Auswahl (persistiert im Reparatur-Tab)
        public bool RepairDism { get; set; } = true;
        public bool RepairSfc { get; set; } = true;
        public bool RepairChkdsk { get; set; } = false;

        /// <summary>Intervall: Daily, Weekly, Monthly</summary>
        public string Interval { get; set; } = "Weekly";

        /// <summary>Uhrzeit der Bereinigung im Format "HH:mm" (Standard 03:00).</summary>
        public string Time { get; set; } = "03:00";

        /// <summary>Wochentag bei wöchentlicher Bereinigung.</summary>
        public DayOfWeek WeeklyDay { get; set; } = DayOfWeek.Sunday;

        /// <summary>Tag im Monat (1–31) bei monatlicher Bereinigung.
        /// Hat ein Monat weniger Tage, wird an dessen letztem Tag bereinigt.</summary>
        public int MonthlyDay { get; set; } = 1;

        /// <summary>Uhrzeit als TimeSpan (bei ungültigem Wert 03:00).</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public TimeSpan TimeOfDay
        {
            get => TimeSpan.TryParseExact(Time, @"hh\:mm", CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
                ? t
                : new TimeSpan(3, 0, 0);
            set => Time = new TimeSpan(value.Hours, value.Minutes, 0).ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>Intervall als deutscher Anzeigetext.</summary>
        public static string IntervalDisplayName(string interval) => interval switch
        {
            "Daily" => "täglich",
            "Monthly" => "monatlich",
            _ => "wöchentlich"
        };

        private static readonly CultureInfo DeDe = CultureInfo.GetCultureInfo("de-DE");

        /// <summary>Deutscher Name des Wochentags, z. B. "Montag".</summary>
        public static string DayName(DayOfWeek day) => DeDe.DateTimeFormat.GetDayName(day);

        /// <summary>Kurzform für die Titelzeile, z. B. "Jeden Montag um 14:30 Uhr".</summary>
        public string DescribeShort()
        {
            string time = TimeOfDay.ToString(@"h\:mm", CultureInfo.InvariantCulture);
            return Interval switch
            {
                "Daily" => $"Täglich um {time} Uhr",
                "Monthly" => $"Monatlich am {MonthlyDay}. um {time} Uhr",
                _ => $"Jeden {DayName(WeeklyDay)} um {time} Uhr"
            };
        }

        /// <summary>Beschreibt die Planung, z. B. "jeden Montag um 14:30 Uhr".</summary>
        public string Describe()
        {
            string time = TimeOfDay.ToString(@"h\:mm", CultureInfo.InvariantCulture);
            return Interval switch
            {
                "Daily" => $"täglich um {time} Uhr",
                "Monthly" => MonthlyDay > 28
                    ? $"monatlich am {MonthlyDay}. um {time} Uhr (in kürzeren Monaten am letzten Tag)"
                    : $"monatlich am {MonthlyDay}. um {time} Uhr",
                _ => $"jeden {DayName(WeeklyDay)} um {time} Uhr"
            };
        }

        /// <summary>Ob die Aufgabe mit höchsten Privilegien (Admin) laufen soll.</summary>
        public bool RunWithHighestPrivileges { get; set; } = false;
    }

    public static class ScheduleStore
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowsCleaner", "schedule.json");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public static ScheduleSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    var settings = JsonSerializer.Deserialize<ScheduleSettings>(json, JsonOptions) ?? new ScheduleSettings();
                    if (settings.Interval is not ("Daily" or "Weekly" or "Monthly"))
                        settings.Interval = "Weekly";
                    settings.TimeOfDay = settings.TimeOfDay; // ungültige Uhrzeit normalisieren
                    if (!Enum.IsDefined(settings.WeeklyDay))
                        settings.WeeklyDay = DayOfWeek.Sunday;
                    settings.MonthlyDay = Math.Clamp(settings.MonthlyDay, 1, 31);
                    return settings;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScheduleStore.Load fehlgeschlagen: {ex.Message}");
            }
            return new ScheduleSettings();
        }

        public static void Save(ScheduleSettings settings)
        {
            try
            {
                var dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(settings, JsonOptions);
                var tmp = SettingsPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, SettingsPath, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScheduleStore.Save fehlgeschlagen: {ex.Message}");
            }
        }
    }
}
