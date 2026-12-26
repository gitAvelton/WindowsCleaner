using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;

namespace WindowsCleaner
{
    /// <summary>
    /// Hinweise der Seite "Anpassungen": Infofeld oben auf der Seite und Symbol in der Seitenleiste
    /// bleiben, bis der Explorer neu gestartet wurde; die Benachrichtigung unten verschwindet von selbst.
    /// </summary>
    public sealed partial class MainWindow
    {
        private const double ToastSeconds = 8;
        private Storyboard? _toastTimer;
        private bool _explorerRestarting;

        private void InitTweakHints()
        {
            string text = Loc.Get("Tweaks_RestartNeeded");
            ToolTipService.SetToolTip(TweaksRestartBadge, text);
            AutomationProperties.SetName(TweaksRestartBadge, text);
            UpdateRestartHints();
            // Explorer inzwischen anderweitig neu gestartet? Beim Zurückkehren ins Fenster prüfen.
            Activated += (_, e) =>
            {
                if (e.WindowActivationState == WindowActivationState.Deactivated) return;
                UpdateRestartHints();
                _ = RefreshBinEstimateAsync();
                if (_currentPage == "Clean" && !IsWorking) _ = RefreshEstimatesAsync();   // nur, wenn die Werte älter als eine Minute sind
            };
        }

        /// <summary>Infofeld und Symbol zeigen, solange ein Explorer-Neustart aussteht.</summary>
        private void UpdateRestartHints()
        {
            if (_explorerRestarting) return;
            bool pending = ExplorerRestartTracker.IsPending;
            ShowWithFade(TweaksRestartBadge, pending);
            if (_tweaksHint == null) return;
            if (pending && !_tweaksHint.IsOpen && !_tweaksHintClosed)
            {
                _tweaksHint.IsOpen = true;
                FadeIn(_tweaksHint);
            }
            else if (!pending)
            {
                _tweaksHint.IsOpen = false;
                _tweaksHintClosed = false;
            }
        }

        /// <summary>
        /// Wie UpdateRestartHints, aber ohne dass die Seite springt: Erscheint oder verschwindet das
        /// Infofeld oben, bleibt der gerade benutzte Schalter unter der Maus.
        /// </summary>
        private void UpdateRestartHintsInPlace()
        {
            double before = TweaksPage.ExtentHeight;
            UpdateRestartHints();
            TweaksPage.UpdateLayout();
            double moved = TweaksPage.ExtentHeight - before;
            if (Math.Abs(moved) > 0.5)
                TweaksPage.ChangeView(null, Math.Max(0, TweaksPage.VerticalOffset + moved), null, disableAnimation: true);
        }

        private bool _tweaksHintClosed;   // vom Nutzer mit X geschlossen

        private InfoBar BuildRestartInfoBar()
        {
            var button = new Button { Content = Loc.Get("Tweaks_RestartExplorer"), CornerRadius = new CornerRadius(6) };
            button.Click += async (_, _) => await RestartExplorerAsync();
            var bar = new InfoBar
            {
                IsOpen = false,
                IsClosable = true,
                Severity = InfoBarSeverity.Informational,
                Message = Loc.Get("Tweaks_RestartHint"),
                ActionButton = button,
                CornerRadius = new CornerRadius(8)
            };
            bar.CloseButtonClick += (_, _) => _tweaksHintClosed = true;
            return bar;
        }

        /// <summary>Symbol in der Seitenleiste: zur Info mit dem Neustart-Button springen.</summary>
        private void TweaksRestartBadge_Click(object sender, RoutedEventArgs e)
        {
            _tweaksHintClosed = false;
            if (_currentPage != "Tweaks")
                ShowPage("Tweaks");
            UpdateRestartHints();
            HideToast();
            TweaksPage.UpdateLayout();
            TweaksPage.ChangeView(null, 0, null);
        }

        /// <summary>Ausgeklappt: Symbol rechts im Eintrag. Eingeklappt: kleines Symbol an der Ecke.</summary>
        private void LayoutRestartBadge(bool collapsed)
        {
            TweaksRestartBadge.Width = TweaksRestartBadge.Height = collapsed ? 18 : 28;
            TweaksRestartBadge.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 6, 0);
            TweaksRestartBadge.VerticalAlignment = collapsed ? VerticalAlignment.Top : VerticalAlignment.Center;
            TweaksRestartBadgeIcon.FontSize = collapsed ? 10 : 14;
        }

        private async Task RestartExplorerAsync()
        {
            if (_explorerRestarting) return;
            _explorerRestarting = true;
            ToastButton.IsEnabled = false;
            if (_tweaksHint?.ActionButton is { } button) button.IsEnabled = false;
            bool ok = true;
            try
            {
                await Task.Run(TweakService.RestartExplorer);
                ExplorerRestartTracker.Clear();
            }
            catch (Exception ex)
            {
                ok = false;
                App.LogError("Explorer neu starten", ex);
            }
            finally
            {
                _explorerRestarting = false;
                ToastButton.IsEnabled = true;
                if (_tweaksHint?.ActionButton is { } again) again.IsEnabled = true;
            }
            HideToast();
            UpdateRestartHintsInPlace();
            if (!ok)
                ShowToast(Loc.Get("Tweaks_Failed"), showRestart: false);
        }

        // --- Benachrichtigung unten im Fenster -----------------------------------

        private void ShowToast(string message, bool showRestart)
        {
            ToastText.Text = message;
            ToastButton.Visibility = showRestart ? Visibility.Visible : Visibility.Collapsed;
            if (TweakToast.Visibility != Visibility.Visible)
            {
                TweakToast.Opacity = 0;
                TweakToast.Visibility = Visibility.Visible;
            }
            FadeToast(1, ToastFadeInMs);

            // Kreis läuft gleichmäßig ab; danach verschwindet die Benachrichtigung.
            _toastTimer?.Stop();
            var animation = new DoubleAnimation
            {
                From = 0,
                To = ToastRing.StrokeDashArray[0],
                Duration = new Duration(TimeSpan.FromSeconds(ToastSeconds)),
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, ToastRing);
            Storyboard.SetTargetProperty(animation, "StrokeDashOffset");
            var timer = new Storyboard();
            timer.Children.Add(animation);
            timer.Completed += (_, _) => { if (_toastTimer == timer) HideToast(); };
            _toastTimer = timer;
            timer.Begin();
        }

        private void HideToast()
        {
            if (_toastTimer == null) return;
            _toastTimer.Pause();   // der Kreis bleibt beim Ausblenden stehen
            _toastTimer = null;
            FadeToast(0, ToastFadeOutMs);
        }

        private const int ToastFadeInMs = 300, ToastFadeOutMs = 500;
        private Storyboard? _toastFade;

        /// <summary>
        /// Benachrichtigung gleichmäßig durchsichtig bzw. sichtbar werden lassen. Startet bei der gerade
        /// sichtbaren Deckkraft; kommt beim Ausblenden eine neue Meldung, blendet sie ohne Sprung wieder ein.
        /// </summary>
        private void FadeToast(double to, int milliseconds)
        {
            double from = TweakToast.Opacity;
            _toastFade?.Stop();
            TweakToast.Opacity = from;
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Storyboard.SetTarget(animation, TweakToast);
            Storyboard.SetTargetProperty(animation, "Opacity");
            var fade = new Storyboard();
            fade.Children.Add(animation);
            fade.Completed += (_, _) =>
            {
                if (_toastFade != fade) return;   // inzwischen von einer neuen Blende abgelöst
                if (to == 0) TweakToast.Visibility = Visibility.Collapsed;
                TweakToast.Opacity = to;
                fade.Stop();
                _toastFade = null;
            };
            _toastFade = fade;
            fade.Begin();
        }

        // Solange die Maus darauf liegt, bleibt die Benachrichtigung stehen.
        private void TweakToast_PointerEntered(object sender, PointerRoutedEventArgs e) => _toastTimer?.Pause();
        private void TweakToast_PointerExited(object sender, PointerRoutedEventArgs e) => _toastTimer?.Resume();
        private void ToastClose_Click(object sender, RoutedEventArgs e) => HideToast();
        private async void ToastButton_Click(object sender, RoutedEventArgs e) => await RestartExplorerAsync();
    }
}