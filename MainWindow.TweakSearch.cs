using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WindowsCleaner
{
    /// <summary>Suche und Filter "Nur geänderte" auf der Seite "Anpassungen".</summary>
    public sealed partial class MainWindow
    {
        /// <summary>Karte einer Gruppe; IsOpen ist die Wahl des Nutzers und bleibt während einer Suche erhalten.</summary>
        private sealed class TweakCard
        {
            public required string Group { get; init; }
            public required FrameworkElement Card { get; init; }
            public required Button Header { get; init; }
            public required StackPanel Rows { get; init; }
            public required RotateTransform Chevron { get; init; }
            public bool IsOpen { get; set; } = true;
        }

        /// <summary>Teile einer Zeile, die sich nach dem Aufbau noch ändern können.</summary>
        private sealed record TweakRowParts(FrameworkElement Row, TextBlock Title, TextBlock Reason, TextBlock Info, Border InfoIcon);

        private readonly List<TweakCard> _tweakCards = new();
        private readonly Dictionary<string, TweakRowParts> _tweakRows = new();

        // Zusätzliche Suchwörter, Deutsch und Englisch
        private static readonly Dictionary<string, string> TweakTags = new()
        {
            ["ThisPc"] = "Computer Arbeitsplatz Symbol Icon This PC",
            ["RecycleBin"] = "Mülleimer Symbol Icon Trash",
            ["ShortcutArrow"] = "Pfeil Verknüpfung Symbol Overlay Shortcut arrow",
            ["ShowDesktop"] = "Ecke Peek Show desktop corner",
            ["Shake"] = "Aero Shake minimieren Fenster Titelleiste",
            ["ClassicContextMenu"] = "Rechtsklick Kontextmenü Windows 10 weitere Optionen Right click context menu",
            ["FileExtensions"] = "Dateiendung Endung Dateityp exe txt Extension",
            ["HiddenFiles"] = "versteckt unsichtbar Dateien Ordner AppData Hidden",
            ["RecycleBinNav"] = "Mülleimer Seitenleiste Navigationsbereich Sidebar",
            ["HomeNav"] = "Home Start Seitenleiste Schnellzugriff Sidebar",
            ["GalleryNav"] = "Gallery Bilder Fotos Seitenleiste Sidebar",
            ["OneDriveNav"] = "Cloud Seitenleiste Sidebar",
            ["Checkboxes"] = "Häkchen Auswahl Checkbox",
            ["CompactView"] = "Abstand Zeilen eng Spacing",
            ["ExplorerStart"] = "Startordner Win E Downloads Dieser PC Startseite öffnen Open",
            [TaskbarPositionId] = "oben unten links rechts verschieben Rand Kante Taskbar position top bottom left right move",
            ["TaskbarLeft"] = "links oben Mitte zentriert Startknopf Ausrichtung Align left top center",
            ["TaskViewButton"] = "Task View virtuelle Desktops Symbol",
            ["ClockSeconds"] = "Uhr Zeit Sekunden Clock seconds",
            ["EndTask"] = "Programm beenden schließen Task Manager End task kill",
            ["WebSearch"] = "Bing Internet Suche Search web",
            ["StartRecommendations"] = "Werbung Vorschläge Empfohlen Recommended ads",
            ["RecentFiles"] = "Verlauf Dokumente Recent files",
            ["HibernateMenu"] = "Hibernate Energie herunterfahren Power",
            ["ClipboardHistory"] = "Kopieren Einfügen Win V Clipboard paste",
            ["PrintScreen"] = "Bildschirmfoto Snipping Tool Druck Print screen",
            ["NumLock"] = "Ziffernblock Nummernblock Tastatur Keyboard",
            ["MouseAcceleration"] = "Zeiger Maus Präzision Spiele Mouse pointer precision gaming",
            ["GameDvr"] = "Xbox Game Bar Aufnahme Spiele Gaming recording",
            ["AdvertisingId"] = "Werbung Tracking Privacy ads",
            ["WindowsTips"] = "Hinweise Werbung Benachrichtigungen Tips suggestions",
        };

        private void TweakSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterTweaks();
        private void TweakChanged_Click(object sender, RoutedEventArgs e) => FilterTweaks();

        private void TweakClear_Click(object sender, RoutedEventArgs e)
        {
            TweakSearchBox.Text = "";
            TweakSearchBox.Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// Zeigt nur passende Zeilen. "Nur geänderte" wird beim Einschalten, Suchen und Öffnen der Seite bestimmt:
        /// Wer dort einen Schalter zurückstellt, behält die Zeile vor sich und kann es gleich rückgängig machen.
        /// </summary>
        private void FilterTweaks()
        {
            if (!_tweaksBuilt) return;
            string[] query = ShortcutCatalog.Words(TweakSearchBox.Text);
            bool onlyChanged = TweakChangedButton.IsChecked == true;
            bool filtering = query.Length > 0 || onlyChanged;
            TweakClearButton.Visibility = TweakSearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var changed = onlyChanged ? ChangedTweaks() : new HashSet<string>();

            bool any = false;
            foreach (var card in _tweakCards)
            {
                bool cardVisible = false;
                string group = Loc.Get($"TweakGroup_{card.Group}");
                foreach (var (id, parts) in _tweakRows)
                {
                    if (!card.Rows.Children.Contains(parts.Row)) continue;
                    bool visible = (!onlyChanged || changed.Contains(id)) && MatchesTweak(query, $"{parts.Title.Text} {group} {card.Group} {TweakTags.GetValueOrDefault(id)}");
                    parts.Row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                    cardVisible |= visible;
                }
                card.Card.Visibility = cardVisible ? Visibility.Visible : Visibility.Collapsed;
                ShowTweakRows(card, card.IsOpen || filtering, fade: false);   // Treffer auch in zugeklappten Gruppen zeigen
                any |= cardVisible;
            }
            TweaksNoMatch.Text = Loc.Get(onlyChanged && query.Length == 0 ? "Tweaks_NothingChanged" : "Tweaks_None");
            TweaksNoMatch.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            if (filtering)
                TweaksPage.ChangeView(null, 0, null, disableAnimation: true);
        }

        /// <summary>Kurze Eingaben gelten nur am Wortanfang, sonst passt fast alles.</summary>
        private static bool MatchesTweak(string[] query, string text)
        {
            if (query.Length == 0) return true;
            string[] words = ShortcutCatalog.Words(text);
            return query.All(q => words.Any(w => q.Length < 3 ? w.StartsWith(q, StringComparison.Ordinal) : w.Contains(q, StringComparison.Ordinal)));
        }

        /// <summary>Alles, was gerade vom Windows-Standard abweicht.</summary>
        private static HashSet<string> ChangedTweaks()
        {
            var changed = TweakService.Toggles.Where(t => SafeGet(t) != t.Default).Select(t => t.Id).ToHashSet();
            if (TweakService.ExplorerStart.Get() != TweakService.ExplorerStart.Default) changed.Add(TweakService.ExplorerStart.Id);
            if (TaskbarPosition.Get() != TaskbarEdge.Bottom) changed.Add(TaskbarPositionId);
            return changed;
        }

        private void ShowTweakRows(TweakCard card, bool open, bool fade)
        {
            if (fade) ShowWithFade(card.Rows, open);
            else card.Rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            card.Chevron.Angle = open ? 180 : 0;
            card.Header.CornerRadius = open ? new CornerRadius(8, 8, 0, 0) : new CornerRadius(8);
        }

        // ------------------------------------------------------------------
        // Beschriftungen, die vom Zustand abhängen
        // ------------------------------------------------------------------

        /// <summary>Steht die Taskleiste links oder rechts, bedeutet derselbe Schalter "oben ausrichten".</summary>
        private string TweakTextId(string id) =>
            id == "TaskbarLeft" && TaskbarPosition.IsVertical(_edge) ? "TaskbarTop" : id;

        private void UpdateAlignmentTexts()
        {
            const string id = "TaskbarLeft";
            if (!_tweakRows.TryGetValue(id, out var parts)) return;
            string title = Loc.Get($"Tweak_{TweakTextId(id)}"), info = Loc.Get($"Tweak_{TweakTextId(id)}_Info");
            SetTextWithFade(parts.Title, title);
            parts.Info.Text = info;
            AutomationProperties.SetName(parts.InfoIcon, info);
            if (_tweakSwitches.TryGetValue(id, out var toggle)) AutomationProperties.SetName(toggle, title);
        }

        /// <summary>Schalter ohne Wirkung ausgrauen und den Grund nennen; fällt er weg, geht der Schalter wieder.</summary>
        private void ShowTweakReason(string id, string? reasonKey)
        {
            if (!_tweakRows.TryGetValue(id, out var parts) || !_tweakSwitches.TryGetValue(id, out var toggle)) return;
            string reason = reasonKey == null ? "" : Loc.Get(reasonKey);
            if (parts.Reason.Text == reason) return;
            parts.Reason.Text = reason;
            parts.Reason.Visibility = reasonKey == null ? Visibility.Collapsed : Visibility.Visible;
            toggle.IsEnabled = reasonKey == null;
            AutomationProperties.SetHelpText(toggle, reason);
        }
    }
}
