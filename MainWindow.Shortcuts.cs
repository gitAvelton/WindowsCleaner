using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace WindowsCleaner
{
    /// <summary>Seite "Shortcuts": Übersicht der Windows-Tastenkürzel mit Suche nach Text oder gedrückten Tasten.</summary>
    public sealed partial class MainWindow
    {
        private sealed record ShortcutRow(Shortcut Shortcut, FrameworkElement Element);

        /// <summary>Karte eines Themas; IsOpen ist die Wahl des Nutzers und bleibt während einer Suche erhalten.</summary>
        private sealed class ShortcutCard
        {
            public required ShortcutGroup Group { get; init; }
            public required FrameworkElement Card { get; init; }
            public required Button Header { get; init; }
            public required StackPanel Rows { get; init; }
            public required RotateTransform Chevron { get; init; }
            public List<ShortcutRow> Items { get; } = new();
            public bool IsOpen { get; set; } = true;
        }

        private readonly List<ShortcutCard> _shortcutCards = new();
        private KeyRecorder? _keyRecorder;
        private IReadOnlyList<string> _recordedKeys = Array.Empty<string>();

        private void BuildShortcutsPage()
        {
            if (_shortcutCards.Count > 0) return;
            foreach (var group in ShortcutCatalog.Groups)
            {
                var card = BuildShortcutGroup(group);
                _shortcutCards.Add(card);
                ShortcutsPanel.Children.Add(card.Card);
            }
            // Fenster verlassen: Tasten sofort wieder freigeben
            Activated += (_, e) =>
            {
                if (e.WindowActivationState == WindowActivationState.Deactivated)
                    StopKeyRecording();
            };
            Closed += (_, _) => _keyRecorder?.Dispose();
        }

        // ------------------------------------------------------------------
        // Suche
        // ------------------------------------------------------------------

        private void ShortcutSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterShortcuts();

        private void ShortcutClear_Click(object sender, RoutedEventArgs e)
        {
            if (_keyRecorder != null)
            {
                _recordedKeys = Array.Empty<string>();
                ShowRecordedKeys();
                FilterShortcuts();
                return;
            }
            ShortcutSearchBox.Text = "";
            ShortcutSearchBox.Focus(FocusState.Programmatic);
        }

        private void FilterShortcuts()
        {
            bool recording = _keyRecorder != null;
            string[] query = recording ? Array.Empty<string>() : ShortcutCatalog.Words(ShortcutSearchBox.Text);
            bool filtering = query.Length > 0 || (recording && _recordedKeys.Count > 0);
            ShortcutClearButton.Visibility = recording ? (_recordedKeys.Count > 0 ? Visibility.Visible : Visibility.Collapsed)
                : ShortcutSearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            bool any = false;
            foreach (var card in _shortcutCards)
            {
                bool cardVisible = false;
                foreach (var (shortcut, element) in card.Items)
                {
                    bool visible = !filtering ||
                        (recording ? shortcut.ContainsKeys(_recordedKeys) : shortcut.Matches(query, card.Group));
                    element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                    cardVisible |= visible;
                }
                card.Card.Visibility = cardVisible ? Visibility.Visible : Visibility.Collapsed;
                // Treffer immer zeigen, auch in zugeklappten Themen
                ShowShortcutRows(card, card.IsOpen || filtering, fade: false);
                any |= cardVisible;
            }
            ShortcutsNoMatch.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            if (filtering)
                ShortcutsScroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        // ------------------------------------------------------------------
        // Tasten drücken statt tippen
        // ------------------------------------------------------------------

        private void ShortcutRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_keyRecorder != null)
                StopKeyRecording();
            else
                StartKeyRecording();
        }

        private void StartKeyRecording()
        {
            var recorder = new KeyRecorder();
            // Den Rückruf kurz halten: Windows wartet auf ihn, bevor die nächste Taste kommt.
            recorder.CombinationChanged += keys => DispatcherQueue.TryEnqueue(() =>
            {
                if (_keyRecorder == null) return;
                _recordedKeys = keys;
                ShowRecordedKeys();
                FilterShortcuts();
            });
            if (!recorder.Start())
            {
                recorder.Dispose();
                ShowToast(Loc.Get("Shortcuts_RecordFailed"), showRestart: false);
                return;
            }
            _keyRecorder = recorder;
            _recordedKeys = Array.Empty<string>();
            UpdateRecordingUi();
        }

        private void StopKeyRecording()
        {
            if (_keyRecorder == null) return;
            _keyRecorder.Dispose();
            _keyRecorder = null;
            _recordedKeys = Array.Empty<string>();
            UpdateRecordingUi();
        }

        private void UpdateRecordingUi()
        {
            bool recording = _keyRecorder != null;
            ShortcutSearchBox.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
            ShortcutRecordPanel.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
            ShortcutRecordText.Text = Loc.Get(recording ? "Shortcuts_RecordStop" : "Shortcuts_Record");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ShortcutRecordButton, ShortcutRecordText.Text);
            ShortcutRecordButton.Style = recording ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
            ShowRecordedKeys();
            FilterShortcuts();
        }

        private void ShowRecordedKeys()
        {
            bool any = _recordedKeys.Count > 0;
            ShortcutRecordHint.Text = Loc.Get("Shortcuts_RecordHint");
            ShortcutRecordHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            ShortcutRecordKeys.Child = any ? BuildKeyCap(_recordedKeys) : null;
        }

        // ------------------------------------------------------------------
        // Aufbau
        // ------------------------------------------------------------------

        private ShortcutCard BuildShortcutGroup(ShortcutGroup group)
        {
            var header = new Grid { ColumnSpacing = 14 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new FontIcon { Glyph = group.Glyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
            var title = new TextBlock { Text = group.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
            var rotation = new RotateTransform { Angle = 180 };
            var chevron = new FontIcon
            {
                Glyph = "\uE70D",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = rotation
            };
            Grid.SetColumn(chevron, 2);
            header.Children.Add(chevron);

            // Die ganze Kopfzeile klappt auf und zu, wie bei den Anpassungen
            var button = new Button
            {
                Content = header,
                MinHeight = 52,
                Padding = new Thickness(16, 12, 20, 12),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = _transparentBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8, 8, 0, 0)
            };
            AutomationProperties.SetName(button, group.Title);

            var rows = new StackPanel();
            var content = new StackPanel();
            content.Children.Add(button);
            content.Children.Add(rows);
            var card = new ShortcutCard
            {
                Group = group,
                Header = button,
                Rows = rows,
                Chevron = rotation,
                Card = new Border
                {
                    Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    CornerRadius = new CornerRadius(8),
                    Child = content
                }
            };
            button.Click += (_, _) =>
            {
                card.IsOpen = rows.Visibility != Visibility.Visible;
                ShowShortcutRows(card, card.IsOpen, fade: true);
            };
            foreach (var shortcut in group.Items)
            {
                var row = BuildShortcutRow(shortcut);
                rows.Children.Add(row);
                card.Items.Add(new ShortcutRow(shortcut, row));
            }
            return card;
        }

        private void ShowShortcutRows(ShortcutCard card, bool open, bool fade)
        {
            if (fade)
                ShowWithFade(card.Rows, open);
            else
                card.Rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            card.Chevron.Angle = open ? 180 : 0;
            card.Header.CornerRadius = open ? new CornerRadius(8, 8, 0, 0) : new CornerRadius(8);
        }

        private FrameworkElement BuildShortcutRow(Shortcut shortcut)
        {
            var row = new Grid
            {
                MinHeight = 42,
                Padding = new Thickness(16, 6, 16, 6),
                ColumnSpacing = 14,
                BorderBrush = ThemeBrush("DividerStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(BuildKeyCap(shortcut.Keys.Split('+')));

            var text = new TextBlock { Text = shortcut.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            string spoken = string.Join(" + ", shortcut.Keys.Split('+').Select(k => k == "Win" ? "Windows" : KeyLabel(k)));
            AutomationProperties.SetName(row, $"{spoken}: {shortcut.Text}");
            return row;
        }

        private static string KeyLabel(string part) =>
            string.Join(" / ", part.Split(" / ").Select(ShortcutCatalog.KeyName));

        /// <summary>Ein Feld ohne Rand mit runden Ecken für das ganze Kürzel.</summary>
        private Border BuildKeyCap(IEnumerable<string> parts)
        {
            var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (string part in parts)
            {
                if (keys.Children.Count > 0)
                    keys.Children.Add(KeyText("+", ThemeBrush("TextFillColorSecondaryBrush")));
                keys.Children.Add(part == "Win" ? WindowsLogo() : KeyText(KeyLabel(part), ThemeBrush("TextFillColorPrimaryBrush")));
            }
            return new Border
            {
                Background = ThemeBrush("SubtleFillColorSecondaryBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 5, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = keys
            };
        }

        private static TextBlock KeyText(string text, Brush brush) => new()
        {
            Text = text,
            FontSize = 13,
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center
        };

        /// <summary>Windows-Logo wie auf der Taste: vier Quadrate.</summary>
        private FrameworkElement WindowsLogo()
        {
            var logo = (Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load(
                "<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"13\" Height=\"13\" " +
                "Data=\"M0,0 H6 V6 H0 Z M7,0 H13 V6 H7 Z M0,7 H6 V13 H0 Z M7,7 H13 V13 H7 Z\"/>");
            logo.Fill = ThemeBrush("TextFillColorPrimaryBrush");
            logo.VerticalAlignment = VerticalAlignment.Center;
            logo.Margin = new Thickness(0, 1, 0, 0);
            return logo;
        }
    }
}
