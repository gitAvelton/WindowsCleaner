using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace WindowsCleaner
{
    /// <summary>Hell/Dunkel-Umschalter und Farben, die dem gewählten Design folgen.</summary>
    public sealed partial class MainWindow
    {
        private const string ThemeKeyPath = @"Software\WindowsCleaner";
        private const string ThemeValue = "Theme";

        private readonly Dictionary<string, (SolidColorBrush Brush, Border Probe)> _themeBrushes = new();

        private FrameworkElement ThemeRoot => (FrameworkElement)Content;
        private bool IsDarkTheme => ThemeRoot.ActualTheme == ElementTheme.Dark;

        /// <summary>Gespeichertes Design anwenden; ohne Auswahl folgt die App den Windows-Einstellungen.</summary>
        private void InitTheme()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ThemeKeyPath);
                ThemeRoot.RequestedTheme = (key?.GetValue(ThemeValue) as string) switch
                {
                    "light" => ElementTheme.Light,
                    "dark" => ElementTheme.Dark,
                    _ => ElementTheme.Default
                };
            }
            catch
            {
            }
            ThemeRoot.ActualThemeChanged += (_, _) => OnThemeChanged();
            ThemeRoot.Loaded += (_, _) => OnThemeChanged();
            OnThemeChanged();
        }

        private void OnThemeChanged()
        {
            foreach (var (brush, probe) in _themeBrushes.Values)
                CopyBrush(probe, brush);
            if (!_themeSwitching) UpdateTitleBarColors();

            // Im dunklen Design die Sonne, im hellen den Mond zeigen: das, wohin ein Klick wechselt.
            bool dark = IsDarkTheme;
            ThemeToggleIcon.Glyph = dark ? "\uE706" : "\uE708";
            string text = Loc.Get(dark ? "Theme_ToLight" : "Theme_ToDark");
            ToolTipService.SetPlacement(ThemeToggleButton, Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Right);
            ToolTipService.SetToolTip(ThemeToggleButton, text);
            AutomationProperties.SetName(ThemeToggleButton, text);
        }

        private bool _themeSwitching;

        /// <summary>
        /// Knöpfe, Karten und der Fensterhintergrund wechseln in WinUI unterschiedlich schnell. Darum liegt während
        /// des Umschaltens ein Standbild des alten Aussehens darüber und blendet als Ganzes weich aus.
        /// </summary>
        private async Task SwitchThemeAsync(ElementTheme theme)
        {
            Image? cover = null;
            _themeSwitching = true;
            try
            {
                if (WindowSnapshot.Capture(_hwnd) is { } snapshot)
                {
                    cover = new Image { Source = snapshot, Stretch = Stretch.Fill };
                    Grid.SetRowSpan(cover, 3);
                    Grid.SetColumnSpan(cover, 2);
                    Canvas.SetZIndex(cover, 1000);
                    ((Grid)ThemeRoot).Children.Add(cover);
                    await Task.Delay(50);   // Standbild muss sichtbar sein, bevor sich darunter etwas ändert
                }
                ThemeRoot.RequestedTheme = theme;
                if (cover != null)
                {
                    await Task.Delay(200);   // darunter fertig umfärben lassen
                    var fade = FadeAsync(cover, 0, 300);
                    await Task.Delay(100);
                    UpdateTitleBarColors();
                    await fade;
                }
            }
            catch (Exception ex)
            {
                App.LogError("Design umschalten", ex);
                ThemeRoot.RequestedTheme = theme;
            }
            finally
            {
                if (cover != null) ((Grid)ThemeRoot).Children.Remove(cover);
                _themeSwitching = false;
                UpdateTitleBarColors();
            }
        }

        private async void ThemeToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_themeSwitching) return;
            bool dark = !IsDarkTheme;
            // Gleiches Design wie Windows: nichts speichern, damit die App Windows weiter folgt.
            bool sameAsWindows = dark == (Application.Current.RequestedTheme == ApplicationTheme.Dark);
            var theme = sameAsWindows ? ElementTheme.Default : dark ? ElementTheme.Dark : ElementTheme.Light;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(ThemeKeyPath);
                if (sameAsWindows)
                    key.DeleteValue(ThemeValue, throwOnMissingValue: false);
                else
                    key.SetValue(ThemeValue, dark ? "dark" : "light");
            }
            catch (Exception ex)
            {
                App.LogError("Design speichern", ex);
            }
            await SwitchThemeAsync(theme);
        }

        /// <summary>
        /// Farbe aus den WinUI-Ressourcen für Elemente, die im Code entstehen. Application.Resources kennt
        /// nur das Windows-Design; deshalb liest ein unsichtbares Element im Fenster die passende Farbe,
        /// und beim Umschalten ändert sich die Farbe überall von selbst.
        /// </summary>
        private Brush ThemeBrush(string key)
        {
            if (_themeBrushes.TryGetValue(key, out var known))
                return known.Brush;

            var probe = (Border)XamlReader.Load(
                "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                $"Background=\"{{ThemeResource {key}}}\"/>");
            ThemeProbes.Children.Add(probe);
            var brush = new SolidColorBrush();
            CopyBrush(probe, brush);
            _themeBrushes[key] = (brush, probe);
            return brush;
        }

        private static void CopyBrush(Border probe, SolidColorBrush target)
        {
            if (probe.Background is not SolidColorBrush source) return;
            target.Color = source.Color;
            target.Opacity = source.Opacity;
        }
    }
}
