using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WindowsCleaner
{
    public sealed record ReleaseNoteItem(string? Lead, string Text);

    public sealed record ReleaseNoteSection(string Title, string Glyph, List<ReleaseNoteItem> Items);

    public sealed record ReleaseNote(Version Version, DateTime? Date, List<ReleaseNoteSection> Sections)
    {
        /// <summary>Kurzfassung für die Kopfzeile in den Einstellungen.</summary>
        public string Summary { get; set; } = "";
    }

    /// <summary>
    /// Neuerungen je Version aus ReleaseNotes\de.md und en.md (stecken in der exe, neueste zuerst). Aufbau:
    /// "# Version | Datum", "&gt; Kurzfassung", "## Bereich &lt;!-- Symbol --&gt;" und "- **Stichwort:** Text". Derselbe Text passt
    /// damit auch auf die Release-Seite bei GitHub.
    /// </summary>
    public static class ReleaseNotes
    {
        private const string SettingsKey = @"Software\WindowsCleaner";
        private const string SeenValue = "SeenVersion";   // schreibt auch setup.iss beim Update von 1.0/1.1

        private static readonly Regex SectionLine = new(@"^## (.+?)\s*(?:<!--\s*([0-9A-Fa-f]{4})\s*-->)?$", RegexOptions.Compiled);
        private static readonly Regex ItemLine = new(@"^- (?:\*\*(.+?)\*\*\s*)?(.*)$", RegexOptions.Compiled);

        public static List<ReleaseNote> Load()
        {
            var notes = new List<ReleaseNote>();
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Loc.IsGerman ? "ReleaseNotes.de" : "ReleaseNotes.en");
            if (stream == null) return notes;
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith("# ", StringComparison.Ordinal))
                {
                    string[] parts = line.Substring(2).Split('|', StringSplitOptions.TrimEntries);
                    if (!Version.TryParse(parts[0], out var version)) continue;
                    DateTime? date = parts.Length > 1 && DateTime.TryParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var day) ? day : null;
                    notes.Add(new ReleaseNote(Normalize(version), date, new()));
                }
                else if (notes.Count > 0 && line.StartsWith("> ", StringComparison.Ordinal))
                {
                    notes[^1].Summary = line.Substring(2);
                }
                else if (notes.Count > 0 && SectionLine.Match(line) is { Success: true } section)
                {
                    string glyph = section.Groups[2].Success
                        ? ((char)Convert.ToInt32(section.Groups[2].Value, 16)).ToString() : "\uE735";
                    notes[^1].Sections.Add(new ReleaseNoteSection(section.Groups[1].Value, glyph, new()));
                }
                else if (notes.Count > 0 && notes[^1].Sections.Count > 0 && ItemLine.Match(line) is { Success: true } item)
                {
                    notes[^1].Sections[^1].Items.Add(new ReleaseNoteItem(item.Groups[1].Success ? item.Groups[1].Value : null, item.Groups[2].Value));
                }
            }
            return notes;
        }

        /// <summary>
        /// Neuerungen seit der zuletzt benutzten Version – leer bei der ersten Installation und bei jedem weiteren
        /// Start. Wer eine Version überspringt, bekommt auch deren Neuerungen.
        /// </summary>
        public static List<ReleaseNote> TakeUnseen()
        {
            Version current = Normalize(GitHubUpdater.GetCurrentVersion());
            using var key = Registry.CurrentUser.CreateSubKey(SettingsKey);
            string? stored = key.GetValue(SeenValue) as string;
            if (stored != current.ToString()) key.SetValue(SeenValue, current.ToString());
            if (!Version.TryParse(stored, out var seen)) return new();
            seen = Normalize(seen);
            return Load().Where(n => n.Version > seen && n.Version <= current).ToList();
        }

        public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
    }
}
