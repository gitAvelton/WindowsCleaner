using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace WindowsCleaner
{
    /// <summary>
    /// Ein Tastenkürzel. Keys in englischer Schreibweise ("Win+Shift+S"), Varianten mit " / " getrennt;
    /// die Anzeige übersetzt die Tastennamen. Tags: weitere Suchwörter (deutsch und englisch), damit man
    /// den genauen Titel nicht kennen muss.
    /// </summary>
    public sealed record Shortcut(string Keys, string German, string English, string Tags)
    {
        public string Text => Loc.IsGerman ? German : English;

        /// <summary>Tasten des Kürzels; je Taste alle erlaubten Varianten ("Left / Right").</summary>
        public IReadOnlyList<string[]> Parts { get; } = Keys.Split('+')
            .Select(p => p == "1 … 9"
                ? Enumerable.Range(1, 9).Select(n => n.ToString(CultureInfo.InvariantCulture)).ToArray()
                : p.Split(" / "))
            .ToArray();

        /// <summary>Kommen alle gedrückten Tasten in diesem Kürzel vor?</summary>
        public bool ContainsKeys(IReadOnlyCollection<string> pressed)
        {
            var open = Parts.ToList();
            foreach (string key in pressed)
            {
                int index = open.FindIndex(p => p.Contains(key));
                if (index < 0) return false;
                open.RemoveAt(index);
            }
            return true;
        }

        private string[]? _words;

        /// <summary>Passt jedes Wort der Eingabe zu Titel, Suchwörtern, Thema oder Tasten?</summary>
        public bool Matches(string[] query, ShortcutGroup group)
        {
            _words ??= ShortcutCatalog.Words(string.Join(' ', German, English, Tags, group.German, group.English,
                string.Join(' ', Parts.SelectMany(p => p).Select(k => $"{k} {ShortcutCatalog.KeyName(k)}")),
                Keys.Contains("Win") ? "Windows Windowstaste" : ""));
            // Kurze Eingaben nur am Wortanfang, sonst passt fast alles. Einzelner Buchstabe nach einem anderen Wort ("Win V"): die Taste selbst
            return query.All(q => _words.Any(w => q.Length == 1 && query.Length > 1 ? w == q
                : q.Length < 3 ? w.StartsWith(q, StringComparison.Ordinal) : w.Contains(q, StringComparison.Ordinal)));
        }
    }

    public sealed record ShortcutGroup(string Glyph, string German, string English, IReadOnlyList<Shortcut> Items)
    {
        public string Title => Loc.IsGerman ? German : English;
    }

    /// <summary>Alle Windows-Tastenkürzel der Seite "Shortcuts", nach Thema und darin nach Nutzen sortiert.</summary>
    public static class ShortcutCatalog
    {
        public static IReadOnlyList<ShortcutGroup> Groups { get; } = new List<ShortcutGroup>
        {
            new("\uE8C8", "Kopieren, Einfügen und Rückgängig", "Copy, paste and undo", new List<Shortcut>
            {
                new("Ctrl+C", "Kopieren", "Copy", "zwischenablage clipboard duplizieren übernehmen"),
                new("Ctrl+V", "Einfügen", "Paste", "zwischenablage clipboard insert"),
                new("Ctrl+X", "Ausschneiden", "Cut", "zwischenablage clipboard verschieben move"),
                new("Win+V", "Zwischenablageverlauf öffnen", "Open clipboard history", "clipboard kopiertes kopieren einfügen paste mehrere alte liste history"),
                new("Ctrl+Shift+V", "Ohne Formatierung einfügen (viele Programme)", "Paste without formatting (many apps)", "nur text plain unformatiert schrift zwischenablage"),
                new("Ctrl+Z", "Rückgängig", "Undo", "zurück fehler widerrufen zurücknehmen"),
                new("Ctrl+Y", "Wiederholen", "Redo", "wiederherstellen vor nochmal repeat"),
                new("Ctrl+A", "Alles markieren", "Select all", "auswählen auswahl alle selektieren"),
            }),
            new("\uE722", "Screenshots und Aufnahmen", "Screenshots and recordings", new List<Shortcut>
            {
                new("Win+Shift+S", "Screenshot von einem Bereich", "Screenshot of an area", "bildschirmfoto snipping tool ausschneiden bild foto ausschnitt capture"),
                new("Win+PrtScn", "Ganzen Bildschirm als Bild speichern", "Save the whole screen as a picture", "screenshot bildschirmfoto druck print datei capture"),
                new("Alt+PrtScn", "Aktives Fenster als Bild kopieren", "Copy the active window as a picture", "screenshot bildschirmfoto druck print zwischenablage capture"),
                new("Win+Shift+R", "Bildschirm als Video aufnehmen", "Record the screen as a video", "bildschirmaufnahme snipping tool film aufzeichnen capture"),
                new("Win+Alt+R", "Spielaufnahme starten oder beenden", "Start or stop a game recording", "game bar video gaming aufzeichnen clip capture"),
            }),
            new("\uE7C4", "Fenster wechseln und anordnen", "Switch and arrange windows", new List<Shortcut>
            {
                new("Alt+Tab", "Zwischen Fenstern wechseln", "Switch between windows", "programme apps umschalten task switch"),
                new("Alt+F4", "Fenster schließen; auf dem Desktop: Herunterfahren", "Close window; on the desktop: shut down", "beenden programm app ausschalten quit exit neustart"),
                new("Win+D", "Desktop anzeigen und zurück", "Show the desktop and go back", "alles minimieren verstecken ausblenden hide"),
                new("Win+Left / Right", "Fenster links oder rechts andocken", "Snap window left or right", "hälfte teilen nebeneinander split screen snap pfeil arrow"),
                new("Win+Up / Down", "Fenster maximieren oder verkleinern", "Maximize or shrink window", "groß klein minimieren vollbild größe pfeil arrow"),
                new("Win+Z", "Andocklayouts anzeigen", "Show snap layouts", "aufteilen raster fenster anordnen teilen split"),
                new("Win+Tab", "Aufgabenansicht", "Task view", "übersicht alle fenster virtuelle desktops"),
                new("Win+Shift+Left / Right", "Fenster auf anderen Bildschirm verschieben", "Move window to another display", "monitor zweiter pfeil arrow"),
                new("F11", "Vollbild ein und aus (Browser, Explorer)", "Full screen on and off (browser, File Explorer)", "fullscreen ganzer bildschirm"),
                new("Win+M", "Alle Fenster minimieren", "Minimize all windows", "verstecken ausblenden desktop"),
                new("Win+Shift+M", "Minimierte Fenster wiederherstellen", "Restore minimized windows", "zurückholen anzeigen"),
                new("Win+Home", "Alle anderen Fenster minimieren", "Minimize all other windows", "nur aktives fenster fokus"),
                new("Win+,", "Kurz auf den Desktop schauen", "Peek at the desktop", "vorschau desktop anzeigen"),
            }),
            new("\uE8A7", "Windows-Menüs und Programme öffnen", "Open Windows menus and apps", new List<Shortcut>
            {
                new("Win", "Startmenü", "Start menu", "programme apps start"),
                new("Win+E", "Explorer", "File Explorer", "dateien ordner dateimanager files folder laufwerk"),
                new("Win+I", "Einstellungen", "Settings", "optionen systemsteuerung konfiguration"),
                new("Ctrl+Shift+Esc", "Task-Manager", "Task Manager", "prozesse beenden auslastung cpu arbeitsspeicher hängt abgestürzt"),
                new("Win+S", "Suche", "Search", "finden programme dateien"),
                new("Win+R", "Ausführen", "Run", "befehl cmd regedit command"),
                new("Win+X", "Systemmenü (Geräte-Manager, Terminal, Datenträger …)", "System menu (Device Manager, Terminal, disks …)", "admin powershell kontextmenü start herunterfahren festplatte"),
                new("Win+A", "Schnelleinstellungen (WLAN, Lautstärke …)", "Quick settings (Wi-Fi, volume …)", "bluetooth helligkeit internet flugmodus energiesparen ton brightness"),
                new("Win+N", "Benachrichtigungen und Kalender", "Notifications and calendar", "nachrichten mitteilungen datum uhr info center"),
                new("Win+1 … 9", "Programm an dieser Stelle der Taskleiste", "App at this position on the taskbar", "starten öffnen zahl nummer number"),
                new("Win+W", "Widgets", "Widgets", "wetter nachrichten news weather"),
                new("Win+G", "Game Bar", "Game Bar", "spiele gaming xbox fps aufnahme"),
                new("Win+Pause", "Informationen über diesen PC", "About this PC", "system info hardware version ram prozessor"),
                new("Win+T", "Durch die Programme der Taskleiste gehen", "Cycle through apps on the taskbar", "wechseln fokus"),
                new("Win+B", "Zum Infobereich der Taskleiste springen", "Go to the taskbar corner", "tray symbole system ecke"),
            }),
            new("\uE7F4", "Sperren, Anzeige und Ton", "Lock, display and sound", new List<Shortcut>
            {
                new("Win+L", "PC sperren", "Lock the PC", "abmelden benutzer wechseln passwort bildschirm sicherheit"),
                new("Ctrl+Alt+Del", "Sicherheitsbildschirm (Sperren, Abmelden, Task-Manager)", "Security screen (lock, sign out, Task Manager)", "affengriff kennwort ändern hängt abgestürzt herunterfahren"),
                new("Win+P", "Bildschirm erweitern oder duplizieren", "Extend or duplicate the display", "monitor beamer projektor projizieren zweiter fernseher tv"),
                new("Win+K", "Drahtlosen Bildschirm verbinden", "Connect a wireless display", "monitor fernseher tv miracast streamen übertragen cast"),
                new("Win+Ctrl+V", "Tonausgabe und Lautstärkemixer", "Sound output and volume mixer", "audio lautsprecher kopfhörer speaker headphones"),
                new("Win+Alt+B", "HDR ein und aus", "HDR on and off", "farben helligkeit monitor"),
                new("Win+Space", "Tastatursprache wechseln", "Switch keyboard language", "layout eingabe deutsch englisch qwertz qwerty"),
                new("Win+Ctrl+Shift+B", "Grafiktreiber neu starten (bei schwarzem Bild)", "Restart graphics driver (if the screen is black)", "bildschirm schwarz hängt gpu grafikkarte fehler reparieren"),
            }),
            new("\uE8D2", "Text schreiben und bearbeiten", "Write and edit text", new List<Shortcut>
            {
                new("Win+.", "Emojis und Sonderzeichen", "Emojis and symbols", "smiley gif symbole zeichen herz"),
                new("Win+H", "Text diktieren", "Dictate text", "sprache mikrofon spracheingabe sprechen voice typing"),
                new("Ctrl+Backspace", "Ganzes Wort links löschen", "Delete the word to the left", "entfernen wörter"),
                new("Ctrl+Del", "Ganzes Wort rechts löschen", "Delete the word to the right", "entfernen wörter"),
                new("Ctrl+Left / Right", "Wort für Wort springen", "Jump word by word", "cursor bewegen pfeil arrow"),
                new("Ctrl+Shift+Left / Right", "Wort für Wort markieren", "Select word by word", "auswählen auswahl pfeil arrow"),
                new("Home / End", "Zum Anfang oder Ende der Zeile", "To the start or end of the line", "cursor springen"),
                new("Shift+Home / End", "Bis zum Anfang oder Ende der Zeile markieren", "Select to the start or end of the line", "auswählen auswahl"),
                new("Ctrl+Home / End", "Zum Anfang oder Ende des Textes", "To the start or end of the text", "cursor springen oben unten dokument"),
                new("Ctrl+B", "Fett (im deutschen Word: Strg + Umschalt + F)", "Bold", "schrift formatieren format dick"),
                new("Ctrl+I", "Kursiv (im deutschen Word: Strg + Umschalt + K)", "Italic", "schrift formatieren format schräg"),
                new("Ctrl+U", "Unterstrichen (im deutschen Word: Strg + Umschalt + U)", "Underline", "schrift formatieren format unterstreichen"),
            }),
            new("\uE74E", "Speichern, Suchen und Drucken", "Save, find and print", new List<Shortcut>
            {
                new("Ctrl+S", "Speichern", "Save", "sichern datei file"),
                new("Ctrl+F", "Suchen (Seite, Dokument, Ordner)", "Find (page, document, folder)", "finden text search"),
                new("Ctrl+P", "Drucken", "Print", "drucker pdf papier printer"),
                new("Ctrl+O", "Datei öffnen", "Open file", "laden dokument"),
                new("Ctrl+N", "Neues Fenster oder Dokument", "New window or document", "erstellen anlegen create"),
            }),
            new("\uEC50", "Dateien und Ordner im Explorer", "Files and folders in File Explorer", new List<Shortcut>
            {
                new("F2", "Datei oder Ordner umbenennen", "Rename file or folder", "name ändern"),
                new("Ctrl+Shift+N", "Neuer Ordner", "New folder", "erstellen anlegen create"),
                new("Del", "In den Papierkorb verschieben", "Move to the Recycle Bin", "löschen entfernen delete remove"),
                new("Shift+Del", "Endgültig löschen, ohne Papierkorb", "Delete permanently, without the Recycle Bin", "entfernen dauerhaft remove"),
                new("Alt+Enter", "Eigenschaften anzeigen", "Show properties", "größe details info datei"),
                new("Alt+Up", "Eine Ordnerebene nach oben", "Up one folder level", "übergeordnet zurück pfeil arrow"),
                new("F5", "Aktualisieren", "Refresh", "neu laden reload"),
            }),
            new("\uE774", "Browser und Tabs", "Browser and tabs", new List<Shortcut>
            {
                new("Ctrl+T", "Neuer Tab", "New tab", "registerkarte öffnen internet"),
                new("Ctrl+W", "Tab schließen", "Close tab", "registerkarte beenden"),
                new("Ctrl+Shift+T", "Geschlossenen Tab wieder öffnen", "Reopen closed tab", "wiederherstellen registerkarte zurückholen restore"),
                new("Ctrl+Tab", "Zum nächsten Tab wechseln", "Switch to the next tab", "registerkarte umschalten"),
                new("Ctrl+L", "In die Adressleiste springen", "Go to the address bar", "url webseite link adresse eingeben"),
                new("Alt+Left / Right", "Zurück oder vor", "Back or forward", "seite navigieren pfeil arrow"),
                new("Ctrl+Plus / Minus", "Ansicht vergrößern oder verkleinern", "Zoom in or out", "zoom größer kleiner schrift"),
                new("Ctrl+0", "Normale Größe wiederherstellen", "Reset zoom", "zoom 100 prozent zurücksetzen"),
                new("Ctrl+Shift+N", "Privates Fenster (Edge, Chrome)", "Private window (Edge, Chrome)", "inkognito incognito inprivate anonym"),
                new("Ctrl+H", "Verlauf", "History", "besuchte seiten chronik"),
                new("Ctrl+J", "Downloads", "Downloads", "heruntergeladen dateien"),
            }),
            new("\uE8A9", "Virtuelle Desktops", "Virtual desktops", new List<Shortcut>
            {
                new("Win+Ctrl+D", "Neuer virtueller Desktop", "New virtual desktop", "arbeitsfläche erstellen anlegen create"),
                new("Win+Ctrl+Left / Right", "Virtuellen Desktop wechseln", "Switch virtual desktop", "arbeitsfläche umschalten pfeil arrow"),
                new("Win+Ctrl+F4", "Virtuellen Desktop schließen", "Close virtual desktop", "arbeitsfläche entfernen beenden"),
            }),
            new("\uE776", "Barrierefreiheit", "Accessibility", new List<Shortcut>
            {
                new("Win+Plus / Minus", "Bildschirmlupe vergrößern oder verkleinern", "Magnifier: zoom in or out", "zoom größer sehen magnifier"),
                new("Win+Esc", "Bildschirmlupe beenden", "Close Magnifier", "zoom aus magnifier"),
                new("Win+U", "Einstellungen für Barrierefreiheit", "Accessibility settings", "bedienungshilfen erleichterte bedienung hilfe"),
                new("Win+Ctrl+O", "Bildschirmtastatur", "On-screen keyboard", "tastatur virtuell keyboard"),
                new("Win+Ctrl+Enter", "Sprachausgabe ein und aus", "Narrator on and off", "vorlesen screenreader blind"),
            }),
        };

        private static readonly Dictionary<string, (string German, string English)> KeyNames = new()
        {
            ["Ctrl"] = ("Strg", "Ctrl"),
            ["Shift"] = ("Umschalt", "Shift"),
            ["Del"] = ("Entf", "Del"),
            ["Home"] = ("Pos1", "Home"),
            ["End"] = ("Ende", "End"),
            ["PrtScn"] = ("Druck", "PrtScn"),
            ["Space"] = ("Leertaste", "Space"),
            ["Backspace"] = ("Rücktaste", "Backspace"),
            ["Left"] = ("←", "←"),
            ["Right"] = ("→", "→"),
            ["Up"] = ("↑", "↑"),
            ["Down"] = ("↓", "↓"),
            ["Plus"] = ("Plus", "Plus"),
            ["Minus"] = ("Minus", "Minus"),
            ["."] = ("Punkt", "Period"),
            [","] = ("Komma", "Comma"),
        };

        public static string KeyName(string key) =>
            KeyNames.TryGetValue(key, out var name) ? (Loc.IsGerman ? name.German : name.English) : key;

        /// <summary>Kleingeschriebene Wörter ohne Umlaute; "ä", "ae" und "a" gelten bei der Suche als gleich.</summary>
        public static string[] Words(string text)
        {
            var plain = new StringBuilder(text.Length);
            foreach (char c in text.ToLowerInvariant().Replace("ß", "ss").Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                plain.Append(char.IsLetterOrDigit(c) ? c : ' ');
            }
            return plain.ToString().Replace("ae", "a").Replace("oe", "o").Replace("ue", "u")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        }
    }
}
