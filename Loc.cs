using System;
using System.Globalization;
using System.Linq;
using System.Resources;
using Microsoft.UI.Xaml.Markup;

namespace WindowsCleaner
{
    /// <summary>
    /// Sprache der Oberfläche: Deutsch, wenn die Windows-Anzeigesprache Deutsch ist,
    /// sonst Englisch. Die Texte stehen in Strings.resx (Englisch, Standard) und
    /// Strings.de.resx (Deutsch).
    ///
    /// Im Code: <c>Loc.Get("Key")</c> bzw. <c>Loc.Format("Key", args)</c>.
    /// In XAML: <c>Text="{local:Loc Key=Key}"</c>.
    ///
    /// Zum Testen lässt sich die Sprache mit <c>--lang=en</c> / <c>--lang=de</c>
    /// oder der Umgebungsvariablen WINDOWSCLEANER_LANG überschreiben.
    /// </summary>
    [MarkupExtensionReturnType(ReturnType = typeof(string))]
    public sealed class Loc : MarkupExtension
    {
        /// <summary>Schlüssel des Textes (für die Verwendung in XAML).</summary>
        public string Key { get; set; } = string.Empty;

        protected override object ProvideValue() => Get(Key);

        private static readonly ResourceManager Resources =
            new("WindowsCleaner.Strings", typeof(Loc).Assembly);

        /// <summary>Sprache der Texte ("de" oder "en").</summary>
        public static CultureInfo UiCulture { get; }

        /// <summary>Formatierung von Zahlen, Datum und Uhrzeit passend zur Sprache.</summary>
        public static CultureInfo Culture { get; }

        public static bool IsGerman { get; }

        static Loc()
        {
            string? requested = RequestedLanguage();
            CultureInfo system = CultureInfo.CurrentUICulture;
            string language = requested ?? system.TwoLetterISOLanguageName;
            IsGerman = language.Equals("de", StringComparison.OrdinalIgnoreCase);
            UiCulture = CultureInfo.GetCultureInfo(IsGerman ? "de" : "en");

            // Regionale Formate behalten, solange sie zur Sprache passen (z. B. de-AT, en-GB),
            // sonst die Standardformate der Sprache verwenden.
            CultureInfo region = CultureInfo.CurrentCulture;
            if (IsGerman)
                Culture = region.TwoLetterISOLanguageName == "de" ? region : CultureInfo.GetCultureInfo("de-DE");
            else
                Culture = region.TwoLetterISOLanguageName == "en" ? region : CultureInfo.GetCultureInfo("en-US");
        }

        private static string? RequestedLanguage()
        {
            try
            {
                string? arg = Environment.GetCommandLineArgs()
                    .FirstOrDefault(a => a.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase));
                string? value = arg?.Substring("--lang=".Length)
                                ?? Environment.GetEnvironmentVariable("WINDOWSCLEANER_LANG")
                                ?? SavedLanguage;
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
            catch
            {
                return null;
            }
        }

        private const string SettingsKey = @"Software\WindowsCleaner";

        /// <summary>
        /// Gespeicherte Sprache ("de"/"en") aus HKCU\Software\WindowsCleaner\Language –
        /// gesetzt vom Installer bzw. in den Einstellungen. null = Windows-Sprache.
        /// </summary>
        public static string? SavedLanguage
        {
            get
            {
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey);
                    string? value = key?.GetValue("Language") as string;
                    return value is "de" or "en" ? value : null;
                }
                catch
                {
                    return null;
                }
            }
            set
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SettingsKey);
                if (value is "de" or "en")
                    key.SetValue("Language", value);
                else
                    key.DeleteValue("Language", throwOnMissingValue: false);
            }
        }

        /// <summary>Text zum Schlüssel; fehlt er, wird der Schlüssel selbst angezeigt.</summary>
        public static string Get(string key)
        {
            try
            {
                return Resources.GetString(key, UiCulture) ?? key;
            }
            catch
            {
                return key;
            }
        }

        /// <summary>Text in einer bestimmten Sprache ("de"/"en"), z. B. für die Sprachauswahl im Setup.</summary>
        public static string Get(string key, string language) =>
            Resources.GetString(key, CultureInfo.GetCultureInfo(language)) ?? key;

        /// <summary>Text mit Platzhaltern ({0}, {1} …), formatiert in der Sprache der Oberfläche.</summary>
        public static string Format(string key, params object[] args) =>
            string.Format(Culture, Get(key), args);

        /// <summary>"1 Datei" / "3 Dateien" (Zahl mit Tausendertrennzeichen).</summary>
        public static string Files(long count) =>
            Format(count == 1 ? "Files_One" : "Files_Many", count.ToString("N0", Culture));

        // ------------------------------------------------------------------
        // Datum und Uhrzeit
        // ------------------------------------------------------------------

        /// <summary>Datum, z. B. "19.12.2026" bzw. "12/19/2026".</summary>
        public static string Date(DateTime value) =>
            value.ToString(IsGerman ? "dd.MM.yyyy" : "d", Culture);

        /// <summary>Uhrzeit, z. B. "14:30 Uhr" bzw. "2:30 PM".</summary>
        public static string Time(DateTime value) =>
            Format("TimeOfDay", value.ToString(IsGerman ? "HH:mm" : "t", Culture));

        /// <summary>Uhrzeit ohne führende Null, z. B. "3:00 Uhr" bzw. "3:00 AM".</summary>
        public static string Time(TimeSpan value) =>
            Format("TimeOfDay", DateTime.Today.Add(value).ToString(IsGerman ? "H:mm" : "t", Culture));

        /// <summary>Datum mit Uhrzeit, z. B. "19.12.2026 14:30" bzw. "12/19/2026 2:30 PM".</summary>
        public static string DateAndTime(DateTime value) =>
            value.ToString(IsGerman ? "dd.MM.yyyy HH:mm" : "g", Culture);

        /// <summary>Tag im Monat, z. B. "1." bzw. "1st".</summary>
        public static string DayOfMonth(int day)
        {
            if (IsGerman)
                return $"{day}.";
            string suffix = (day % 100) is 11 or 12 or 13 ? "th" : (day % 10) switch
            {
                1 => "st",
                2 => "nd",
                3 => "rd",
                _ => "th"
            };
            return $"{day}{suffix}";
        }

        /// <summary>Name des Wochentags, z. B. "Montag" bzw. "Monday".</summary>
        public static string DayName(DayOfWeek day) => Culture.DateTimeFormat.GetDayName(day);

        // ------------------------------------------------------------------
        // Gespeicherte Werte anzeigen: Verlauf und Reparaturverlauf speichern
        // feste (deutsche) Werte. Sie bleiben so, damit bestehende Einträge und
        // ältere Versionen lesbar bleiben, und werden nur für die Anzeige übersetzt.
        // ------------------------------------------------------------------

        /// <summary>Bereich eines Verlaufseintrags, z. B. "Browser-Cache · Chrome".</summary>
        public static string Category(string stored)
        {
            const string browserPrefix = HistoryCategories.BrowserCache + " · ";
            if (stored.StartsWith(browserPrefix, StringComparison.Ordinal))
                return Get("Category_BrowserCache") + " · " + stored.Substring(browserPrefix.Length);

            return stored switch
            {
                HistoryCategories.Junk => Get("Category_Junk"),
                HistoryCategories.BrowserCache => Get("Category_BrowserCache"),
                HistoryCategories.Explorer => Get("Category_Explorer"),
                HistoryCategories.Dns => Get("Category_Dns"),
                HistoryCategories.RecycleBin => Get("Category_RecycleBin"),
                HistoryCategories.Updates => Get("Category_Updates"),
                HistoryCategories.Scheduled => Get("Category_Scheduled"),
                _ => stored
            };
        }

        /// <summary>Werkzeuge eines Reparatureintrags, z. B. "Reparatur: DISM, SFC".</summary>
        public static string RepairTools(string stored)
        {
            if (stored.StartsWith(RepairModes.Fix + ": ", StringComparison.Ordinal))
                return Get("Repair_ModeFix") + stored.Substring(RepairModes.Fix.Length);
            if (stored.StartsWith(RepairModes.Scan + ": ", StringComparison.Ordinal))
                return Get("Repair_ModeScan") + stored.Substring(RepairModes.Scan.Length);
            return stored;
        }
    }

    /// <summary>Bereiche, wie sie in history.json gespeichert werden (nicht übersetzen).</summary>
    public static class HistoryCategories
    {
        public const string Junk = "Junk-Dateien";
        public const string BrowserCache = "Browser-Cache";
        public const string Explorer = "Explorer-Verlauf";
        public const string Dns = "DNS-Cache";
        public const string RecycleBin = "Papierkorb";
        public const string Updates = "Windows-Update-Reste";
        public const string Scheduled = "Geplante Bereinigung";

        public static string Browser(string browser) => $"{BrowserCache} · {browser}";
    }

    /// <summary>Auslöser, wie sie in history.json gespeichert werden (nicht übersetzen).</summary>
    public static class HistoryTriggers
    {
        public const string Single = "Einzeln";
        public const string CleanAll = "Alle bereinigen";
        public const string Scheduled = "Geplant";
    }

    /// <summary>Werte im Reparaturverlauf (repair_history.json, nicht übersetzen).</summary>
    public static class RepairModes
    {
        public const string Fix = "Reparatur";
        public const string Scan = "Scan";

        public const string StatusSuccess = "Erfolg";
        public const string StatusCancelled = "Abgebrochen";
        public const string StatusError = "Fehler";
        public const string StatusPartial = "Teilweise";
    }
}
