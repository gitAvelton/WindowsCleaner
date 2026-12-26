using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace WindowsCleaner
{
    /// <summary>
    /// Eigene Oberfläche für Installation, Update und Deinstallation. Die eigentliche Arbeit
    /// erledigt Inno Setup unsichtbar im Hintergrund (siehe setup.iss und SetupEngine).
    /// </summary>
    public sealed partial class SetupWindow : Window
    {
        private enum Step { Options, Working, Done, Failed }

        private readonly SetupRequest _request;
        private readonly Version? _installed;
        private string _language;
        private Step _step;

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        public SetupWindow(SetupRequest request)
        {
            _request = request;
            // Installation in der Sprache von Windows. Update und Deinstallation gehören zur vorhandenen App
            // und nutzen deshalb deren Sprache.
            bool german = request.Mode == SetupMode.Install
                ? System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de"
                : Loc.IsGerman;
            _language = german ? "de" : "en";
            _installed = SetupEngine.InstalledVersion();
            InitializeComponent();

            ApplySavedTheme();
            PrepareWindow();

            LanguageBox.SelectedIndex = _language == "de" ? 0 : 1;
            if (_installed != null)
            {
                // Schon installiert: Verknüpfungen so vorschlagen, wie sie gerade sind.
                StartMenuBox.IsChecked = File.Exists(SetupEngine.StartMenuShortcut);
                DesktopBox.IsChecked = File.Exists(SetupEngine.DesktopShortcut);
            }
            Show(Step.Options);

            // Während der Arbeit nicht schließen, sonst bliebe eine halbe Installation zurück.
            AppWindow.Closing += (_, e) => e.Cancel = _step == Step.Working;
            Closed += (_, _) => SetupEngine.Finish(_request, _step == Step.Done ? 0 : 2);

            Root.Loaded += async (_, _) =>
            {
                SetupEngine.SignalReady(_request);
                PrimaryButton.Focus(FocusState.Programmatic);   // Eingabetaste = Installieren
                // Vor andere Fenster holen, z. B. vor die noch geöffnete App.
                if (AppWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.IsAlwaysOnTop = true;
                    presenter.IsAlwaysOnTop = false;
                }
                SetForegroundWindow(WindowNative.GetWindowHandle(this));
                if (_request.Mode == SetupMode.Update)
                    await RunAsync();
            };
        }

        private string T(string key) => Loc.Get(key, _language);

        private void ApplySavedTheme()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WindowsCleaner");
                Root.RequestedTheme = (key?.GetValue("Theme") as string) switch
                {
                    "light" => ElementTheme.Light,
                    "dark" => ElementTheme.Dark,
                    _ => ElementTheme.Default
                };
            }
            catch
            {
            }
            Root.ActualThemeChanged += (_, _) => UpdateTitleBarColors();
            UpdateTitleBarColors();
        }

        private void UpdateTitleBarColors()
        {
            bool dark = Root.ActualTheme == ElementTheme.Dark;
            var bar = AppWindow.TitleBar;
            var text = dark ? Colors.White : Colors.Black;
            byte tone = dark ? (byte)255 : (byte)0;
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonForegroundColor = text;
            bar.ButtonHoverForegroundColor = text;
            bar.ButtonPressedForegroundColor = text;
            bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(20, tone, tone, tone);
            bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(12, tone, tone, tone);
        }

        private void PrepareWindow()
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(SetupTitleBar);
            string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);

            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
            }

            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            _center = new Windows.Graphics.PointInt32(area.X + area.Width / 2, area.Y + area.Height / 2);
        }

        private Windows.Graphics.PointInt32 _center;
        private bool _placed;

        /// <summary>Passt die Fensterhöhe an den aktuellen Schritt an, damit kein leerer Platz bleibt.</summary>
        private void FitHeight(double height)
        {
            if (_placed)
            {
                // Hat jemand das Fenster verschoben, bleibt es dort.
                var (pos, size) = (AppWindow.Position, AppWindow.Size);
                _center = new Windows.Graphics.PointInt32(pos.X + size.Width / 2, pos.Y + size.Height / 2);
            }
            double scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96.0;
            int w = (int)(480 * scale), h = (int)(height * scale);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(_center.X - w / 2, _center.Y - h / 2, w, h));
            _placed = true;
        }

        /// <summary>Zeigt einen Schritt an und setzt alle Texte in der gewählten Sprache.</summary>
        private void Show(Step step)
        {
            _step = step;
            bool uninstall = _request.Mode == SetupMode.Uninstall;
            string version = SetupEngine.Display(GitHubUpdater.GetCurrentVersion());

            Title = T(uninstall ? "Setup_TitleUninstall" : _request.Mode == SetupMode.Update ? "Setup_TitleUpdate" : "Setup_Title");
            TitleText.Text = Title;
            LanguageLabel.Text = T("Setup_Language");
            StartMenuBox.Content = T("Setup_StartMenu");
            DesktopBox.Content = T("Setup_Desktop");
            AutomationProperties.SetName(LanguageBox, LanguageLabel.Text);

            OptionsPage.Visibility = step == Step.Options && !uninstall ? Visibility.Visible : Visibility.Collapsed;
            ProgressPage.Visibility = step == Step.Working ? Visibility.Visible : Visibility.Collapsed;
            ResultBar.IsOpen = step is Step.Done or Step.Failed;
            PrimaryButton.Visibility = step == Step.Working || (step == Step.Done && uninstall) ? Visibility.Collapsed : Visibility.Visible;
            SecondaryButton.Visibility = step == Step.Working ? Visibility.Collapsed : Visibility.Visible;

            FitHeight(step switch
            {
                Step.Options => uninstall ? 192 : 344,
                Step.Working => 198,
                Step.Done => 248,
                _ => 296
            });

            bool update = _installed != null && _installed < GitHubUpdater.GetCurrentVersion();
            HeadingText.Text = "Windows Cleaner";
            switch (step)
            {
                case Step.Options:
                    SubText.Text = uninstall ? T("Setup_UninstallQuestion")
                        : update ? string.Format(T("Setup_UpdateFromTo"), SetupEngine.Display(_installed!), version)
                        : string.Format(T("Setup_Version"), version);
                    PrimaryButton.Content = T(uninstall ? "Setup_Uninstall" : update ? "Setup_Update" : _installed != null ? "Setup_Reinstall" : "Setup_Install");
                    SecondaryButton.Content = T("Setup_Cancel");
                    break;
                case Step.Working:
                    SubText.Text = string.Format(T("Setup_Version"), version);
                    ProgressText.Text = T(uninstall ? "Setup_Uninstalling" : "Setup_Preparing");
                    Bar.Value = 0;
                    Bar.IsIndeterminate = true;
                    break;
                case Step.Done:
                    ResultBar.Severity = InfoBarSeverity.Success;
                    ResultBar.Message = T(uninstall ? "Setup_Uninstalled" : "Setup_Installed");
                    PrimaryButton.Content = T("Setup_Launch");
                    SecondaryButton.Content = T("Setup_Close");
                    break;
                case Step.Failed:
                    ResultBar.Severity = InfoBarSeverity.Error;
                    ResultBar.Message = string.Format(T(uninstall ? "Setup_UninstallFailed" : "Setup_Failed"), SetupEngine.LogPath);
                    PrimaryButton.Content = T("Setup_Retry");
                    SecondaryButton.Content = T("Setup_Close");
                    break;
            }
        }

        private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if ((LanguageBox.SelectedItem as ComboBoxItem)?.Tag is not string language || language == _language) return;
            _language = language;
            Show(_step);
        }

        private async void PrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_step == Step.Done)
            {
                await LaunchAndCloseAsync();
                return;
            }
            if (_step != Step.Working)
                await RunAsync();
        }

        private void SecondaryButton_Click(object sender, RoutedEventArgs e) => Close();

        private async Task RunAsync()
        {
            Show(Step.Working);
            bool ok;
            try
            {
                if (_request.Mode == SetupMode.Uninstall)
                {
                    ok = await SetupEngine.UninstallAsync(_request);
                }
                else
                {
                    var options = _request.Mode == SetupMode.Update
                        ? null
                        : new SetupOptions(_language, StartMenuBox.IsChecked == true, DesktopBox.IsChecked == true);
                    var progress = new Progress<double>(percent =>
                    {
                        if (_step != Step.Working || percent <= 0) return;
                        Bar.IsIndeterminate = false;
                        Bar.Value = percent;
                        ProgressText.Text = string.Format(T("Setup_Installing"), Math.Round(percent));
                    });
                    ok = await SetupEngine.InstallAsync(_request, options, progress);
                }
            }
            catch (Exception ex)
            {
                App.LogError("Setup", ex);
                ok = false;
            }

            // Update aus der App heraus: danach geht es direkt in der neuen Version weiter.
            if (ok && _request.Mode == SetupMode.Update)
                await LaunchAndCloseAsync();
            else
                Show(ok ? Step.Done : Step.Failed);
        }

        /// <summary>Der erste Start nach der Installation dauert etwas länger – solange bleibt das Fenster stehen.</summary>
        private async Task LaunchAndCloseAsync()
        {
            Show(Step.Working);
            ProgressText.Text = T("Setup_Starting");
            await SetupEngine.LaunchInstalledAppAsync();
            _step = Step.Done;
            Close();
        }
    }
}