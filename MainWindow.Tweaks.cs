using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

namespace WindowsCleaner
{
    /// <summary>Seite "Anpassungen": kleine Windows-Einstellungen mit einem Klick.</summary>
    public sealed partial class MainWindow
    {
        private bool _tweaksBuilt;
        private bool _tweaksUpdating;
        private InfoBar? _tweaksHint;
        private readonly Dictionary<string, ToggleSwitch> _tweakSwitches = new();
        private ComboBox? _explorerStartCombo;

        private static readonly Dictionary<string, string> GroupGlyphs = new()
        {
            [TweakService.GroupDesktop] = "",
            [TweakService.GroupExplorer] = "",
            [TweakService.GroupTaskbar] = "",
            [TweakService.GroupStart] = "\uE8FC",
            [TweakService.GroupSystem] = "",
            [TweakService.GroupPrivacy] = "",
        };

        private void RefreshTweaks()
        {
            if (!_tweaksBuilt)
            {
                BuildTweaksPage();
                _tweaksBuilt = true;
            }
            SyncTweakStates();
            FilterTweaks();
            UpdateRestartHints();
            StartTweakWatch();
            _ = RequestTweakAdminAsync();
        }

        private bool _tweakAdminAsked;

        /// <summary>Beim ersten Öffnen der Seite einmal nach Adminrechten fragen, damit es später keine weiteren Abfragen gibt.</summary>
        private async Task RequestTweakAdminAsync()
        {
            if (_tweakAdminAsked || CleanerService.IsElevated()) return;
            _tweakAdminAsked = true;
            await Task.Delay(250);   // erst die Seite zeigen, dann die Windows-Abfrage
            var outcome = await Task.Run(TweakAdminSession.Start);
            if (outcome != TweakService.ApplyOutcome.Done)
                ShowToast(Loc.Get("Tweaks_AdminDeclined"), showRestart: false);
        }

        // ------------------------------------------------------------------
        // Schalter folgen dem echten Zustand, auch wenn Windows oder ein anderes Programm ihn ändert
        // ------------------------------------------------------------------
        private DispatcherTimer? _tweakWatch;
        private bool _tweakWatchReading;
        private int _tweaksApplying;   // > 0: Änderung läuft gerade
        private int _tweaksVersion;    // zählt Änderungen durch den Nutzer

        private void StartTweakWatch()
        {
            if (_tweakWatch == null)
            {
                _tweakWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _tweakWatch.Tick += async (_, _) => await FollowTweakStatesAsync();
            }
            _tweakWatch.Start();
        }

        private async Task FollowTweakStatesAsync()
        {
            if (_currentPage != "Tweaks")
            {
                _tweakWatch?.Stop();   // startet beim nächsten Öffnen der Seite wieder
                return;
            }
            if (_tweakWatchReading || _tweaksApplying > 0) return;

            _tweakWatchReading = true;
            try
            {
                int version = _tweaksVersion;
                var (states, reasons, start, edge) = await Task.Run(() =>
                    (TweakService.Toggles.ToDictionary(t => t.Id, SafeGet), TweakService.Toggles.ToDictionary(t => t.Id, t => t.NoEffect?.Invoke()),
                        TweakService.ExplorerStart.Get(), TaskbarPosition.Get()));
                // Hat der Nutzer inzwischen selbst geschaltet, gilt sein Klick.
                if (version != _tweaksVersion || _tweaksApplying > 0) return;

                _tweaksUpdating = true;
                try
                {
                    foreach (var (id, on) in states)
                        if (_tweakSwitches.TryGetValue(id, out var toggle) && toggle.IsOn != on)
                            toggle.IsOn = on;
                    foreach (var (id, reason) in reasons)
                        ShowTweakReason(id, reason);
                    if (edge != _edge) ShowEdge(edge, animate: true);
                    if (_explorerStartCombo is { IsDropDownOpen: false } combo && (combo.SelectedItem as ComboBoxItem)?.Tag as string != start)
                        FillExplorerStartCombo();
                }
                finally
                {
                    _tweaksUpdating = false;
                }
            }
            catch (Exception ex)
            {
                App.LogError("Anpassungen abgleichen", ex);
            }
            finally
            {
                _tweakWatchReading = false;
            }
        }

        /// <summary>Schalter auf den aktuellen Stand der Registry bringen.</summary>
        private void SyncTweakStates()
        {
            _tweaksUpdating = true;
            try
            {
                foreach (var tweak in TweakService.Toggles)
                {
                    if (!_tweakSwitches.TryGetValue(tweak.Id, out var toggle)) continue;
                    bool on;
                    try { on = tweak.Get(); } catch { on = tweak.Default; }
                    toggle.IsOn = on;
                    ShowTweakReason(tweak.Id, tweak.NoEffect?.Invoke());
                }
                ShowEdge(TaskbarPosition.Get(), animate: false);

                if (_explorerStartCombo != null)
                {
                    FillExplorerStartCombo();
                }
            }
            finally
            {
                _tweaksUpdating = false;
            }
        }

        private void BuildTweaksPage()
        {
            TweaksPanel.Children.Clear();

            _tweaksHint = BuildRestartInfoBar();
            TweaksPanel.Children.Add(_tweaksHint);

            foreach (string group in TweakService.Groups)
                TweaksPanel.Children.Add(BuildTweakGroup(group));
        }

        private FrameworkElement BuildTweakGroup(string group)
        {
            var card = new Grid
            {
                Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
                CornerRadius = new CornerRadius(8)
            };
            card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // --- Kopfzeile: Die ganze Fläche ist ein Button (auf-/zuklappen, wie in den Windows-
            // Einstellungen). "Standard" liegt darüber und behält seine eigene Funktion. ---
            var header = new Grid { ColumnSpacing = 14 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            header.Children.Add(new FontIcon { Glyph = GroupGlyphs[group], FontSize = 20, VerticalAlignment = VerticalAlignment.Center });

            var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = Loc.Get($"TweakGroup_{group}"), FontSize = 14, FontWeight = FontWeights.SemiBold });
            titles.Children.Add(new TextBlock
            {
                Text = Loc.Get($"TweakGroup_{group}_Desc"),
                FontSize = 12,
                Foreground = GrayBrush,
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(titles, 1);
            header.Children.Add(titles);

            var reset = new Button
            {
                Content = Loc.Get("Tweaks_Reset"),
                FontSize = 12,
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(reset, Loc.Get("Tweaks_ResetTip"));
            reset.Click += async (_, _) => await ResetTweakGroupAsync(group);
            reset.HorizontalAlignment = HorizontalAlignment.Right;
            reset.Margin = new Thickness(0, 0, 50, 0);
            // Platz für "Standard" in der Kopfzeile freihalten
            reset.SizeChanged += (_, e) => header.ColumnDefinitions[2].Width = new GridLength(e.NewSize.Width);

            var chevronRotation = new RotateTransform { Angle = 180 };
            var chevron = new FontIcon
            {
                Glyph = "",
                FontSize = 12,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = chevronRotation
            };
            chevron.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chevron, 3);
            header.Children.Add(chevron);
            var collapse = new Button
            {
                Content = header,
                Padding = new Thickness(16, 12, 20, 12),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8, 8, 0, 0)
            };
            AutomationProperties.SetName(collapse, Loc.Get($"TweakGroup_{group}"));
            card.Children.Add(collapse);
            card.Children.Add(reset);
            // --- Zeilen ---
            var rows = new StackPanel();
            Grid.SetRow(rows, 1);
            card.Children.Add(rows);
            var parts = new TweakCard { Group = group, Card = card, Header = collapse, Rows = rows, Chevron = chevronRotation };
            _tweakCards.Add(parts);
            collapse.Click += (_, _) =>
            {
                parts.IsOpen = rows.Visibility != Visibility.Visible;
                ShowTweakRows(parts, parts.IsOpen, fade: true);
            };
            foreach (var tweak in TweakService.Toggles.Where(t => t.Group == group))
            {
                if (tweak.Available != null && !SafeAvailable(tweak.Available)) continue;
                if (tweak.Id == "TaskbarLeft" && TaskbarPosition.Supported)
                    rows.Children.Add(BuildTaskbarPositionRow());
                rows.Children.Add(BuildToggleRow(tweak));
            }
            if (TweakService.ExplorerStart.Group == group)
                rows.Children.Add(BuildExplorerStartRow());

            return card;
        }

        private static bool SafeAvailable(Func<bool> available)
        {
            try { return available(); } catch { return false; }
        }

        /// <summary>Gemeinsamer Aufbau einer Zeile: Symbol, Name, ⓘ, Steuerelement rechts.</summary>
        private Grid BuildTweakRow(string id, string glyph, FrameworkElement control)
        {
            var row = new Grid
            {
                MinHeight = 52,
                Padding = new Thickness(16, 6, 16, 6),
                ColumnSpacing = 14,
                BorderBrush = ThemeBrush("DividerStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) });

            var title = new TextBlock
            {
                Text = Loc.Get($"Tweak_{TweakTextId(id)}"),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            FrameworkElement label = title;
            if (id == "ClipboardHistory")
            {
                // Passendes Tastenkürzel direkt neben dem Namen
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
                titleRow.Children.Add(title);
                titleRow.Children.Add(BuildKeyCap(new[] { "Win", "V" }));
                label = titleRow;
            }
            // Grund, falls der Schalter auf diesem PC gerade nichts bewirkt
            var reason = new TextBlock { FontSize = 12, Foreground = GrayBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            var labels = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(label);
            labels.Children.Add(reason);
            Grid.SetColumn(labels, 1);
            row.Children.Add(labels);

            var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

            // "Vorschau" zum Drüberfahren: nur Bild bzw. GIF
            if (HasTweakPreview(id))
            {
                var previewButton = new Border
                {
                    Padding = new Thickness(8, 3, 8, 3),
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = ThemeBrush("ControlStrokeColorDefaultBrush"),
                    Background = ThemeBrush("ControlFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = Loc.Get("Tweaks_Preview"), FontSize = 12 }
                };
                var previewTip = new ToolTip { Content = new Grid(), MaxWidth = 400, Padding = new Thickness(6) };
                // Beim Öffnen neu aufbauen (passend zum aktuellen Design) und die Überblendung starten
                PreviewCrossfade? crossfade = null;
                previewTip.Opened += (_, _) =>
                {
                    crossfade?.Stop();
                    previewTip.Content = TweakPreview(TweakTextId(id), out crossfade);
                    crossfade?.Start();
                };
                previewTip.Closed += (_, _) => { crossfade?.Stop(); crossfade = null; };
                ToolTipService.SetToolTip(previewButton, previewTip);
                ToolTipService.SetPlacement(previewButton, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom);
                AutomationProperties.SetName(previewButton, Loc.Get("Tweaks_Preview"));
                hints.Children.Add(previewButton);
            }

            // ⓘ zum Drüberfahren: kurze Erklärung
            var info = new Border
            {
                Width = 28,
                Height = 28,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon { Glyph = "", FontSize = 14, Foreground = GrayBrush }
            };
            var infoText = new TextBlock { Text = Loc.Get($"Tweak_{TweakTextId(id)}_Info"), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            _tweakRows[id] = new TweakRowParts(row, title, reason, infoText, info);
            ToolTipService.SetToolTip(info, new ToolTip
            {
                Content = infoText,
                MaxWidth = 320
            });
            ToolTipService.SetPlacement(info, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom);
            AutomationProperties.SetName(info, infoText.Text);
            hints.Children.Add(info);

            Grid.SetColumn(hints, 2);
            row.Children.Add(hints);
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 3);
            row.Children.Add(control);
            return row;
        }

        private static string TweakPreviewFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "Tweaks");

        /// <summary>Gibt es für diese Einstellung ein Vorschaubild oder GIF (in irgendeiner Sprache/Design)?</summary>
        private static bool HasTweakPreview(string id) =>
            Directory.Exists(TweakPreviewFolder) && Directory.EnumerateFiles(TweakPreviewFolder, $"{id}_*").Any();

        /// <summary>
        /// Vorschau passend zu Sprache und hellem/dunklem Design aus Assets\Tweaks:
        /// {id}_{lang}_{theme}.gif (Animation) oder {id}_{lang}_{theme}_off.png / _on.png (Bildpaar,
        /// übereinandergelegt und regelmäßig weich überblendet). Fehlt das Design oder die
        /// Sprache, wird auf die vorhandene Variante ausgewichen.
        /// </summary>
        private FrameworkElement? TweakPreview(string id, out PreviewCrossfade? crossfade)
        {
            crossfade = null;
            string folder = TweakPreviewFolder;
            if (!Directory.Exists(folder))
                return null;

            double dpiScale = Content?.XamlRoot?.RasterizationScale ?? 1;
            string lang = Loc.IsGerman ? "de" : "en";
            bool dark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark
                        || ((Content as FrameworkElement)?.ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            string theme = dark ? "dark" : "light";
            string otherLang = lang == "de" ? "en" : "de";
            string otherTheme = dark ? "light" : "dark";

            foreach (var (l, t) in new[] { (lang, theme), (lang, otherTheme), (otherLang, theme), (otherLang, otherTheme) })
            {
                string gif = Path.Combine(folder, $"{id}_{l}_{t}.gif");
                if (File.Exists(gif))
                    return PreviewImage(gif, dpiScale);

                string off = Path.Combine(folder, $"{id}_{l}_{t}_off.png");
                string on = Path.Combine(folder, $"{id}_{l}_{t}_on.png");
                if (File.Exists(off) && File.Exists(on))
                {
                    var offImage = PreviewImage(off, dpiScale);
                    var onImage = PreviewImage(on, dpiScale);
                    onImage.Opacity = 0;

                    // Plakette im Bild: welcher Zustand gerade zu sehen ist. Unten links, außer dort
                    // liegt das Wichtige (Verknüpfungspfeil, Symbole der Taskleiste) -> rechts.
                    // Bei flachen Bildern (Taskleiste) senkrecht mittig.
                    // Auswahl statt Ein/Aus: beide Plaketten in der Akzentfarbe
                    bool choice = id == "ExplorerStart";
                    bool right = id is "ShortcutArrow" or "TaskbarLeft" or "TaskbarTop" or "TaskViewButton";
                    bool flat = offImage.Height < 60;
                    var offBadge = PreviewBadge(Loc.Get(choice ? "ExplorerStart_Home" : "Tweaks_PreviewOff"), choice, right, flat);
                    var onBadge = PreviewBadge(Loc.Get(choice ? "ExplorerStart_ThisPc" : "Tweaks_PreviewOn"), true, right, flat);
                    onBadge.Opacity = 0;

                    var stage = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
                    stage.Children.Add(offImage);
                    stage.Children.Add(onImage);
                    stage.Children.Add(offBadge);
                    stage.Children.Add(onBadge);
                    crossfade = new PreviewCrossfade(new UIElement[] { onImage, onBadge }, new UIElement[] { offBadge });
                    return stage;
                }
                if (File.Exists(on))
                    return PreviewImage(on, dpiScale);   // nur ein Bild (z. B. Druck-Taste)
            }
            return null;
        }

        // Größe wie die GIFs: höchstens 340 × 224, Seitenverhältnis bleibt erhalten, nie vergrößert
        private const double PreviewMaxWidth = 340, PreviewMaxHeight = 224;

        private static Image PreviewImage(string file, double dpiScale)
        {
            var image = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var (w, h) = ImagePixelSize(file);
            if (w > 0 && h > 0)
            {
                // Knapp zu hohe Bilder unverkleinert zeigen: 1:1 ist am schärfsten
                double scale = w <= PreviewMaxWidth && h <= PreviewMaxHeight + 16
                    ? 1 : Math.Min(1, Math.Min(PreviewMaxWidth / w, PreviewMaxHeight / h));
                image.Width = Math.Round(w * scale);
                image.Height = Math.Round(h * scale);

                // Wird das Bild auf dem Bildschirm verkleinert, selbst hochwertig umrechnen (GIFs bleiben animiert)
                int pixelWidth = (int)Math.Round(image.Width * dpiScale), pixelHeight = (int)Math.Round(image.Height * dpiScale);
                if (pixelWidth < w && pixelHeight < h && Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase))
                {
                    _ = PreviewScaler.LoadAsync(image, file, pixelWidth, pixelHeight);
                    return image;
                }
            }
            else
            {
                image.MaxWidth = PreviewMaxWidth;
                image.MaxHeight = PreviewMaxHeight;
            }
            image.Source = new BitmapImage(new Uri(file)) { AutoPlay = true };
            return image;
        }

        /// <summary>Pixelgröße aus dem Dateikopf (PNG/GIF), ohne das Bild zu dekodieren.</summary>
        private static (int Width, int Height) ImagePixelSize(string file)
        {
            try
            {
                using var stream = File.OpenRead(file);
                var header = new byte[24];
                if (stream.Read(header, 0, 24) < 24) return (0, 0);
                if (header[0] == 0x89 && header[1] == (byte)'P')   // PNG: IHDR, Big Endian
                    return ((header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19],
                            (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23]);
                if (header[0] == (byte)'G' && header[1] == (byte)'I')   // GIF: Little Endian
                    return (header[6] | (header[7] << 8), header[8] | (header[9] << 8));
            }
            catch { }
            return (0, 0);
        }

        private Border PreviewBadge(string text, bool on, bool right, bool flat) => new()
        {
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = flat ? VerticalAlignment.Center : VerticalAlignment.Bottom,
            Margin = flat ? new Thickness(6, 0, 6, 0) : new Thickness(8, 0, 8, 8),
            Padding = new Thickness(10, 3, 10, 4),
            CornerRadius = new CornerRadius(10),
            Background = on
                ? ThemeBrush("AccentFillColorDefaultBrush")
                : new SolidColorBrush(Windows.UI.Color.FromArgb(0xD9, 0x2B, 0x2B, 0x2B)),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = on
                    ? ThemeBrush("TextOnAccentFillColorPrimaryBrush")
                    : new SolidColorBrush(Microsoft.UI.Colors.White)
            }
        };

        /// <summary>Wechselt alle 1,5 Sekunden zwischen "Aus" und "Ein" mit kurzer Überblendung (0,3 s).</summary>
        private sealed class PreviewCrossfade
        {
            private readonly UIElement[] _onElements;
            private readonly UIElement[] _offElements;
            private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(0.6) };   // erstes "Ein" kommt schneller
            private bool _showingOn;

            public PreviewCrossfade(UIElement[] onElements, UIElement[] offElements)
            {
                _onElements = onElements;
                _offElements = offElements;
                _timer.Tick += (_, _) => Toggle();
            }

            public void Start() => _timer.Start();
            public void Stop() => _timer.Stop();

            private void Toggle()
            {
                _timer.Interval = TimeSpan.FromSeconds(1.5);
                _showingOn = !_showingOn;
                var storyboard = new Storyboard();
                foreach (var element in _onElements)
                    storyboard.Children.Add(Fade(element, _showingOn ? 1 : 0));
                foreach (var element in _offElements)
                    storyboard.Children.Add(Fade(element, _showingOn ? 0 : 1));
                storyboard.Begin();
            }

            private static DoubleAnimation Fade(UIElement element, double to)
            {
                var animation = new DoubleAnimation
                {
                    To = to,
                    Duration = new Duration(TimeSpan.FromMilliseconds(300)),
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Storyboard.SetTarget(animation, element);
                Storyboard.SetTargetProperty(animation, "Opacity");
                return animation;
            }
        }

        private FrameworkElement BuildToggleRow(ToggleTweak tweak)
        {
            var toggle = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, Width = 44 };
            AutomationProperties.SetName(toggle, Loc.Get($"Tweak_{TweakTextId(tweak.Id)}"));
            _tweakSwitches[tweak.Id] = toggle;
            toggle.Toggled += async (_, _) =>
            {
                if (_tweaksUpdating) return;
                await ApplyToggleAsync(tweak, toggle.IsOn);
            };
            return BuildTweakRow(tweak.Id, tweak.Glyph, toggle);
        }

        private async Task ApplyToggleAsync(ToggleTweak tweak, bool on)
        {
            TweakService.ApplyOutcome outcome;
            _tweaksVersion++;
            _tweaksApplying++;
            try
            {
                outcome = await Task.Run(() => TweakService.Apply(tweak, on));
            }
            finally { _tweaksApplying--; }
            if (outcome != TweakService.ApplyOutcome.Done)
            {
                // Zurückstellen, damit der Schalter den echten Zustand zeigt.
                _tweaksUpdating = true;
                try { _tweakSwitches[tweak.Id].IsOn = SafeGet(tweak); }
                finally { _tweaksUpdating = false; }
                ShowToast(Loc.Get(outcome == TweakService.ApplyOutcome.Cancelled ? "Tweaks_AdminCancelled" : "Tweaks_Failed"), showRestart: false);
                return;
            }
            if (tweak.Restart == TweakRestart.Explorer)
                ExplorerRestartTracker.Changed(tweak.Id, (!on).ToString(), on.ToString(), TweakService.NeedsExplorerRestart(tweak));
            AfterTweakChanged(tweak.Restart);
        }

        private static bool SafeGet(ToggleTweak tweak)
        {
            try { return tweak.Get(); } catch { return tweak.Default; }
        }

        private void AfterTweakChanged(TweakRestart restart)
        {
            UpdateRestartHintsInPlace();
            if (restart == TweakRestart.Explorer && ExplorerRestartTracker.IsPending)
                ShowToast(Loc.Get("Tweaks_RestartHint"), showRestart: true);
            else if (restart == TweakRestart.SignIn)
                ShowToast(Loc.Get("Tweaks_SignInHint"), showRestart: false);
            else if (restart == TweakRestart.Explorer)
                HideToast();   // alter Wert wieder eingestellt: kein Neustart mehr nötig
        }

        private async Task ResetTweakGroupAsync(string group)
        {
            _tweaksVersion++;
            _tweaksApplying++;
            try { await ResetTweakGroupCoreAsync(group); }
            finally { _tweaksApplying--; }
        }

        private async Task ResetTweakGroupCoreAsync(string group)
        {
            bool explorer = false, signIn = false, failed = false;
            foreach (var tweak in TweakService.Toggles.Where(t => t.Group == group))
            {
                if (!_tweakSwitches.ContainsKey(tweak.Id)) continue;
                bool before = SafeGet(tweak);
                if (before == tweak.Default) continue;
                var outcome = await Task.Run(() => TweakService.Apply(tweak, tweak.Default));
                if (outcome != TweakService.ApplyOutcome.Done)
                {
                    failed = true;
                    continue;
                }
                if (tweak.Restart == TweakRestart.Explorer)
                {
                    ExplorerRestartTracker.Changed(tweak.Id, before.ToString(), tweak.Default.ToString(), TweakService.NeedsExplorerRestart(tweak));
                    explorer = true;
                }
                else if (tweak.Restart == TweakRestart.SignIn)
                    signIn = true;
            }
            if (TweakService.ExplorerStart.Group == group && TweakService.ExplorerStart.Get() != TweakService.ExplorerStart.Default)
                await Task.Run(() => TweakService.Apply(TweakService.ExplorerStart, TweakService.ExplorerStart.Default));
            if (group == TweakService.GroupTaskbar && TaskbarPosition.Get() != TaskbarEdge.Bottom)
                failed |= !await Task.Run(() => TaskbarPosition.Set(TaskbarEdge.Bottom));

            SyncTweakStates();
            AfterTweakChanged(explorer ? TweakRestart.Explorer : signIn ? TweakRestart.SignIn : TweakRestart.None);
            if (failed)
                ShowToast(Loc.Get("Tweaks_Failed"), showRestart: false);
        }

        // ------------------------------------------------------------------
        // Explorer öffnen für …
        // ------------------------------------------------------------------

        private FrameworkElement BuildExplorerStartRow()
        {
            _explorerStartCombo = new WheelComboBox { Width = 200 };
            AutomationProperties.SetName(_explorerStartCombo, Loc.Get("Tweak_ExplorerStart"));
            _explorerStartCombo.SelectionChanged += async (_, _) =>
            {
                if (_tweaksUpdating) return;
                if (_explorerStartCombo.SelectedItem is not ComboBoxItem { Tag: string value }) return;
                await ApplyExplorerStartAsync(value);
            };
            FillExplorerStartCombo();

            // Eigenen Ordner auswählen
            var browse = new Button
            {
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Content = new FontIcon { Glyph = "\uE838", FontSize = 16 }
            };
            AutomationProperties.SetAutomationId(browse, "ExplorerStartBrowse");
            AutomationProperties.SetName(browse, Loc.Get("ExplorerStart_Browse"));
            ToolTipService.SetToolTip(browse, Loc.Get("ExplorerStart_Browse"));
            browse.Click += async (_, _) =>
            {
                browse.IsEnabled = false;
                try
                {
                    var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id)
                    {
                        SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.ComputerFolder
                    };
                    if (await picker.PickSingleFolderAsync() is { Path.Length: > 0 } folder)
                        await ApplyExplorerStartAsync(TweakService.CustomPrefix + folder.Path);
                }
                catch (Exception ex)
                {
                    App.LogError("Eigener Startordner", ex);
                    ShowToast(Loc.Get("Tweaks_Failed"), showRestart: false);
                }
                finally
                {
                    browse.IsEnabled = true;
                }
            };

            // -10: Das Symbol ⓘ hat so nach links (Vorschau) und rechts (Ordnerknopf) denselben Abstand
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(-10, 0, 0, 0) };
            controls.Children.Add(browse);
            controls.Children.Add(new ComboMarquee(_explorerStartCombo).Host);
            return BuildTweakRow(TweakService.ExplorerStart.Id, TweakService.ExplorerStart.Glyph, controls);
        }

        private async Task ApplyExplorerStartAsync(string value)
        {
            TweakService.ApplyOutcome outcome;
            _tweaksVersion++;
            _tweaksApplying++;
            try { outcome = await Task.Run(() => TweakService.Apply(TweakService.ExplorerStart, value)); }
            finally { _tweaksApplying--; }
            if (outcome != TweakService.ApplyOutcome.Done)
                ShowToast(Loc.Get("Tweaks_Failed"), showRestart: false);
            FillExplorerStartCombo();
        }

        private void FillExplorerStartCombo()
        {
            if (_explorerStartCombo == null) return;
            bool previous = _tweaksUpdating;
            _tweaksUpdating = true;
            try
            {
                _explorerStartCombo.Items.Clear();
                string current = TweakService.ExplorerStart.Get();
                foreach (var choice in TweakService.ExplorerStart.Choices())
                {
                    // Deutliche Trennung zwischen Orten (Dieser PC, Startseite, Gerät, OneDrive)
                    // und Ordnern (Desktop, Downloads, …).
                    if (choice.SeparatorBefore)
                    {
                        _explorerStartCombo.Items.Add(new ComboBoxItem
                        {
                            IsEnabled = false,
                            IsTabStop = false,
                            MinHeight = 0,
                            Height = 9,
                            Padding = new Thickness(0),
                            Content = new Border
                            {
                                Height = 1,
                                Width = 170,
                                Background = ThemeBrush("DividerStrokeColorDefaultBrush")
                            }
                        });
                    }
                    var item = new ComboBoxItem { Content = choice.Label, Tag = choice.Value };
                    if (choice.ToolTip != null)
                        ToolTipService.SetToolTip(item, choice.ToolTip);
                    _explorerStartCombo.Items.Add(item);
                    if (choice.Value == current)
                        _explorerStartCombo.SelectedItem = item;
                }
            }
            finally
            {
                _tweaksUpdating = previous;
            }
        }
    }
}
