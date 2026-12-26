using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace WindowsCleaner
{
    /// <summary>Neuerungen: Übersicht aller Versionen in den Einstellungen und einmaliges Fenster nach einem Update.</summary>
    public sealed partial class MainWindow
    {
        private const string ShowNewsArgument = "--show-news";   // Fenster zum Ansehen immer zeigen
        private bool _newsChecked;

        /// <summary>Beim ersten Öffnen der Einstellungen: je Version eine Karte wie bei den Anpassungen, die neueste zuerst.</summary>
        private void BuildReleaseNotes()
        {
            if (NewestReleaseNote.Child != null) return;
            Version current = ReleaseNotes.Normalize(GitHubUpdater.GetCurrentVersion());
            foreach (var note in ReleaseNotes.Load())
            {
                var card = BuildReleaseNoteCard(note, note.Version == current);
                // Die neueste liegt mit auf dem Feld der Überschrift, die älteren stehen darunter.
                if (NewestReleaseNote.Child == null)
                    NewestReleaseNote.Child = card;
                else
                    ReleaseNotesPanel.Children.Add(card);
            }
        }

        private FrameworkElement BuildReleaseNoteCard(ReleaseNote note, bool installed)
        {
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });   // Platz für den GitHub-Knopf
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string title = Loc.Format("Settings_Version", DisplayVersion(note.Version));
            var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            titleRow.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            if (installed)
                titleRow.Children.Add(new Border
                {
                    Background = ThemeBrush("SubtleFillColorSecondaryBrush"),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 1, 9, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = Loc.Get("News_Installed"), FontSize = 12 }
                });
            titles.Children.Add(titleRow);
            titles.Children.Add(new TextBlock { Text = note.Summary, FontSize = 12, Foreground = GrayBrush, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(titles, 1);
            header.Children.Add(titles);

            var info = new TextBlock { Text = note.Date?.ToString("d", UiFormat) ?? "", FontSize = 12, Foreground = GrayBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(info, 2);
            header.Children.Add(info);

            var rotation = new RotateTransform();
            var chevron = new FontIcon
            {
                Glyph = "\uE70D",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = rotation
            };
            Grid.SetColumn(chevron, 3);
            header.Children.Add(chevron);

            // Die ganze Kopfzeile klappt auf und zu
            var button = new Button
            {
                Content = header,
                Padding = new Thickness(10, 12, 20, 12),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = _transparentBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8)
            };
            AutomationProperties.SetName(button, title);
            AutomationProperties.SetAutomationId(button, $"News{note.Version.Major}_{note.Version.Minor}");

            var details = new Border
            {
                Padding = new Thickness(16, 14, 20, 16),
                BorderBrush = ThemeBrush("DividerStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = BuildReleaseNoteView(note)
            };
            button.Click += (_, _) =>
            {
                bool open = details.Visibility != Visibility.Visible;
                ShowWithFade(details, open);
                rotation.Angle = open ? 180 : 0;
                button.CornerRadius = open ? new CornerRadius(8, 8, 0, 0) : new CornerRadius(8);
            };

            // Liegt über der Kopfzeile und behält seine eigene Funktion
            var github = new Button
            {
                Content = new Viewbox { Width = 18, Height = 18, Child = new PathIcon { Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), Application.Current.Resources["GitHubMark"]) } },
                Width = 34,
                Height = 34,
                Padding = new Thickness(0),
                Margin = new Thickness(10, 0, 0, 0),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            string githubText = Loc.Format("News_GitHub", DisplayVersion(note.Version));
            ToolTipService.SetToolTip(github, githubText);
            AutomationProperties.SetName(github, githubText);
            github.Click += (_, _) => OpenUrl($"https://github.com/gitAvelton/WindowsCleaner/releases/tag/v{DisplayVersion(note.Version)}");

            var head = new Grid();
            head.Children.Add(button);
            head.Children.Add(github);
            var content = new StackPanel();
            content.Children.Add(head);
            content.Children.Add(details);
            return new Border
            {
                Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
                CornerRadius = new CornerRadius(8),
                Child = content
            };
        }

        private StackPanel BuildReleaseNoteView(ReleaseNote note)
        {
            var root = new StackPanel { Spacing = 16 };
            foreach (var section in note.Sections)
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                head.Children.Add(new FontIcon { Glyph = section.Glyph, FontSize = 16, Foreground = AccentBrush, VerticalAlignment = VerticalAlignment.Center });
                head.Children.Add(new TextBlock { Text = section.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                var block = new StackPanel { Spacing = 6 };
                block.Children.Add(head);
                foreach (var item in section.Items)
                {
                    var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(26, 0, 0, 0) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.Children.Add(new TextBlock { Text = "•", FontSize = 13, Foreground = GrayBrush });
                    var text = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = PrimaryBrush };
                    if (item.Lead != null)
                        text.Inlines.Add(new Run { Text = item.Lead + " ", FontWeight = FontWeights.SemiBold });
                    text.Inlines.Add(new Run { Text = item.Text });
                    Grid.SetColumn(text, 1);
                    row.Children.Add(text);
                    block.Children.Add(row);
                }
                root.Children.Add(block);
            }
            return root;
        }

        /// <summary>Beim ersten Start nach einem Update einmal zusammenfassen, was neu ist.</summary>
        private async Task ShowNewsAfterUpdateAsync()
        {
            if (_newsChecked) return;
            _newsChecked = true;
            List<ReleaseNote> notes;
            try
            {
                notes = ReleaseNotes.TakeUnseen();
                if (notes.Count == 0 && Environment.GetCommandLineArgs().Contains(ShowNewsArgument))
                    notes = ReleaseNotes.Load().Take(1).ToList();
            }
            catch (Exception ex)
            {
                App.LogError("Neuerungen", ex);
                return;
            }
            if (notes.Count == 0) return;

            await Task.Delay(600);   // erst das Fenster zeigen
            var content = new StackPanel { Spacing = 20, Padding = new Thickness(0, 0, 14, 0) };
            foreach (var note in notes)
            {
                if (note != notes[0])   // die neueste steht schon im Titel
                    content.Children.Add(new TextBlock
                    {
                        Text = Loc.Format("Settings_Version", DisplayVersion(note.Version)),
                        FontSize = 16,
                        FontWeight = FontWeights.SemiBold
                    });
                content.Children.Add(BuildReleaseNoteView(note));
            }
            const double moreHeight = 34;
            var viewer = new ScrollViewer { MaxHeight = GetDialogContentMaxHeight() - moreHeight, Content = content };
            // Zeigt, dass es weiter unten weitergeht; ein Klick blättert eine Ansicht weiter.
            var more = new Button
            {
                Content = new FontIcon { Glyph = "\uE70D", FontSize = 12 },
                Width = 44, Height = 26, Padding = new Thickness(0), CornerRadius = new CornerRadius(13),
                Margin = new Thickness(0, moreHeight - 26, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            AutomationProperties.SetName(more, Loc.Get("News_More"));
            more.Click += (_, _) => viewer.ChangeView(null, viewer.VerticalOffset + viewer.ViewportHeight * 0.85, null);
            void UpdateMore()
            {
                // Am Ende nur ausblenden, nicht entfernen: sonst springt die Höhe des Fensters.
                bool left = viewer.ScrollableHeight - viewer.VerticalOffset > 4;
                more.Visibility = viewer.ScrollableHeight > 4 ? Visibility.Visible : Visibility.Collapsed;
                more.Opacity = left ? 1 : 0;
                more.IsHitTestVisible = more.IsTabStop = left;
            }
            viewer.ViewChanged += (_, _) => UpdateMore();
            viewer.SizeChanged += (_, _) => UpdateMore();
            content.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdateMore);
            var body = new StackPanel();
            body.Children.Add(viewer);
            body.Children.Add(more);

            // Fenster während der Anzeige vergrößert oder verkleinert: Höhe mitziehen.
            var page = (FrameworkElement)Content;
            void FitHeight(object sender, SizeChangedEventArgs e) => viewer.MaxHeight = GetDialogContentMaxHeight() - moreHeight;
            page.SizeChanged += FitHeight;
            var dialog = new ContentDialog
            {
                Title = Loc.Format("News_Title", DisplayVersion(notes[0].Version)),
                Content = body,
                CloseButtonText = Loc.Get("News_Close"),
                DefaultButton = ContentDialogButton.Close
            };
            dialog.Resources["ContentDialogMaxWidth"] = 620.0;
            dialog.Resources["ContentDialogMaxHeight"] = 4000.0;   // die Höhe begrenzt schon der Inhalt
            try { await ShowDialogAsync(dialog); }
            finally { page.SizeChanged -= FitHeight; }
        }
    }
}
