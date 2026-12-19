using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Text;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Windows.UI;
using WinRT.Interop;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using Windows.Storage.Streams;

namespace WindowsCleaner
{
    public sealed partial class MainWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private delegate IntPtr WinProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private readonly WinProc _newWndProc;
        private readonly IntPtr _oldWndProc = IntPtr.Zero;
        private readonly IntPtr _hwnd;
        private const int WM_GETMINMAXINFO = 0x0024;
        private const int GWL_WNDPROC = -4;

        // SetWindowLongPtr existiert nur in 64-Bit-user32 – unter x86 heißt die Funktion SetWindowLong.
        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, WinProc newProc);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongW")]
        private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, WinProc newProc);

        private static IntPtr SetWindowProc(IntPtr hWnd, WinProc newProc) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, GWL_WNDPROC, newProc) : SetWindowLong32(hWnd, GWL_WNDPROC, newProc);

        [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
        private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint uintMsg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        private static readonly CultureInfo DeDe = CultureInfo.GetCultureInfo("de-DE");

        private readonly SolidColorBrush _orangeBrush = new(Color.FromArgb(255, 255, 165, 0));
        private readonly SolidColorBrush _greenBrush = new(Color.FromArgb(255, 76, 175, 80));
        private readonly SolidColorBrush _blueBrush = new(Color.FromArgb(255, 33, 150, 243));
        private readonly SolidColorBrush _transparentBrush = new(Colors.Transparent);
        private Brush GrayBrush => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        private Brush PrimaryBrush => (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        private Brush AccentBrush => (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        // Ausgewählter Tab = Hover-Farbe (Subtle, kein Akzent/Lila). Hover und
        // Gedrückt laufen über die Standard-Visual-States der Buttons – das
        // wird im Dark Mode heller, im Light Mode dunkler, wie bei allen Buttons.
        private Brush TabSelectedBrush => (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];

        private readonly Dictionary<TextBlock, CancellationTokenSource> _fadeTokens = new();
        private readonly List<Button> _allButtons;
        private readonly List<string> _detectedBrowsers = new();

        // Reparatur
        private CancellationTokenSource? _repairCts;
        private bool _isRepairRunning;

        private int _minWidth = 660;
        private int _minHeight = 200;
        // Start-/Mindestgröße (inkl. 20er-Padding rundum). Das Fenster kann
        // nicht kleiner gemacht werden; nur bei längeren Statusmeldungen
        // darf es vorübergehend wachsen und danach wieder auf diese Größe zurück.
        private int _homeWidth;
        private int _homeHeight;
        private bool _fittingWindow;
        private bool _updateChecked;
        private bool _updateCheckRunning;
        private bool _isBusy;
        private bool _recycleBinPending;
        private long _totalBytesFreed;
        private int _totalFilesDeleted;

        // History Untertabs
        private string _activeHistorySubTab = "Clean";

        // System Info - store references to value TextBlocks for live updates
        private readonly Dictionary<string, TextBlock> _systemInfoValueBlocks = new();

        // Es darf immer nur ein ContentDialog gleichzeitig offen sein.
        private readonly SemaphoreSlim _dialogLock = new(1, 1);

        public MainWindow()
        {
            App.LogStartup("MainWindow: InitializeComponent");
            this.InitializeComponent();
            App.LogStartup("MainWindow: InitializeComponent ok");

            _allButtons = new List<Button>
            {
                JunkButton, BrowserButton,
                ExplorerButton, DnsButton, BinButton, CleanAllButton
            };

            _hwnd = WindowNative.GetWindowHandle(this);
            try
            {
                string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
                if (File.Exists(iconPath))
                {
                    WindowId windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
                    AppWindow.GetFromWindowId(windowId).SetIcon(iconPath);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"App-Symbol konnte nicht gesetzt werden: {ex.Message}");
            }

            _newWndProc = new WinProc(WindowProc);
            _oldWndProc = SetWindowProc(_hwnd, _newWndProc);

            this.ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            VersionText.Text = $"Version {DisplayVersion(GitHubUpdater.GetCurrentVersion())}";
            FillSettingsPaths();
            BuildBrowserTiles();
            _ = LoadGitHubAvatarAsync();

            UpdateTitleBarColors();
            if (this.Content is FrameworkElement rootElement)
            {
                rootElement.ActualThemeChanged += (s, e) => UpdateTitleBarColors();
                rootElement.Loaded += (s, e) =>
                {
                    // Fenster wurde bereits vor Activate() zentriert – hier nur
                    // die verzögerte Update-Prüfung, damit der Start schnell bleibt.
                    MainWindow_Loaded_CheckUpdate(s, e);
                    // Akzentstrich des Start-Tabs: Vor dem ersten Laden ist das
                    // Layout noch nicht fertig, daher hier noch einmal setzen.
                    StyleMainTabs();
                };
            }

            this.Closed += (s, e) =>
            {
                _uptimeTimer?.Stop();
                _repairCts?.Cancel();
                _historyWatcher?.Dispose();
                _historyDebounce?.Stop();
            };

            StartHistoryWatcher();

            App.LogStartup("MainWindow: Seiten laden");
            ShowPage("Clean");
            RefreshHistoryUI();
            LoadScheduleState();

            // System Info vorab laden, damit Karten sofort beim Tab-Wechsel da sind
            LoadSystemInfo();

            // Größe + Position festlegen, BEVOR das Fenster in App.OnLaunched
            // per Activate() angezeigt wird – sonst sieht man erst die
            // Standardposition unten rechts und dann den Sprung in die Mitte.
            App.LogStartup("MainWindow: Fenster positionieren");
            PrepareWindowPosition();
            App.LogStartup("MainWindow: Konstruktor fertig");
        }

        private static string DisplayVersion(Version version)
        {
            if (version.Revision != 0) return version.ToString();
            if (version.Build != 0) return $"{version.Major}.{version.Minor}.{version.Build}";
            return $"{version.Major}.{version.Minor}";
        }

        /// <summary>Füllt die Pfadfelder in den Einstellungen mit den echten Pfaden dieses PCs.</summary>
        private void FillSettingsPaths()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            JunkPathText.Text = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
            ExplorerPathText.Text = Path.Combine(roaming, @"Microsoft\Windows\Recent");
            BrowserPathText.Text = string.Join("\n", new[]
            {
                Path.Combine(local, @"Microsoft\Edge\User Data\*\Cache"),
                Path.Combine(local, @"Google\Chrome\User Data\*\Cache"),
                Path.Combine(local, @"Mozilla\Firefox\Profiles\*\cache2"),
                Path.Combine(local, @"Vivaldi\User Data\*\Cache"),
                Path.Combine(local, @"Opera Software\Opera Stable\Cache"),
                Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data\*\Cache")
            });
        }

        /// <summary>
        /// Baut die Browser-Kacheln nur für Browser, die auf diesem PC auch
        /// gefunden wurden (Cache-Ordner existiert). Mit echten Browser-Icons.
        /// </summary>
        private void BuildBrowserTiles()
        {
            BrowserTilesGrid.Children.Clear();
            BrowserTilesGrid.ColumnDefinitions.Clear();
            BrowserTilesGrid.RowDefinitions.Clear();
            _detectedBrowsers.Clear();

            foreach (string name in BrowserCacheService.Names)
            {
                if (BrowserCacheService.GetCachePaths(name).Count > 0)
                    _detectedBrowsers.Add(name);
            }

            // Einzelne Browser-Buttons nur, wenn es mindestens 2 Browser gibt – bei
            // einem Browser macht der Mülleimer rechts ohnehin genau dasselbe.
            // Die Karte sieht dann aus wie alle anderen (eine Zeile, gleiche Höhe).
            bool showTiles = _detectedBrowsers.Count != 1;
            BrowserTilesGrid.Visibility = showTiles ? Visibility.Visible : Visibility.Collapsed;
            BrowserCard.RowSpacing = showTiles ? 10 : 0;
            BrowserCard.Padding = showTiles ? new Thickness(14, 8, 14, 12) : new Thickness(14, 8, 14, 8);
            BrowserCard.MinHeight = 56;
            if (BrowserCard.RowDefinitions.Count > 1)
                BrowserCard.RowDefinitions[1].Height = showTiles ? GridLength.Auto : new GridLength(0);

            if (_detectedBrowsers.Count == 0)
            {
                BrowserTilesGrid.Children.Add(new TextBlock
                {
                    Text = "Keine unterstützten Browser gefunden.",
                    FontSize = 12,
                    Foreground = GrayBrush
                });
                return;
            }
            if (!showTiles)
                return;

            int columns = 3;
            int rows = (_detectedBrowsers.Count + columns - 1) / columns;
            for (int c = 0; c < columns; c++)
                BrowserTilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < rows; r++)
                BrowserTilesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < _detectedBrowsers.Count; i++)
            {
                string browser = _detectedBrowsers[i];
                var button = CreateBrowserButton(browser);
                Grid.SetRow(button, i / columns);
                Grid.SetColumn(button, i % columns);
                BrowserTilesGrid.Children.Add(button);
                _allButtons.Add(button);
            }
        }

        private Button CreateBrowserButton(string browser)
        {
            string iconFile = browser + ".png";
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "BrowserIcons", iconFile);

            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (File.Exists(iconPath))
            {
                content.Children.Add(new Image
                {
                    Source = new BitmapImage(new Uri(iconPath)),
                    Width = 20,
                    Height = 20,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            content.Children.Add(new TextBlock
            {
                Text = browser,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            });

            var button = new Button
            {
                Content = content,
                Tag = browser,
                Height = 36,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            ToolTipService.SetToolTip(button, $"Nur den Cache von {browser} bereinigen");
            AutomationProperties.SetName(button, $"Nur {browser}-Cache bereinigen");
            button.Click += BrowserButton_Click;
            return button;
        }

        private double GetScaleFactor()
        {
            try
            {
                uint dpi = GetDpiForWindow(_hwnd);
                if (dpi > 0) return dpi / 96.0;
            }
            catch { }
            return (this.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1.0;
        }

        /// <summary>
        /// Unterschied zwischen Fenster- und Client-Größe (unsichtbare Ränder von
        /// Windows 11). Wird echt gemessen, damit der Inhalt exakt hineinpasst und
        /// nichts ein paar Pixel übersteht (sonst ließe sich die Seite leicht scrollen).
        /// </summary>
        private (int Width, int Height) GetFrameOffsets(double scale)
        {
            try
            {
                var size = AppWindow.Size;
                var client = AppWindow.ClientSize;
                int w = size.Width - client.Width;
                int h = size.Height - client.Height;
                if (w >= 0 && h >= 0 && (w > 0 || h > 0))
                    return (w + 1, h + 1); // +1 gegen Rundungsfehler bei Skalierung
            }
            catch { }
            return ((int)Math.Ceiling(16 * scale), (int)Math.Ceiling(8 * scale) + 1);
        }

        private void PrepareWindowPosition()
        {
            try
            {
                if (this.Content is not FrameworkElement rootElement)
                    return;

                rootElement.UpdateLayout();
                rootElement.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));

                double scale = GetScaleFactor();
                var (frameWidthOffset, frameHeightOffset) = GetFrameOffsets(scale);

                int contentWidth = (int)Math.Ceiling(rootElement.DesiredSize.Width * scale);
                int contentHeight = (int)Math.Ceiling(rootElement.DesiredSize.Height * scale);
                if (contentWidth <= 0 || contentHeight <= 0)
                    return;

                // Startgröße = Mindestgröße: Fenster lässt sich nicht kleiner
                // ziehen als diese Größe (mit dem 20er-Padding rundum).
                int targetWidth = Math.Max(contentWidth + frameWidthOffset, (int)Math.Ceiling(660 * scale));
                int targetHeight = contentHeight + frameHeightOffset;

                // Nie größer als der sichtbare Bildschirmbereich (Taskleiste ausgenommen) –
                // die Seiten scrollen, falls der Platz nicht reicht.
                var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
                if (displayArea != null)
                {
                    targetWidth = Math.Min(targetWidth, displayArea.WorkArea.Width);
                    targetHeight = Math.Min(targetHeight, displayArea.WorkArea.Height);
                }

                _homeWidth = targetWidth;
                _homeHeight = targetHeight;
                _minWidth = targetWidth;
                _minHeight = targetHeight;

                AppWindow.Resize(new Windows.Graphics.SizeInt32(targetWidth, targetHeight));

                if (displayArea != null)
                {
                    var workArea = displayArea.WorkArea;
                    int centerX = workArea.X + (workArea.Width - targetWidth) / 2;
                    int centerY = workArea.Y + (workArea.Height - targetHeight) / 2;
                    AppWindow.Move(new Windows.Graphics.PointInt32(centerX, centerY));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Fensterpositionierung fehlgeschlagen: {ex.Message}");
            }
        }

        /// <summary>
        /// Stellt sicher, dass der Inhalt komplett ins Fenster passt: Wird eine
        /// Statusmeldung länger (z. B. zweizeilig), wächst das Fenster kurz mit;
        /// ist wieder alles leer, geht es auf die Start-/Mindestgröße zurück.
        /// Per Dispatcher verzögert, damit das Layout erst fertig gemessen ist.
        /// </summary>
        private void EnsureContentVisible()
        {
            if (this.Content is not FrameworkElement rootElement)
                return;

            _ = rootElement.DispatcherQueue.TryEnqueue(async () =>
            {
                if (_fittingWindow || _homeWidth <= 0)
                    return;
                _fittingWindow = true;

                try
                {
                    await Task.Delay(30);
                    rootElement.UpdateLayout();
                    double scale = GetScaleFactor();
                    var (frameWidthOffset, frameHeightOffset) = GetFrameOffsets(scale);

                    int neededWidth = (int)Math.Ceiling(rootElement.DesiredSize.Width * scale) + frameWidthOffset;
                    int neededHeight = (int)Math.Ceiling(rootElement.DesiredSize.Height * scale) + frameHeightOffset;

                    int newWidth = Math.Max(_homeWidth, neededWidth);
                    int newHeight = Math.Max(_homeHeight, neededHeight);

                    var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
                    if (area != null)
                    {
                        newWidth = Math.Min(newWidth, area.WorkArea.Width);
                        newHeight = Math.Min(newHeight, area.WorkArea.Height);
                    }

                    _minWidth = newWidth;
                    _minHeight = newHeight;

                    bool maximized = AppWindow.Presenter is OverlappedPresenter op &&
                                     op.State == OverlappedPresenterState.Maximized;
                    if (!maximized && (AppWindow.Size.Width != newWidth || AppWindow.Size.Height != newHeight))
                        AppWindow.Resize(new Windows.Graphics.SizeInt32(newWidth, newHeight));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Fensteranpassung fehlgeschlagen: {ex.Message}");
                }
                finally
                {
                    _fittingWindow = false;
                }
            });
        }

        private void UpdateTitleBarColors()
        {
            var titleBar = AppWindow.TitleBar;
            if (titleBar == null) return;

            bool isDark = (this.Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;

            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

            if (isDark)
            {
                titleBar.ButtonForegroundColor = Colors.White;
                titleBar.ButtonHoverBackgroundColor = Color.FromArgb(15, 255, 255, 255);
                titleBar.ButtonHoverForegroundColor = Colors.White;
                titleBar.ButtonPressedBackgroundColor = Color.FromArgb(10, 255, 255, 255);
                titleBar.ButtonPressedForegroundColor = Color.FromArgb(200, 255, 255, 255);
                titleBar.ButtonInactiveForegroundColor = Color.FromArgb(120, 255, 255, 255);
            }
            else
            {
                titleBar.ButtonForegroundColor = Colors.Black;
                titleBar.ButtonHoverBackgroundColor = Color.FromArgb(10, 0, 0, 0);
                titleBar.ButtonHoverForegroundColor = Colors.Black;
                titleBar.ButtonPressedBackgroundColor = Color.FromArgb(6, 0, 0, 0);
                titleBar.ButtonPressedForegroundColor = Color.FromArgb(200, 0, 0, 0);
                titleBar.ButtonInactiveForegroundColor = Color.FromArgb(120, 0, 0, 0);
            }
        }

        private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // Erst die ursprüngliche Fensterprozedur, danach die Mindestgröße setzen –
            // sonst kann WinUI die eigenen Werte wieder darüberschreiben.
            IntPtr result = CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
            if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
            {
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                mmi.ptMinTrackSize.x = _minWidth;
                mmi.ptMinTrackSize.y = _minHeight;
                Marshal.StructureToPtr(mmi, lParam, false);
            }
            return result;
        }

        // ------------------------------------------------------------------
        // Tabs (alles innerhalb desselben Fensters)
        // ------------------------------------------------------------------

        private void TabButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string page)
                ShowPage(page);
        }

        private void ShowPage(string page, string historySubTab = "Clean")
        {
            CleanPage.Visibility = page == "Clean" ? Visibility.Visible : Visibility.Collapsed;
            HistoryPage.Visibility = page == "History" ? Visibility.Visible : Visibility.Collapsed;
            SystemInfoPage.Visibility = page == "SystemInfo" ? Visibility.Visible : Visibility.Collapsed;
            RepairPage.Visibility = page == "Repair" ? Visibility.Visible : Visibility.Collapsed;
            SchedulePage.Visibility = page == "Schedule" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

            _currentPage = page;
            StyleMainTabs();

            if (page == "History")
            {
                _activeHistorySubTab = historySubTab;
                UpdateHistorySubTabUI();
                RefreshHistory();
            }
            else if (page == "Repair")
                LoadRepairHistoryState();
            else if (page == "Schedule")
                LoadScheduleState();
        }

        private string _currentPage = "Clean";

        private void StyleMainTabs()
        {
            StyleTabButton(CleanTabButton, _currentPage == "Clean");
            StyleTabButton(HistoryTabButton, _currentPage == "History");
            StyleTabButton(SystemInfoTabButton, _currentPage == "SystemInfo");
            StyleTabButton(RepairTabButton, _currentPage == "Repair");
            StyleTabButton(ScheduleTabButton, _currentPage == "Schedule");
            StyleTabButton(SettingsTabButton, _currentPage == "Settings");
        }

        private void StyleTabButton(Button button, bool selected)
        {
            // Ausgewählt = Hover-Farbe (kein Akzent/Lila), nicht ausgewählt = transparent.
            // Hover/Gedrückt übernimmt die Standard-Visual-States des Buttons:
            // heller im Dark Mode (bzw. dunkler im Light Mode), ohne Flackern.
            button.Background = selected ? TabSelectedBrush : _transparentBrush;
            button.Foreground = PrimaryBrush;

            // Kleiner Strich in der System-Akzentfarbe am linken Rand (wie in den
            // Windows-Einstellungen). Er liegt im selben Grid wie der Button.
            if (button.Parent is Grid host)
            {
                foreach (var child in host.Children)
                {
                    if (child is Border indicator && indicator.Tag as string == "TabIndicator")
                        indicator.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        // ------------------------------------------------------------------
        // History Untertabs (Bereinigen / Reparatur)
        // ------------------------------------------------------------------

        private void UpdateHistorySubTabUI()
        {
            if (HistoryCleanSubTab != null && HistoryRepairSubTab != null)
            {
                // Gleiche Optik wie die Haupt-Tabs.
                StyleTabButton(HistoryCleanSubTab, _activeHistorySubTab == "Clean");
                StyleTabButton(HistoryRepairSubTab, _activeHistorySubTab == "Repair");

                HistoryCleanContent.Visibility = _activeHistorySubTab == "Clean" ? Visibility.Visible : Visibility.Collapsed;
                HistoryRepairContent.Visibility = _activeHistorySubTab == "Repair" ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void HistorySubTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                _activeHistorySubTab = tag;
                UpdateHistorySubTabUI();
                RefreshHistory();
            }
        }

        // ------------------------------------------------------------------
        // Ordner per Klick öffnen (Transparenz: sehen, was bereinigt wird)
        // ------------------------------------------------------------------

        private void OpenFolder(string? path, TextBlock status)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                {
                    _ = ShowMessage(status, "Ordner nicht gefunden", GrayBrush);
                    return;
                }

                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Ordner öffnen fehlgeschlagen: {ex.Message}");
                _ = ShowMessage(status, "Ordner konnte nicht geöffnet werden", _orangeBrush);
            }
        }

        // Dynamisch über den bekannten Spezialordner – funktioniert auf jedem PC.
        private static string GetRecentFolderPath() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Recent");

        private void JunkFolder_Click(object sender, RoutedEventArgs e) =>
            OpenFolder(Path.GetTempPath(), JunkStatusText);

        private void BrowserFolder_Click(object sender, RoutedEventArgs e) =>
            OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), BrowserStatusText);

        private void ExplorerFolder_Click(object sender, RoutedEventArgs e) =>
            OpenFolder(GetRecentFolderPath(), ExplorerStatusText);

        private void DnsInfo_Click(object sender, RoutedEventArgs e) => ShowPage("Settings");

        private void RecycleBinFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Papierkorb öffnen fehlgeschlagen: {ex.Message}");
                _ = ShowMessage(BinStatusText, "Papierkorb konnte nicht geöffnet werden", _orangeBrush);
            }
        }

        // ------------------------------------------------------------------
        // Bereinigungs-Aktionen
        // ------------------------------------------------------------------

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            foreach (var button in _allButtons)
                button.IsEnabled = !busy;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024L * 1024)
                return $"{(bytes / 1024.0).ToString("N1", DeDe)} KB";
            if (bytes < 1024L * 1024 * 1024)
                return $"{(bytes / (1024.0 * 1024)).ToString("N1", DeDe)} MB";
            return $"{(bytes / (1024.0 * 1024 * 1024)).ToString("N2", DeDe)} GB";
        }

        private static string FormatCount(long count) => count.ToString("N0", DeDe);

        private void AddToTotal(CleanResult result)
        {
            _totalBytesFreed += result.BytesFreed;
            _totalFilesDeleted += result.FilesDeleted;
            UpdateTotalTexts();
        }

        // ------------------------------------------------------------------
        // Geplante Bereinigung live übernehmen: Die Planung läuft als eigener
        // Prozess und schreibt in history.json. Ist das Fenster offen, werden
        // Verlauf und "In dieser Sitzung bereinigt" sofort aktualisiert.
        // ------------------------------------------------------------------

        private FileSystemWatcher? _historyWatcher;
        private DispatcherTimer? _historyDebounce;
        private DateTimeOffset _scheduledSeenUntil = DateTimeOffset.Now;

        private void StartHistoryWatcher()
        {
            try
            {
                Directory.CreateDirectory(HistoryStore.HistoryDirectory);
                _historyDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                _historyDebounce.Tick += (s, e) =>
                {
                    _historyDebounce.Stop();
                    OnHistoryFileChanged();
                };

                _historyWatcher = new FileSystemWatcher(HistoryStore.HistoryDirectory, "history.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
                };
                FileSystemEventHandler changed = (s, e) => DispatcherQueue.TryEnqueue(() =>
                {
                    // Mehrere Einträge kurz hintereinander → nur einmal aktualisieren.
                    _historyDebounce?.Stop();
                    _historyDebounce?.Start();
                });
                _historyWatcher.Changed += changed;
                _historyWatcher.Created += changed;
                _historyWatcher.Renamed += (s, e) => changed(s, e);
                _historyWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"History-Überwachung nicht möglich: {ex.Message}");
            }
        }

        private void OnHistoryFileChanged()
        {
            try
            {
                // Die Datei wurde vom Planungs-Prozess geschrieben → Zwischenspeicher
                // verwerfen, sonst sieht dieses Fenster die neuen Einträge nicht.
                HistoryStore.Invalidate();

                // Neue Einträge der Planung zur Sitzungssumme addieren.
                var newScheduled = HistoryStore.Load()
                    .Where(en => en.Trigger == "Geplant" && en.Timestamp > _scheduledSeenUntil)
                    .ToList();
                if (newScheduled.Count > 0)
                {
                    _scheduledSeenUntil = newScheduled.Max(en => en.Timestamp);
                    _totalBytesFreed += newScheduled.Sum(en => en.BytesFreed);
                    _totalFilesDeleted += newScheduled.Sum(en => en.FilesDeleted);
                    UpdateTotalTexts();
                }

                if (HistoryPage.Visibility == Visibility.Visible)
                    RefreshHistory();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Verlauf aktualisieren fehlgeschlagen: {ex.Message}");
            }
        }

        private void UpdateTotalTexts()
        {
            TotalFreedText.Text = FormatSize(_totalBytesFreed);
            TotalDetailText.Text = _totalFilesDeleted == 0
                ? "Noch nichts bereinigt"
                : $"{FormatCount(_totalFilesDeleted)} {(_totalFilesDeleted == 1 ? "Datei" : "Dateien")} in dieser Sitzung gelöscht";
        }

        private static void RecordHistory(string category, CleanResult result, string trigger)
        {
            if (result.FilesDeleted == 0 && result.BytesFreed == 0)
                return;

            HistoryStore.Add(new HistoryEntry(
                DateTimeOffset.Now, category, result.FilesDeleted,
                result.BytesFreed, result.FailedCount, trigger));
        }

        private void ReportResult(TextBlock status, CleanResult result, string emptyMessage,
            string category, string trigger, string? prefix = null)
        {
            if (result.FilesDeleted == 0)
            {
                _ = ShowMessage(status, emptyMessage, GrayBrush);
                return;
            }

            // Bewusst ohne Fehlerzähler: In Benutzung befindliche Dateien
            // werden einfach übersprungen – gemeldet wird nur, was gelöscht wurde.
            string msg = prefix != null ? $"{prefix}: " : "";
            msg += $"{FormatCount(result.FilesDeleted)} Dateien gelöscht";
            if (result.BytesFreed > 0)
                msg += $" · {FormatSize(result.BytesFreed)}";
            _ = ShowMessage(status, msg, _greenBrush);

            AddToTotal(result);
            RecordHistory(category, result, trigger);
        }

        private async Task<CleanResult> CleanDirectoryAsync(string path, TextBlock status, string emptyMessage,
            string category, string trigger = "Einzeln")
        {
            _ = ShowMessage(status, "Wird bereinigt...", _blueBrush);
            var result = await Task.Run(() => CleanerService.CleanDirectory(path));
            ReportResult(status, result, emptyMessage, category, trigger);
            return result;
        }

        private async Task<CleanResult> CleanBrowserAsync(string browser, string trigger = "Einzeln")
        {
            var paths = await Task.Run(() => BrowserCacheService.GetCachePaths(browser));
            if (paths.Count == 0)
            {
                _ = ShowMessage(BrowserStatusText, $"{browser}: nicht gefunden", GrayBrush);
                return CleanResult.Zero;
            }

            _ = ShowMessage(BrowserStatusText, $"{browser} wird bereinigt...", _blueBrush);
            var result = await Task.Run(() =>
            {
                long bytes = 0;
                int files = 0, failed = 0;
                foreach (string path in paths)
                {
                    var r = CleanerService.CleanDirectory(path);
                    bytes += r.BytesFreed;
                    files += r.FilesDeleted;
                    failed += r.FailedCount;
                }
                return new CleanResult(bytes, files, failed);
            });

            ReportResult(BrowserStatusText, result, $"{browser}: kein weiterer Cache",
                $"Browser-Cache · {browser}", trigger, prefix: browser);
            return result;
        }

        /// <summary>
        /// Papierkorb in zwei Schritten: 1. Klick scannt und zeigt Anzahl/Größe,
        /// 2. Klick (Mülleimer-Symbol) leert wirklich.
        /// </summary>
        private async Task ScanOrEmptyRecycleBinAsync()
        {
            if (!_recycleBinPending)
            {
                _ = ShowMessage(BinStatusText, "Papierkorb wird gescannt...", _blueBrush);
                var scan = await Task.Run(() => CleanerService.QueryRecycleBin());

                if (!scan.Ok || scan.Items <= 0)
                {
                    ResetRecycleBinButton();
                    _ = ShowMessage(BinStatusText, "Papierkorb ist leer", GrayBrush);
                    return;
                }

                _recycleBinPending = true;
                BinButtonIcon.Glyph = "\uE74D"; // Mülleimer
                ToolTipService.SetToolTip(BinButton, "Papierkorb jetzt wirklich leeren");
                AutomationProperties.SetName(BinButton, "Papierkorb jetzt leeren");

                // Diese Meldung bleibt stehen (kein Ausblenden), bis geleert wird.
                // Laufende/verzögerte Zwischenmeldungen ("wird gescannt...") verwerfen.
                _statusVersion[BinStatusText] = (_statusVersion.TryGetValue(BinStatusText, out int bv) ? bv : 0) + 1;
                _busyShownAt.Remove(BinStatusText);
                CancelFade(BinStatusText);
                BinStatusText.Foreground = _orangeBrush;
                BinStatusText.Opacity = 1.0;
                BinStatusText.Text =
                    $"{FormatCount(scan.Items)} Dateien · {FormatSize(scan.Bytes)} – erneut klicken zum Leeren";
                EnsureContentVisible();
                return;
            }

            // Zweiter Klick: frisch abfragen, dann leeren.
            var query = await Task.Run(() => CleanerService.QueryRecycleBin());
            if (!query.Ok || query.Items <= 0)
            {
                ResetRecycleBinButton();
                _ = ShowMessage(BinStatusText, "Papierkorb ist leer", GrayBrush);
                return;
            }

            _ = ShowMessage(BinStatusText, "Papierkorb wird geleert...", _orangeBrush);
            bool emptied = await Task.Run(() => CleanerService.EmptyRecycleBin());
            ResetRecycleBinButton();

            if (!emptied)
            {
                _ = ShowMessage(BinStatusText, "Papierkorb konnte nicht vollständig geleert werden", _orangeBrush);
                return;
            }

            var result = new CleanResult(query.Bytes,
                (int)Math.Min(int.MaxValue, query.Items), 0);
            string msg = "Papierkorb wurde geleert";
            if (result.BytesFreed > 0)
                msg += $" · {FormatSize(result.BytesFreed)}";
            _ = ShowMessage(BinStatusText, msg, _greenBrush);

            if (result.FilesDeleted > 0 || result.BytesFreed > 0)
            {
                AddToTotal(result);
                RecordHistory("Papierkorb", result, "Einzeln");
            }
        }

        private void ResetRecycleBinButton()
        {
            _recycleBinPending = false;
            BinButtonIcon.Glyph = "\uE721"; // Lupe
            ToolTipService.SetToolTip(BinButton, "Zuerst scannen – danach zum Leeren erneut klicken");
            AutomationProperties.SetName(BinButton, "Papierkorb scannen, dann leeren");
        }

        private async Task FlushDnsAsync(TextBlock status, string trigger = "Einzeln")
        {
            _ = ShowMessage(status,
                CleanerService.IsElevated()
                    ? "DNS wird geleert..."
                    : "DNS wird geleert (ohne Adminrechte versucht)...",
                _blueBrush);

            var (exitCode, cancelled) = await Task.Run(() => CleanerService.FlushDnsCache());

            if (cancelled)
            {
                _ = ShowMessage(status, "Abgebrochen – keine Adminrechte erteilt", GrayBrush);
            }
            else if (exitCode == 0)
            {
                _ = ShowMessage(status, "DNS-Cache geleert", _greenBrush);
                HistoryStore.Add(new HistoryEntry(DateTimeOffset.Now, "DNS-Cache", 0, 0, 0, trigger));
            }
            else
            {
                _ = ShowMessage(status, exitCode == -1 ? "DNS-Cache konnte nicht geleert werden" : $"DNS-Cache konnte nicht geleert werden (Fehlercode {exitCode})", _orangeBrush);
            }
        }

        private async void CleanJunk_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try { await CleanDirectoryAsync(Path.GetTempPath(), JunkStatusText, "Keine weiteren Junk-Dateien", "Junk-Dateien"); }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(JunkStatusText, "Fehler beim Bereinigen", _orangeBrush); }
            finally { SetBusy(false); }
        }

        private async void BrowserButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            string browser = (sender as Button)?.Tag?.ToString() ?? "Edge";
            SetBusy(true);
            try { await CleanBrowserAsync(browser); }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(BrowserStatusText, "Fehler beim Bereinigen", _orangeBrush); }
            finally { SetBusy(false); }
        }

        /// <summary>Alter Haupt-Button: bereinigt den Cache aller erkannten Browser.</summary>
        private async void CleanBrowserAll_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try
            {
                if (_detectedBrowsers.Count == 0)
                {
                    _ = ShowMessage(BrowserStatusText, "Keine unterstützten Browser gefunden", GrayBrush);
                    return;
                }

                _ = ShowMessage(BrowserStatusText, "Alle Browser werden bereinigt...", _blueBrush);
                long bytes = 0;
                int files = 0;
                foreach (string browser in _detectedBrowsers)
                {
                    var r = await CleanBrowserAsync(browser);
                    bytes += r.BytesFreed;
                    files += r.FilesDeleted;
                }

                if (files > 0)
                {
                    string msg = $"Browser: {FormatCount(files)} Dateien gelöscht";
                    if (bytes > 0)
                        msg += $" · {FormatSize(bytes)}";
                    _ = ShowMessage(BrowserStatusText, msg, _greenBrush);
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(BrowserStatusText, "Fehler beim Bereinigen", _orangeBrush); }
            finally { SetBusy(false); }
        }

        private async void CleanExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try
            {
                string recentPath = GetRecentFolderPath();
                await CleanDirectoryAsync(recentPath, ExplorerStatusText, "Kein Explorer Verlauf vorhanden", "Explorer-Verlauf");
            }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(ExplorerStatusText, "Fehler beim Bereinigen", _orangeBrush); }
            finally { SetBusy(false); }
        }

        private async void FlushDns_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try { await FlushDnsAsync(DnsStatusText); }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(DnsStatusText, "Fehler beim Leeren", _orangeBrush); }
            finally { SetBusy(false); }
        }

        private async void EmptyBin_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try { await ScanOrEmptyRecycleBinAsync(); }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                ResetRecycleBinButton();
                _ = ShowMessage(BinStatusText, "Fehler beim Leeren", _orangeBrush);
            }
            finally { SetBusy(false); }
        }

        private async void CleanAll_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            long bytesBefore = _totalBytesFreed;
            try
            {
                AllStatusText.Text = "Junk-Dateien werden bereinigt...";
                await CleanDirectoryAsync(Path.GetTempPath(), JunkStatusText, "Keine weiteren Junk-Dateien", "Junk-Dateien", "Alle bereinigen");

                AllStatusText.Text = "Browser-Caches werden bereinigt...";
                long browserBytes = 0;
                int browserFiles = 0;
                foreach (string browser in _detectedBrowsers)
                {
                    var r = await CleanBrowserAsync(browser, "Alle bereinigen");
                    browserBytes += r.BytesFreed;
                    browserFiles += r.FilesDeleted;
                }
                if (browserFiles > 0)
                {
                    string msg = $"Browser: {FormatCount(browserFiles)} Dateien gelöscht";
                    if (browserBytes > 0)
                        msg += $" · {FormatSize(browserBytes)}";
                    _ = ShowMessage(BrowserStatusText, msg, _greenBrush);
                }

                AllStatusText.Text = "Explorer-Verlauf wird bereinigt...";
                string recentPath = GetRecentFolderPath();
                await CleanDirectoryAsync(recentPath, ExplorerStatusText, "Kein Explorer Verlauf vorhanden", "Explorer-Verlauf", "Alle bereinigen");

                // Papierkorb wird bewusst ausgelassen (erst scannen, dann bestätigen).
                AllStatusText.Text = "DNS-Cache wird geleert...";
                await FlushDnsAsync(DnsStatusText, "Alle bereinigen");

                long gained = _totalBytesFreed - bytesBefore;
                AllStatusText.Text = gained > 0
                    ? $"Fertig – {FormatSize(gained)} bereinigt"
                    : "Fertig – nichts zu bereinigen gefunden";
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                AllStatusText.Text = "Fertig – bei einem Schritt ist ein Fehler aufgetreten";
            }
            finally { SetBusy(false); }
        }

        // ------------------------------------------------------------------
        // Statusmeldungen (blenden nach 3,5 s sanft aus)
        // ------------------------------------------------------------------

        private readonly Dictionary<TextBlock, Storyboard> _fadeStoryboards = new();

        private void CancelFade(TextBlock textBlock)
        {
            if (_fadeTokens.TryGetValue(textBlock, out var oldCts))
            {
                oldCts.Cancel();
                oldCts.Dispose();
                _fadeTokens.Remove(textBlock);
            }

            // Eine laufende/gehaltene Ausblend-Animation hat Vorrang vor dem lokalen
            // Opacity-Wert – sie muss gestoppt werden, sonst bleibt der Text unsichtbar.
            if (_fadeStoryboards.TryGetValue(textBlock, out var sb))
            {
                sb.Stop();
                _fadeStoryboards.Remove(textBlock);
            }
            textBlock.Opacity = 1.0;
        }

        private void SetStatusText(TextBlock textBlock, string message, Brush brush)
        {
            textBlock.Foreground = brush;
            textBlock.Opacity = 1.0;
            textBlock.Text = message;
            EnsureContentVisible();
        }

        // Ruhige Statusanzeige: Zwischenstände ("Wird bereinigt...") erscheinen erst,
        // wenn die Aktion spürbar dauert, und bleiben dann mindestens kurz stehen.
        // So flackert bei schnellen Aktionen nichts, und bei langen sieht man,
        // dass gearbeitet wird. Wechsel werden weich überblendet.
        private const int BusyShowDelayMs = 300;   // vorher nichts anzeigen
        private const int BusyMinVisibleMs = 700;  // so lange mindestens stehen lassen
        private readonly Dictionary<TextBlock, int> _statusVersion = new();
        private readonly Dictionary<TextBlock, DateTime> _busyShownAt = new();

        private static bool IsBusyMessage(string message) => message.EndsWith("...", StringComparison.Ordinal);

        private async Task ShowMessage(TextBlock textBlock, string message, Brush brush)
        {
            int version = _statusVersion.TryGetValue(textBlock, out int v) ? v + 1 : 1;
            _statusVersion[textBlock] = version;
            bool Current() => _statusVersion.TryGetValue(textBlock, out int cur) && cur == version;

            CancelFade(textBlock);

            if (IsBusyMessage(message))
            {
                // Erst nach kurzer Wartezeit zeigen – ist die Aktion schneller fertig,
                // erscheint direkt das Ergebnis ohne Zwischenstand.
                await Task.Delay(BusyShowDelayMs);
                if (!Current()) return;
                await SwapStatusTextAsync(textBlock, message, brush);
                if (!Current()) return;
                _busyShownAt[textBlock] = DateTime.UtcNow;
                return; // Zwischenstand bleibt stehen, bis das Ergebnis kommt
            }

            // Ergebnis: Lief ein Zwischenstand, diesen erst kurz stehen lassen.
            if (_busyShownAt.TryGetValue(textBlock, out var shownAt))
            {
                int remaining = BusyMinVisibleMs - (int)(DateTime.UtcNow - shownAt).TotalMilliseconds;
                if (remaining > 0)
                {
                    await Task.Delay(remaining);
                    if (!Current()) return;
                }
                _busyShownAt.Remove(textBlock);
            }

            await SwapStatusTextAsync(textBlock, message, brush);
            if (!Current()) return;

            var cts = new CancellationTokenSource();
            _fadeTokens[textBlock] = cts;
            try
            {
                await Task.Delay(3000, cts.Token);
                await FadeAsync(textBlock, 0, 500);
                if (!Current() || cts.IsCancellationRequested) return;

                textBlock.Text = "";
                textBlock.Opacity = 1.0;
                EnsureContentVisible();

                if (_fadeTokens.TryGetValue(textBlock, out var currentCts) && currentCts == cts)
                {
                    _fadeTokens.Remove(textBlock);
                    cts.Dispose();
                }
            }
            catch (TaskCanceledException)
            {
                // Neue Meldung hat diese ersetzt – CancelFade hat bereits aufgeräumt.
            }
        }

        /// <summary>Alten Text kurz ausblenden, neuen setzen und weich einblenden.</summary>
        private async Task SwapStatusTextAsync(TextBlock textBlock, string message, Brush brush)
        {
            if (!string.IsNullOrEmpty(textBlock.Text) && textBlock.Text != message)
                await FadeAsync(textBlock, 0, 90);
            textBlock.Opacity = 0;
            SetStatusText(textBlock, message, brush);
            textBlock.Opacity = 0;
            await FadeAsync(textBlock, 1, 160);
        }
        // ------------------------------------------------------------------
        // Verlauf-Ansicht
        // ------------------------------------------------------------------

        private void RefreshHistory()
        {
            if (_activeHistorySubTab == "Clean")
                RefreshHistoryUI();
            else
                RefreshRepairHistoryUI();
        }

        private void RefreshHistoryUI()
        {
            HistoryStore.Invalidate();
            var entries = HistoryStore.Load();
            var now = DateTime.Now;

            HistoryTotalText.Text = FormatSize(HistoryStore.TotalBytes(entries));

            var monthStart = new DateTime(now.Year, now.Month, 1);
            long monthBytes = entries.Where(en => en.Timestamp.LocalDateTime >= monthStart)
                                     .Sum(en => en.BytesFreed);
            HistoryMonthText.Text = FormatSize(monthBytes);

            var last = HistoryStore.LastEntry(entries);
            HistoryLastText.Text = last == null
                ? "Noch keine"
                : last.Timestamp.LocalDateTime.ToString("dd.MM.yyyy HH:mm", DeDe);

            // Menge der letzten Bereinigung: "Alle bereinigen" und geplante Läufe
            // schreiben je Bereich einen Eintrag – die gehören zusammen (gleicher
            // Auslöser, innerhalb von 2 Minuten vor dem letzten Eintrag).
            long lastBytes = 0;
            if (last != null)
            {
                var windowStart = last.Timestamp - TimeSpan.FromMinutes(2);
                lastBytes = entries
                    .Where(en => en.Trigger == last.Trigger &&
                                 en.Timestamp >= windowStart && en.Timestamp <= last.Timestamp)
                    .Sum(en => en.BytesFreed);
            }
            HistoryLastSizeText.Text = FormatSize(lastBytes);

            RefreshHistoryChart(entries, now.Date);
            RefreshHistoryList(entries);
            _ = RefreshHistoryScheduleInfoAsync();
        }

        /// <summary>
        /// Zeigt im Verlauf die aktuell eingerichtete Planung und den nächsten
        /// Termin – direkt aus der Windows-Aufgabenplanung, damit Änderungen und
        /// "Planung entfernen" sofort sichtbar sind.
        /// </summary>
        private async Task RefreshHistoryScheduleInfoAsync()
        {
            var (exists, enabled, next) = await Task.Run(() => ScheduleManager.GetTaskInfo());
            var settings = ScheduleStore.Load();

            if (!exists)
            {
                SetTextWithFade(HistoryScheduleText, "Keine geplante Bereinigung eingerichtet");
                SetTextWithFade(HistoryScheduleNextText, "Im Tab „Planung“ kannst du eine einrichten.");
            }
            else if (!enabled)
            {
                SetTextWithFade(HistoryScheduleText, "Planung ist in der Windows-Aufgabenplanung deaktiviert");
                SetTextWithFade(HistoryScheduleNextText, "");
            }
            else
            {
                string describe = settings.Describe();
                SetTextWithFade(HistoryScheduleText, char.ToUpper(describe[0], DeDe) + describe.Substring(1));
                SetTextWithFade(HistoryScheduleNextText, next.HasValue
                    ? $"Nächste Bereinigung: {next.Value.ToString("dddd, dd.MM.yyyy HH:mm", DeDe)} Uhr"
                    : "");
            }
            HistoryScheduleNextText.Visibility = string.IsNullOrEmpty(HistoryScheduleNextText.Text)
                ? Visibility.Collapsed : Visibility.Visible;
            ShowWithFade(HistoryScheduleRemoveButton, exists);
        }

        /// <summary>Stift im Verlauf: direkt zum Planung-Tab.</summary>
        private void HistoryScheduleEdit_Click(object sender, RoutedEventArgs e) => ShowPage("Schedule");

        /// <summary>Kreuz im Verlauf: Planung entfernen, ohne den Tab zu wechseln.</summary>
        private async void HistoryScheduleRemove_Click(object sender, RoutedEventArgs e)
        {
            HistoryScheduleRemoveButton.IsEnabled = false;
            try
            {
                string result = await Task.Run(() => ScheduleManager.RemoveTask());
                if (result.StartsWith("Fehler", StringComparison.Ordinal))
                {
                    SetTextWithFade(HistoryScheduleText, "Planung konnte nicht entfernt werden");
                    SetTextWithFade(HistoryScheduleNextText, result);
                    HistoryScheduleNextText.Visibility = Visibility.Visible;
                    return;
                }
                await RefreshHistoryScheduleInfoAsync();
            }
            finally
            {
                HistoryScheduleRemoveButton.IsEnabled = true;
            }
        }

        private void RefreshRepairHistoryUI()
        {
            var entries = RepairHistoryStore.Load();
            RepairHistoryListPanel.Children.Clear();

            var lastEntries = entries.OrderByDescending(en => en.Timestamp).Take(50).ToList();
            RepairHistoryEmptyText.Visibility = lastEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearRepairHistoryButton.Visibility = lastEntries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (lastEntries.Count == 0)
                return;

            // Eine gemeinsame Karte mit Zeilen (wie eine Liste in den Windows-
            // Einstellungen): links ein farbiges Status-Symbol, daneben Werkzeuge
            // und das Kurz-Ergebnis, rechts dezent Datum und Uhrzeit.
            var list = new StackPanel();
            var listCard = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                CornerRadius = new CornerRadius(8),
                Child = list
            };

            for (int i = 0; i < lastEntries.Count; i++)
            {
                var entry = lastEntries[i];
                if (i > 0)
                {
                    list.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(56, 0, 0, 0),
                        Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"]
                    });
                }

                var (glyph, color, statusLabel) = entry.Status switch
                {
                    "Erfolg" => ("", (Brush)_greenBrush, "Erfolgreich abgeschlossen"),
                    "Abgebrochen" => ("", GrayBrush, "Abgebrochen"),
                    _ => ("", (Brush)_orangeBrush, "Mit Fehlern beendet")
                };

                var row = new Grid { Padding = new Thickness(14, 10, 14, 10), ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // Status-Symbol: runder, leicht eingefärbter Hintergrund
                var tint = color is SolidColorBrush sc
                    ? new SolidColorBrush(Color.FromArgb(38, sc.Color.R, sc.Color.G, sc.Color.B))
                    : (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
                var badge = new Border
                {
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(15),
                    Background = tint,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new FontIcon
                    {
                        Glyph = glyph,
                        FontSize = 14,
                        Foreground = color,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                ToolTipService.SetToolTip(badge, statusLabel);
                row.Children.Add(badge);

                var middle = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                middle.Children.Add(new TextBlock
                {
                    Text = entry.Tool,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                string summary = RepairSummaryLine(entry.Output) ?? statusLabel;
                var summaryText = new TextBlock
                {
                    Text = summary,
                    FontSize = 12,
                    Foreground = GrayBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                ToolTipService.SetToolTip(summaryText, summary);
                middle.Children.Add(summaryText);
                Grid.SetColumn(middle, 1);
                row.Children.Add(middle);

                var when = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                when.Children.Add(new TextBlock
                {
                    Text = entry.Timestamp.LocalDateTime.ToString("dd.MM.yyyy", DeDe),
                    FontSize = 12,
                    Foreground = PrimaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Right
                });
                when.Children.Add(new TextBlock
                {
                    Text = entry.Timestamp.LocalDateTime.ToString("HH:mm", DeDe) + " Uhr",
                    FontSize = 11,
                    Foreground = GrayBrush,
                    HorizontalAlignment = HorizontalAlignment.Right
                });
                Grid.SetColumn(when, 2);
                row.Children.Add(when);

                list.Children.Add(row);
            }

            RepairHistoryListPanel.Children.Add(listCard);
        }

        /// <summary>Kurzes Ergebnis aus der gespeicherten Ausgabe (letzte Ergebniszeile).</summary>
        private static string? RepairSummaryLine(string? output)
        {
            if (string.IsNullOrWhiteSpace(output))
                return null;
            string? found = null;
            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim().TrimStart('=', '-', ' ').Trim();
                if (line.Length < 12 || line.Length > 200 || ProgressLineRegex.IsMatch(line))
                    continue;
                if (VerdictRegex.IsMatch(line))
                    found = line;
            }
            return found;
        }
        private void RefreshHistoryChart(IReadOnlyList<HistoryEntry> entries, DateTime today)
        {
            HistoryChartGrid.Children.Clear();
            HistoryChartGrid.ColumnDefinitions.Clear();

            bool hasEntries = entries.Count > 0;
            HistoryChartGrid.Visibility = hasEntries ? Visibility.Visible : Visibility.Collapsed;
            HistoryChartEmptyText.Visibility = hasEntries ? Visibility.Collapsed : Visibility.Visible;
            if (!hasEntries)
                return;

            var totals = HistoryStore.DailyTotals(entries, 14, today);
            long max = totals.Max(t => t.Bytes);

            for (int i = 0; i < totals.Count; i++)
            {
                HistoryChartGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var (day, bytes) = totals[i];
                double barHeight = max <= 0 ? 4 : Math.Max(4, 86 * bytes / (double)max);

                var bar = new Border
                {
                    Background = AccentBrush,
                    CornerRadius = new CornerRadius(3, 3, 0, 0),
                    Height = barHeight,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                ToolTipService.SetToolTip(bar, $"{day.ToString("dd.MM.", DeDe)} · {FormatSize(bytes)}");

                var weekday = day.ToString("ddd", DeDe);
                if (weekday.Length > 2)
                    weekday = weekday.Substring(0, 2);

                var column = new StackPanel
                {
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Bottom
                };
                column.Children.Add(bar);
                column.Children.Add(new TextBlock
                {
                    Text = weekday,
                    FontSize = 10,
                    Foreground = GrayBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                });

                Grid.SetColumn(column, i);
                HistoryChartGrid.Children.Add(column);
            }
        }

        private void RefreshHistoryList(IReadOnlyList<HistoryEntry> entries)
        {
            HistoryListPanel.Children.Clear();

            var lastEntries = entries.OrderByDescending(en => en.Timestamp).Take(50).ToList();
            HistoryListEmptyText.Visibility = lastEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearCleanHistoryButton.Visibility = lastEntries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            foreach (var entry in lastEntries)
            {
                var card = new Grid
                {
                    Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 8, 14, 8),
                    ColumnSpacing = 12
                };
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(new TextBlock
                {
                    Text = entry.Category,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                string when = entry.Timestamp.LocalDateTime.ToString("dd.MM.yyyy HH:mm", DeDe);
                if (entry.Trigger == "Alle bereinigen")
                    when += " · Alle bereinigen";
                else if (entry.Trigger == "Geplant")
                    when += " · Automatisch durch Planung"; // bereits ausgeführt, nicht "anstehend"
                left.Children.Add(new TextBlock
                {
                    Text = when,
                    FontSize = 11,
                    Foreground = GrayBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                Grid.SetColumn(left, 0);
                card.Children.Add(left);

                var right = new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                right.Children.Add(new TextBlock
                {
                    Text = entry.BytesFreed > 0 ? FormatSize(entry.BytesFreed)
                         : entry.Category == AutoCleanRunner.NothingToCleanCategory ? "nichts zu löschen"
                         : "ausgeführt",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    TextAlignment = TextAlignment.Right
                });
                if (entry.FilesDeleted > 0)
                {
                    right.Children.Add(new TextBlock
                    {
                        Text = $"{FormatCount(entry.FilesDeleted)} {(entry.FilesDeleted == 1 ? "Datei" : "Dateien")}",
                        FontSize = 11,
                        Foreground = GrayBrush,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        TextAlignment = TextAlignment.Right
                    });
                }
                Grid.SetColumn(right, 1);
                card.Children.Add(right);

                HistoryListPanel.Children.Add(card);
            }
        }

        // ------------------------------------------------------------------
        // GitHub (Profilbild wird zur Laufzeit geladen – nicht eingebettet,
        // damit Änderungen am Profilbild ohne Update erscheinen)
        // ------------------------------------------------------------------

        private static readonly HttpClient _avatarClient = new() { Timeout = TimeSpan.FromSeconds(8) };

        private void GitHubButton_Click(object sender, RoutedEventArgs e) =>
            OpenUrl("https://github.com/gitAvelton");

        private void GitHubRepo_Click(object sender, RoutedEventArgs e) =>
            OpenUrl("https://github.com/gitAvelton/WindowsCleaner");

        private void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"URL öffnen fehlgeschlagen: {ex.Message}");
            }
        }

        private async Task LoadGitHubAvatarAsync()
        {
            try
            {
                byte[] data = await _avatarClient.GetByteArrayAsync("https://github.com/gitAvelton.png?size=48");
                if (data.Length == 0)
                    return;

                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(data);
                    await writer.StoreAsync();
                    await writer.FlushAsync();
                    writer.DetachStream();
                }
                stream.Seek(0);

                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                GitHubAvatarImage.Source = bitmap;
                GitHubAvatarFallback.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                // Offline oder nicht erreichbar: Fallback-Symbol bleibt sichtbar.
                Debug.WriteLine($"GitHub-Profilbild konnte nicht geladen werden: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------
        // System-Info – Hardwaredaten per WMI über EINEN PowerShell-Aufruf,
        // Windows-Version direkt aus der Registry, Betriebszeit über TickCount64.
        // ------------------------------------------------------------------

        private DispatcherTimer? _uptimeTimer;

        private static readonly (string Label, string Glyph)[] SystemInfoCards =
        {
            ("Gerätename", "\uE7F8"),       // Gerät
            ("Prozessor", "\uE950"),        // Chip
            ("Grafik", "\uE7F4"),           // Monitor
            ("Arbeitsspeicher", "\uEEA0"),  // Speicherriegel
            ("Speicher", "\uEDA2"),         // Festplatte
            ("Windows", "\uE770"),          // System
            ("Modell", "\uE977"),           // PC
            ("Betriebszeit", "\uE916")      // Stoppuhr
        };

        private void LoadSystemInfo()
        {
            SystemInfoGrid.Children.Clear();
            SystemInfoGrid.ColumnDefinitions.Clear();
            SystemInfoGrid.RowDefinitions.Clear();
            _systemInfoValueBlocks.Clear();

            // Gleicher Abstand wie die Karten im Verlauf (12).
            SystemInfoGrid.ColumnSpacing = 12;
            SystemInfoGrid.RowSpacing = 12;

            SystemInfoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SystemInfoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int rows = (SystemInfoCards.Length + 1) / 2;
            for (int i = 0; i < rows; i++)
                SystemInfoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Platzhalter sofort anzeigen, damit der Tab nie leer ist.
            for (int i = 0; i < SystemInfoCards.Length; i++)
            {
                var (label, glyph) = SystemInfoCards[i];
                var card = CreateInfoCard(label, "Wird geladen...", glyph, out var valueTb);
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                SystemInfoGrid.Children.Add(card);
                _systemInfoValueBlocks[label] = valueTb;
            }

            _ = LoadSystemInfoAsync();
        }

        private async Task LoadSystemInfoAsync()
        {
            var values = new Dictionary<string, string>();
            try
            {
                // Ein einziger PowerShell-Start statt vieler einzelner – spart mehrere Sekunden.
                const string script =
                    "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" +
                    "$cs=Get-CimInstance Win32_ComputerSystem;" +
                    "$cpu=(Get-CimInstance Win32_Processor|Select-Object -First 1).Name;" +
                    "$gpu=(Get-CimInstance Win32_VideoController|Where-Object{$_.Name -and $_.Name -notlike '*Remote*' -and $_.Name -notlike '*Basic*' -and $_.Name -notlike '*Microsoft*'}|Select-Object -First 1).Name;" +
                    "$disk=(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3'|Measure-Object -Property Size -Sum).Sum;" +
                    "'CPU='+$cpu;'GPU='+$gpu;'RAM='+$cs.TotalPhysicalMemory;'DISK='+$disk;'MODEL='+$cs.Model;'MANU='+$cs.Manufacturer";

                string output = await RunPsAsync(script);
                foreach (string line in output.Split('\n'))
                {
                    int idx = line.IndexOf('=');
                    if (idx > 0)
                        values[line[..idx].Trim()] = line[(idx + 1)..].Trim();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"System-Info konnte nicht geladen werden: {ex.Message}");
            }

            string Get(string key) => values.TryGetValue(key, out var v) ? v : "";

            string platform = "Unbekannt";
            string model = Get("MODEL");
            if (!string.IsNullOrWhiteSpace(model) &&
                model is not ("System Product Name" or "Default string" or "To be filled by O.E.M."))
            {
                string manu = Get("MANU");
                platform = (!string.IsNullOrWhiteSpace(manu) && !model.StartsWith(manu, StringComparison.OrdinalIgnoreCase))
                    ? $"{manu} {model}" : model;
            }

            var items = new Dictionary<string, string>
            {
                ["Gerätename"] = Environment.MachineName,
                ["Prozessor"] = ValueOrUnknown(Get("CPU")),
                ["Grafik"] = ValueOrUnknown(Get("GPU")),
                ["Arbeitsspeicher"] = long.TryParse(Get("RAM"), out long ram) && ram > 0 ? FormatSize(ram) : "Unbekannt",
                ["Speicher"] = FormatDriveSpace(long.TryParse(Get("DISK"), out long disk) ? disk : 0),
                ["Windows"] = GetWindowsVersion(),
                ["Modell"] = platform,
                ["Betriebszeit"] = FormatUptime(GetUptime())
            };

            // Wir sind nach dem await wieder im UI-Thread.
            foreach (var kvp in items)
            {
                if (_systemInfoValueBlocks.TryGetValue(kvp.Key, out var valueTb))
                    valueTb.Text = kvp.Value;
            }

            StartUptimeTimer();
        }

        private static string ValueOrUnknown(string value) =>
            string.IsNullOrWhiteSpace(value) ? "Unbekannt" : value.Trim();

        private static async Task<string> RunPsAsync(string script)
        {
            try
            {
                // -EncodedCommand: keine Probleme mit Anführungszeichen im Skript.
                string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8
                };
                using var proc = Process.Start(psi);
                if (proc == null) return "";

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var outputTask = proc.StandardOutput.ReadToEndAsync(timeout.Token);
                _ = proc.StandardError.ReadToEndAsync(timeout.Token);
                try
                {
                    await proc.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return "";
                }
                return (await outputTask).Trim();
            }
            catch { return ""; }
        }

        /// <summary>Liest die Windows-Version direkt aus der Registry (schnell, ohne PowerShell).</summary>
        private static string GetWindowsVersion()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key == null) return "Unbekannt";

                string productName = key.GetValue("ProductName") as string ?? "";
                string editionId = key.GetValue("EditionID") as string ?? "";
                string displayVersion = key.GetValue("DisplayVersion") as string ?? "";
                int.TryParse(key.GetValue("CurrentBuildNumber") as string, out int build);

                if (build >= 10240)
                {
                    string name = build >= 22000 ? "Windows 11" : "Windows 10";
                    string edition = editionId switch
                    {
                        "Core" or "CoreSingleLanguage" or "CoreCountrySpecific" or "CoreN" => "Home",
                        "Professional" or "ProfessionalN" => "Pro",
                        "ProfessionalWorkstation" => "Pro for Workstations",
                        "ProfessionalEducation" => "Pro Education",
                        "Enterprise" or "EnterpriseN" or "EnterpriseS" => "Enterprise",
                        "Education" or "EducationN" => "Education",
                        _ => ""
                    };
                    string text = string.IsNullOrEmpty(edition) ? name : $"{name} {edition}";
                    if (!string.IsNullOrEmpty(displayVersion))
                        text += $" {displayVersion}";
                    return $"{text} (Build {build})";
                }
                return string.IsNullOrWhiteSpace(productName) ? "Unbekannt" : productName;
            }
            catch { return "Unbekannt"; }
        }

        private static TimeSpan GetUptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

        private void StartUptimeTimer()
        {
            if (_uptimeTimer != null) return;
            _uptimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _uptimeTimer.Tick += (s, e) =>
            {
                // Nur aktualisieren, wenn der Tab sichtbar ist.
                if (SystemInfoPage.Visibility == Visibility.Visible &&
                    _systemInfoValueBlocks.TryGetValue("Betriebszeit", out var valueTb))
                    valueTb.Text = FormatUptime(GetUptime());
            };
            _uptimeTimer.Start();
        }

        private Border CreateInfoCard(string label, string value, string glyph, out TextBlock valueBlock)
        {
            var border = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10)
            };

            var panel = new StackPanel { Spacing = 4 };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, Foreground = PrimaryBrush, VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = PrimaryBrush, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(header);

            valueBlock = new TextBlock
            {
                Text = value,
                FontSize = 14,
                Foreground = GrayBrush,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            panel.Children.Add(valueBlock);

            border.Child = panel;
            return border;
        }

        private static string FormatDriveSpace(long bytes)
        {
            if (bytes <= 0) return "Unbekannt";
            if (bytes >= 1000L * 1024 * 1024 * 1024)
                return $"{(bytes / (1024.0 * 1024 * 1024 * 1024)).ToString("N2", DeDe)} TB";
            return FormatSize(bytes);
        }

        private static string FormatUptime(TimeSpan ts)
        {
            int days = (int)ts.TotalDays;
            string time = $"{ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
            return days switch
            {
                0 => time,
                1 => $"1 Tag, {time}",
                _ => $"{days} Tage, {time}"
            };
        }

        // ------------------------------------------------------------------
        // Reparatur-Tab
        // ------------------------------------------------------------------

        private void LoadRepairHistoryState()
        {
            // CheckBox-Zustände laden (persistiert in Settings)
            var settings = ScheduleStore.Load();
            DismCheckBox.IsChecked = settings.RepairDism;
            SfcCheckBox.IsChecked = settings.RepairSfc;
            ChkdskCheckBox.IsChecked = settings.RepairChkdsk;
        }

        private void SaveRepairSelections()
        {
            var settings = ScheduleStore.Load();
            settings.RepairDism = DismCheckBox.IsChecked ?? false;
            settings.RepairSfc = SfcCheckBox.IsChecked ?? false;
            settings.RepairChkdsk = ChkdskCheckBox.IsChecked ?? false;
            ScheduleStore.Save(settings);
        }

        private void SetRepairRunning(bool running, string? progressText = null, double? progressValue = null)
        {
            _isRepairRunning = running;
            RepairScanButton.IsEnabled = !running;
            RepairFixButton.IsEnabled = !running;
            DismCheckBox.IsEnabled = !running;
            SfcCheckBox.IsEnabled = !running;
            ChkdskCheckBox.IsEnabled = !running;

            RepairProgressRow.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            if (progressValue.HasValue)
                SetRepairProgress(progressValue.Value);

            if (running)
            {
                CancelFade(RepairProgressText);
                RepairProgressText.Foreground = GrayBrush;
                RepairProgressText.Visibility = Visibility.Visible;
                RepairProgressText.Text = progressText ?? "";
            }
            else
            {
                RepairProgressText.Text = "";
                RepairProgressText.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>Setzt Leiste und Prozentzahl daneben.</summary>
        private void SetRepairProgress(double value)
        {
            value = Math.Clamp(value, 0, 100);
            RepairProgressBar.Value = value;
            RepairProgressPercentText.Text = $"{Math.Floor(value):0} %";
        }

        private void RepairScan_Click(object sender, RoutedEventArgs e) => _ = RunRepairAsync(fix: false);

        private void RepairFix_Click(object sender, RoutedEventArgs e) => _ = RunRepairAsync(fix: true);

        /// <summary>
        /// Führt die angehakten Werkzeuge nacheinander aus. Scan = nur prüfen
        /// (DISM /CheckHealth, SFC /VERIFYONLY, CHKDSK /scan), Reparieren =
        /// DISM /RestoreHealth, SFC /SCANNOW, CHKDSK /F /R beim Neustart.
        /// </summary>
        private async Task RunRepairAsync(bool fix)
        {
            if (_isRepairRunning) return;

            var tools = new List<string>();
            if (DismCheckBox.IsChecked == true) tools.Add("DISM");
            if (SfcCheckBox.IsChecked == true) tools.Add("SFC");
            if (ChkdskCheckBox.IsChecked == true) tools.Add("CHKDSK");

            if (tools.Count == 0)
            {
                RepairProgressText.Visibility = Visibility.Visible;
                _ = ShowMessage(RepairProgressText, "Bitte mindestens ein Werkzeug auswählen.", _orangeBrush);
                return;
            }

            string mode = fix ? "Reparatur" : "Scan";
            _repairCts = new CancellationTokenSource();
            var token = _repairCts.Token;
            SetRepairRunning(true, $"{mode} wird vorbereitet...", 0);
            SaveRepairSelections();

            var sections = new List<string>();
            var results = new List<(string Tool, RepairToolResult Result)>();
            int succeeded = 0;
            bool cancelled = false;

            // Fortschritt kommt aus der echten Ausgabe der Werkzeuge (Prozentwerte).
            // Nur wenn ein Werkzeug gar keine Prozente meldet, wird langsam geschätzt.
            int index = 0;
            double current = 0;

            try
            {
                foreach (string tool in tools)
                {
                    if (token.IsCancellationRequested) { cancelled = true; break; }

                    double baseProgress = index * 100.0 / tools.Count;
                    double span = 100.0 / tools.Count;
                    current = baseProgress;
                    index++;

                    string label = tool == "CHKDSK" && fix
                        ? $"CHKDSK wird geplant ({index}/{tools.Count})..."
                        : $"{tool} {mode} läuft ({index}/{tools.Count}) – das kann einige Minuten dauern...";
                    SetRepairRunning(true, label, baseProgress);

                    bool realProgress = false;
                    var toolProgress = new Progress<double>(pct =>
                    {
                        // Wird im UI-Thread aufgerufen (Progress<T> merkt sich den Kontext).
                        realProgress = true;
                        current = Math.Max(current, baseProgress + span * pct / 100.0);
                        SetRepairProgress(current);
                    });

                    Task<RepairToolResult> work = tool switch
                    {
                        "DISM" => RepairService.RunDismAsync(fix, token, toolProgress),
                        "SFC" => RepairService.RunSfcAsync(fix, token, toolProgress),
                        _ => fix ? RepairService.ScheduleChkdskAsync(token) : RepairService.RunChkdskScanAsync(token, toolProgress)
                    };

                    while (!work.IsCompleted)
                    {
                        await Task.WhenAny(work, Task.Delay(500));
                        if (realProgress) continue;
                        // Keine Prozentangabe vom Werkzeug: vorsichtig schätzen, ohne das Ende zu erreichen.
                        current += (baseProgress + span * 0.95 - current) * 0.02;
                        SetRepairProgress(current);
                    }

                    RepairToolResult result;
                    try
                    {
                        result = await work;
                    }
                    catch (Exception ex)
                    {
                        result = new RepairToolResult(false, false, -1, ex.Message);
                    }

                    current = baseProgress + span;
                    SetRepairProgress(current);

                    results.Add((tool, result));
                    if (result.Cancelled)
                    {
                        sections.Add($"{tool}: {result.Output}");
                        cancelled = true;
                        break;
                    }

                    if (result.Success) succeeded++;
                    string status = result.Success ? "Erfolgreich abgeschlossen." : $"Fehler (Exit-Code {result.ExitCode}).";
                    string body = TruncateOutput(result.Output);
                    sections.Add(string.IsNullOrWhiteSpace(body) ? $"{tool}: {status}" : $"{tool}: {status}\n\n{body}");
                }
            }
            finally
            {
                SetRepairRunning(false);
                _repairCts?.Dispose();
                _repairCts = null;
            }

            string title = fix ? "Reparatur-Ergebnisse" : "Scan-Ergebnisse";
            string text = string.Join("\n\n---\n\n", sections);

            string overall = cancelled ? "Abgebrochen"
                : succeeded == tools.Count ? "Erfolg"
                : succeeded == 0 ? "Fehler"
                : "Teilweise";
            RepairHistoryStore.Add(new RepairHistoryEntry(DateTimeOffset.Now, $"{mode}: {string.Join(", ", tools)}", overall, text));

            await ShowDialogAsync(new ContentDialog
            {
                Title = title,
                Content = new ScrollViewer
                {
                    // So hoch, dass der Dialog nie unter die Titelleiste
                    // (Minimieren/Maximieren/Schließen) reicht.
                    MaxHeight = GetDialogContentMaxHeight(),
                    // Kein Extra-Abstand rechts: Die Karten haben links und rechts den
                    // gleichen Abstand zum Dialogrand. Die Scrollleiste legt sich
                    // (wie überall in Windows 11) nur schmal über den Rand.
                    Padding = new Thickness(0),
                    Content = BuildRepairResultView(results)
                },
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close
            });
        }

        /// <summary>
        /// Platz für den Inhalt eines Dialogs: Fensterhöhe minus Titelleiste (32),
        /// Dialog-Titel, Button-Leiste und Ränder. Mindestens 160.
        /// </summary>
        private double GetDialogContentMaxHeight()
        {
            double windowHeight = (this.Content as FrameworkElement)?.ActualHeight ?? 600;
            const double titleBar = 32, dialogChrome = 190;
            return Math.Max(160, windowHeight - titleBar - dialogChrome);
        }

        private static readonly System.Text.RegularExpressions.Regex KbLineRegex =
            new(@"^\s*(\d[\d.,\s]*)\s*KB\s+(.+)$", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex NumberLineRegex =
            new(@"^\s*(\d[\d.,]*)\s+(.+)$", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex ProgressLineRegex =
            new(@"(^\s*\[[=\s\d.,%]*\]\s*$)|(\d{1,3}\s*%\s*(abgeschlossen|complete))",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex PhaseHeadingRegex =
            new(@"^(Phase|Stage)\s+\d+\s*:", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex DurationLineRegex =
            new(@"^(?:Phasendauer|Stage duration)\s*\((.+)\)\s*:\s*([\d.,]+)\s*(Millisekunden|Sekunden|milliseconds|seconds)\.?$",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex VerdictRegex =
            new(@"keine|kein |erfolgreich|gefunden|festgestellt|erkannt|beschädigt|repariert|geplant|reparierbar|no problems|found|successfully|corrupt|repaired|violation",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// Baut die Ergebnisansicht: je Werkzeug eine Karte mit Name, farbigem
        /// Status, hervorgehobenem Ergebnis und den Details. KB-Angaben von
        /// CHKDSK werden in MB/GB umgerechnet, große Zahlen mit Tausenderpunkten.
        /// </summary>
        private FrameworkElement BuildRepairResultView(List<(string Tool, RepairToolResult Result)> results)
        {
            var root = new StackPanel { Spacing = 12 };

            foreach (var (tool, result) in results)
            {
                var card = new StackPanel { Spacing = 8 };
                var border = new Border
                {
                    Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 12, 14, 12),
                    Child = card
                };

                // Kopf: Werkzeug + farbiger Status
                var head = new Grid { ColumnSpacing = 10 };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(new TextBlock
                {
                    Text = tool,
                    FontSize = 18,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });

                string glyph, label;
                Brush brush;
                if (result.Cancelled) { glyph = ""; label = "Abgebrochen"; brush = GrayBrush; }
                else if (result.Success) { glyph = ""; label = "Erfolgreich abgeschlossen"; brush = _greenBrush; }
                else { glyph = ""; label = $"Fehler (Exit-Code {result.ExitCode})"; brush = _orangeBrush; }

                var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                status.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = brush });
                status.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = brush });
                Grid.SetColumn(status, 1);
                head.Children.Add(status);
                card.Children.Add(head);

                var lines = (result.Output ?? string.Empty)
                    .Split('\n')
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !ProgressLineRegex.IsMatch(l))
                    .ToList();

                // Ergebnis hervorheben: Zeilen mit einer Aussage (keine Fehler gefunden, repariert …).
                var verdicts = lines.Where(l => VerdictRegex.IsMatch(l) && !KbLineRegex.IsMatch(l)).TakeLast(3).ToList();
                if (verdicts.Count > 0)
                {
                    card.Children.Add(new Border
                    {
                        Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 8, 10, 8),
                        Child = new TextBlock
                        {
                            Text = string.Join("\n", verdicts),
                            FontSize = 14,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = PrimaryBrush,
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true
                        }
                    });
                }

                // Details (KB → MB/GB, Zahlen mit Tausenderpunkten)
                var details = lines.Except(verdicts).ToList();
                if (details.Count > 40)
                    details = details.TakeLast(40).ToList();
                if (details.Count > 0)
                {
                    // Trennlinie + Überschrift "Details"
                    card.Children.Add(new Border
                    {
                        Height = 1,
                        Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
                        Margin = new Thickness(0, 6, 0, 2)
                    });
                    card.Children.Add(new TextBlock
                    {
                        Text = "DETAILS",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        CharacterSpacing = 60,
                        Foreground = GrayBrush
                    });

                    // Abschnitte: allgemeine Zeilen, dann je Phase ein eigener Block.
                    StackPanel? section = null;
                    Grid? rows = null;
                    int row = 0;

                    void StartSection(string? heading)
                    {
                        section = new StackPanel { Spacing = 6 };
                        if (heading != null)
                        {
                            section.Margin = new Thickness(0, card.Children.Count > 0 ? 8 : 0, 0, 0);
                            section.Children.Add(new TextBlock
                            {
                                Text = heading,
                                FontSize = 13,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = PrimaryBrush,
                                TextWrapping = TextWrapping.Wrap
                            });
                        }
                        // Spalte 1: Wert (rechtsbündig, fett) – Spalte 2: Beschreibung
                        rows = new Grid { ColumnSpacing = 14, RowSpacing = 4 };
                        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
                        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        section.Children.Add(rows);
                        row = 0;
                        card.Children.Add(section);
                    }

                    void AddRow(string? value, string description)
                    {
                        if (rows == null) StartSection(null);
                        rows!.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        if (value != null)
                        {
                            var v = new TextBlock
                            {
                                Text = value,
                                FontSize = 12,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = PrimaryBrush,
                                HorizontalAlignment = HorizontalAlignment.Right,
                                TextAlignment = TextAlignment.Right
                            };
                            Grid.SetRow(v, row);
                            rows.Children.Add(v);
                        }
                        var d = new TextBlock
                        {
                            Text = description,
                            FontSize = 12,
                            Foreground = value != null ? PrimaryBrush : GrayBrush,
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true
                        };
                        Grid.SetRow(d, row);
                        if (value != null) Grid.SetColumn(d, 1);
                        else Grid.SetColumnSpan(d, 2);
                        rows.Children.Add(d);
                        row++;
                    }

                    foreach (string line in details)
                    {
                        // "Phase 1: …" / "Stage 1: …" → neue Überschrift
                        if (PhaseHeadingRegex.IsMatch(line))
                        {
                            StartSection(line.TrimEnd('.', '…', ' '));
                            continue;
                        }

                        // "Phasendauer (…): 14.15 Sekunden" → "14,15 s" + Beschreibung
                        var dur = DurationLineRegex.Match(line);
                        if (dur.Success && double.TryParse(dur.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount))
                        {
                            bool ms = dur.Groups[3].Value.StartsWith("milli", StringComparison.OrdinalIgnoreCase);
                            AddRow($"{amount.ToString("0.##", DeDe)} {(ms ? "ms" : "s")}", $"Dauer: {dur.Groups[1].Value}");
                            continue;
                        }

                        // "999123456 KB Speicherplatz …" → "952,9 GB"
                        var kb = KbLineRegex.Match(line);
                        if (kb.Success && long.TryParse(StripNumber(kb.Groups[1].Value), out long kbValue))
                        {
                            AddRow(FormatSize(kbValue * 1024), kb.Groups[2].Value);
                            continue;
                        }

                        // "1467648 Datensätze verarbeitet." → "1.467.648"
                        var num = NumberLineRegex.Match(line);
                        if (num.Success && long.TryParse(StripNumber(num.Groups[1].Value), out long n))
                        {
                            AddRow(n.ToString("N0", DeDe), num.Groups[2].Value);
                            continue;
                        }

                        AddRow(null, line);
                    }
                }

                root.Children.Add(border);
            }

            return root;
        }

        /// <summary>"1.234.567" / "1,234,567" / "1 234 567" → "1234567".</summary>
        private static string StripNumber(string s) => new string(s.Where(char.IsDigit).ToArray());

        private static string TruncateOutput(string output, int maxLines = 30)
        {
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length <= maxLines) return output.Trim();
            return string.Join("\n", lines.TakeLast(maxLines)) + $"\n... ({lines.Length - maxLines} frühere Zeilen ausgeblendet)";
        }

        /// <summary>
        /// Zeigt einen Dialog an. WinUI erlaubt nur einen offenen ContentDialog –
        /// weitere warten, statt eine Ausnahme auszulösen.
        /// </summary>
        private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
        {
            await _dialogLock.WaitAsync();
            try
            {
                if (this.Content?.XamlRoot == null)
                    return ContentDialogResult.None;
                dialog.XamlRoot = this.Content.XamlRoot;
                return await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Dialog konnte nicht angezeigt werden: {ex.Message}");
                return ContentDialogResult.None;
            }
            finally
            {
                _dialogLock.Release();
            }
        }

        private void ShowRepairHistory_Click(object sender, RoutedEventArgs e) =>
            ShowPage("History", "Repair");

        // ------------------------------------------------------------------
        // Planung (geplante Bereinigung)
        // ------------------------------------------------------------------

        private void LoadScheduleState()
        {
            var settings = ScheduleStore.Load();
            ScheduleJunkCheckBox.IsChecked = settings.CleanJunk;
            ScheduleBrowserCheckBox.IsChecked = settings.CleanBrowser;
            ScheduleExplorerCheckBox.IsChecked = settings.CleanExplorer;
            ScheduleDnsCheckBox.IsChecked = settings.CleanDns;
            ScheduleRecycleBinCheckBox.IsChecked = settings.CleanRecycleBin;

            // Tage 1–31 einmalig eintragen.
            if (ScheduleMonthDayComboBox.Items.Count == 0)
            {
                for (int d = 1; d <= 31; d++)
                    ScheduleMonthDayComboBox.Items.Add(new ComboBoxItem { Content = $"{d}.", Tag = d });
            }

            SelectComboByTag(ScheduleIntervalComboBox, settings.Interval);
            SelectComboByTag(ScheduleWeekdayComboBox, settings.WeeklyDay.ToString());
            ScheduleMonthDayComboBox.SelectedIndex = Math.Clamp(settings.MonthlyDay, 1, 31) - 1;
            if (ScheduleHourComboBox.Items.Count == 0)
            {
                for (int h = 0; h < 24; h++)
                    ScheduleHourComboBox.Items.Add(new ComboBoxItem { Content = h.ToString("00"), Tag = h });
                for (int m = 0; m < 60; m++)
                    ScheduleMinuteComboBox.Items.Add(new ComboBoxItem { Content = m.ToString("00"), Tag = m });
            }
            ScheduleHourComboBox.SelectedIndex = settings.TimeOfDay.Hours;
            ScheduleMinuteComboBox.SelectedIndex = settings.TimeOfDay.Minutes;
            UpdateScheduleDetailVisibility();

            _ = RefreshScheduleStatusAsync(settings);
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            foreach (var obj in combo.Items)
            {
                if (obj is ComboBoxItem item && item.Tag?.ToString() == tag)
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
        }

        private void ScheduleInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
            => UpdateScheduleDetailVisibility();

        /// <summary>Wochentag nur bei "Wöchentlich", Tag im Monat nur bei "Monatlich".</summary>
        private void UpdateScheduleDetailVisibility()
        {
            // Wird schon während InitializeComponent ausgelöst – dann gibt es die Felder noch nicht.
            if (ScheduleWeekdayComboBox == null || ScheduleMonthDayComboBox == null || ScheduleDetailGrid == null ||
                ScheduleWeekdayLabel == null || ScheduleMonthDayLabel == null)
                return;

            string interval = (ScheduleIntervalComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Weekly";
            var weekly = interval == "Weekly" ? Visibility.Visible : Visibility.Collapsed;
            var monthly = interval == "Monthly" ? Visibility.Visible : Visibility.Collapsed;
            // Beide Beschriftungen bleiben im Layout (nur unsichtbar), damit die
            // Beschriftungsspalte immer gleich breit ist und die Felder nicht springen.
            ScheduleWeekdayLabel.Opacity = interval == "Weekly" ? 1 : 0;
            ScheduleMonthDayLabel.Opacity = interval == "Monthly" ? 1 : 0;
            ScheduleWeekdayComboBox.Visibility = weekly;
            ScheduleMonthDayComboBox.Visibility = monthly;

            // Bei "Täglich" gibt es keine dritte Zeile: Höhe 0 und den Zeilenabstand
            // davor ausgleichen, damit unten in der Karte kein leerer Platz bleibt.
            // Die Beschriftungen bleiben gemessen, die Spaltenbreite ändert sich also nicht.
            bool daily = interval == "Daily";
            ScheduleDetailGrid.RowDefinitions[2].Height = daily ? new GridLength(0) : GridLength.Auto;
            ScheduleDetailGrid.Margin = new Thickness(0, 6, 0, daily ? -ScheduleDetailGrid.RowSpacing : 0);
        }

        /// <summary>Zeigt an, ob die Aufgabe in der Windows-Aufgabenplanung wirklich aktiv ist.</summary>
        private async Task RefreshScheduleStatusAsync(ScheduleSettings settings, bool keepStatusText = false)
        {
            bool exists = await Task.Run(() => ScheduleManager.TaskExists());
            bool active = exists && await Task.Run(() => ScheduleManager.IsTaskActive());

            // "Planung entfernen" gibt es nur, wenn auch eine Planung eingerichtet ist.
            ShowWithFade(ScheduleRemoveButton, exists);
            // Grünes Häkchen + "Aktiv" neben dem Titel (wie "Erfolgreich abgeschlossen" im Scan-Ergebnis).
            ShowWithFade(ScheduleActiveBadge, active);

            // Rechts daneben: wann bereinigt wird (grau) + Info-Symbol.
            SetTextWithFade(ScheduleSummaryText, active
                ? settings.DescribeShort()
                : exists
                    ? "In der Aufgabenplanung deaktiviert"
                    : "Keine Planung eingerichtet");
            string tooltip = settings.Interval == "Monthly" && settings.MonthlyDay > 28
                ? "Der letzte verpasste Termin wird nachgeholt.\nIn Monaten ohne diesen Tag wird am letzten Tag des Monats bereinigt."
                : "Der letzte verpasste Termin wird nachgeholt.";
            ToolTipService.SetToolTip(ScheduleInfoIcon, tooltip);
            ShowWithFade(ScheduleInfoIcon, active);

            if (!keepStatusText)
                HideScheduleStatus();
        }

        // Statuszeile unter der Karte: nur für kurze Meldungen sichtbar, sonst
        // eingeklappt – so passt die Seite ohne Scrollen ins Fenster.
        private void SetScheduleStatus(string message, Brush brush)
        {
            CancelFade(ScheduleStatusText);
            ScheduleStatusText.Foreground = brush;
            ScheduleStatusText.Visibility = Visibility.Visible;
            ScheduleStatusText.Text = message;
            FadeIn(ScheduleStatusText);
        }

        private void HideScheduleStatus()
        {
            CancelFade(ScheduleStatusText);
            ScheduleStatusText.Text = "";
            ScheduleStatusText.Visibility = Visibility.Collapsed;
        }

        private int _savedFlashId;

        /// <summary>
        /// "Planung speichern" blendet weich zu einem grünen Häkchen mit
        /// "Gespeichert" über und nach kurzer Zeit wieder zurück. Die Breite des
        /// Buttons bleibt dabei gleich, nur der Inhalt wird überblendet.
        /// </summary>
        private async Task FlashScheduleSavedAsync()
        {
            int id = ++_savedFlashId;
            ScheduleApplyButton.MinWidth = ScheduleApplyButton.ActualWidth;

            await FadeAsync(ScheduleApplyContent, 0, 120);
            if (id != _savedFlashId) return;
            ScheduleApplyIcon.Glyph = "";
            ScheduleApplyIcon.Foreground = _greenBrush;
            ScheduleApplyText.Text = "Gespeichert";
            await FadeAsync(ScheduleApplyContent, 1, 180);

            await Task.Delay(1600);
            if (id != _savedFlashId) return; // erneut gespeichert – neuer Durchlauf übernimmt

            await FadeAsync(ScheduleApplyContent, 0, 160);
            if (id != _savedFlashId) return;
            ScheduleApplyIcon.Glyph = "";
            ScheduleApplyIcon.ClearValue(FontIcon.ForegroundProperty);
            ScheduleApplyText.Text = "Planung speichern";
            await FadeAsync(ScheduleApplyContent, 1, 180);
            ScheduleApplyButton.ClearValue(FrameworkElement.MinWidthProperty);
        }

        // Einheitliche Einblendung im ganzen Programm (gleiches Tempo wie die
        // Statusmeldungen im Bereinigen-Tab).
        private const int FadeInMs = 160;

        /// <summary>Element sichtbar machen und weich einblenden (nur wenn es vorher verborgen war).</summary>
        private void ShowWithFade(UIElement element, bool visible)
        {
            bool wasVisible = element.Visibility == Visibility.Visible;
            element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible && !wasVisible)
                FadeIn(element);
        }

        /// <summary>Text setzen und – falls er sich ändert – weich einblenden.</summary>
        private void SetTextWithFade(TextBlock textBlock, string text)
        {
            if (textBlock.Text == text)
                return;
            textBlock.Text = text;
            if (!string.IsNullOrEmpty(text))
                FadeIn(textBlock);
        }

        private void FadeIn(UIElement element)
        {
            element.Opacity = 0;
            _ = FadeAsync(element, 1, FadeInMs);
        }

        /// <summary>Blendet ein Element weich auf die Ziel-Deckkraft (mit sanfter Kurve).</summary>
        private Task FadeAsync(UIElement element, double to, int milliseconds)
        {
            var tcs = new TaskCompletionSource<bool>();
            var anim = new DoubleAnimation
            {
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, element);
            Storyboard.SetTargetProperty(anim, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            // Statustexte: Animation merken, damit eine neue Meldung sie stoppen kann
            // (CancelFade). Ein gestoppter Storyboard meldet kein "Completed".
            var tracked = element as TextBlock;
            if (tracked != null)
                _fadeStoryboards[tracked] = sb;
            sb.Completed += (s, e) =>
            {
                // Endwert festschreiben und Animation lösen.
                sb.Stop();
                element.Opacity = to;
                if (tracked != null && _fadeStoryboards.TryGetValue(tracked, out var cur) && cur == sb)
                    _fadeStoryboards.Remove(tracked);
                tcs.TrySetResult(true);
            };
            sb.Begin();
            return tcs.Task;
        }

        private async void ScheduleApply_Click(object sender, RoutedEventArgs e)
        {
            ScheduleApplyButton.IsEnabled = false;
            ScheduleRemoveButton.IsEnabled = false;
            try
            {
                var settings = ScheduleStore.Load();
                settings.CleanJunk = ScheduleJunkCheckBox.IsChecked ?? false;
                settings.CleanBrowser = ScheduleBrowserCheckBox.IsChecked ?? false;
                settings.CleanExplorer = ScheduleExplorerCheckBox.IsChecked ?? false;
                settings.CleanDns = ScheduleDnsCheckBox.IsChecked ?? false;
                settings.CleanRecycleBin = ScheduleRecycleBinCheckBox.IsChecked ?? false;
                settings.Interval = (ScheduleIntervalComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Weekly";
                int hour = (ScheduleHourComboBox.SelectedItem as ComboBoxItem)?.Tag is int hh ? hh : 3;
                int minute = (ScheduleMinuteComboBox.SelectedItem as ComboBoxItem)?.Tag is int mm ? mm : 0;
                settings.TimeOfDay = new TimeSpan(hour, minute, 0);
                if (Enum.TryParse((ScheduleWeekdayComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out DayOfWeek day))
                    settings.WeeklyDay = day;
                if ((ScheduleMonthDayComboBox.SelectedItem as ComboBoxItem)?.Tag is int monthDay)
                    settings.MonthlyDay = monthDay;

                // Nur DNS braucht Adminrechte – der Papierkorb gehört dem Benutzer.
                settings.RunWithHighestPrivileges = settings.CleanDns;

                ScheduleStore.Save(settings);

                HideScheduleStatus();

                string result = await Task.Run(() => ScheduleManager.CreateOrUpdateTask(settings));
                await RefreshScheduleStatusAsync(settings, keepStatusText: true);

                if (result.StartsWith("Geplante Bereinigung eingerichtet", StringComparison.Ordinal))
                    _ = FlashScheduleSavedAsync();   // Bestätigung direkt im Button
                else if (result.StartsWith("Fehler", StringComparison.Ordinal))
                    SetScheduleStatus(result, _orangeBrush);
                else
                    SetScheduleStatus(result, GrayBrush); // z. B. "keine Bereiche gewählt"
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                SetScheduleStatus($"Fehler beim Speichern der Planung: {ex.Message}", _orangeBrush);
            }
            finally
            {
                ScheduleApplyButton.IsEnabled = true;
                ScheduleRemoveButton.IsEnabled = true;
            }
        }

        private async void ScheduleRemove_Click(object sender, RoutedEventArgs e)
        {
            ScheduleApplyButton.IsEnabled = false;
            ScheduleRemoveButton.IsEnabled = false;
            try
            {
                HideScheduleStatus();

                string result = await Task.Run(() => ScheduleManager.RemoveTask());
                await RefreshScheduleStatusAsync(ScheduleStore.Load(), keepStatusText: true);
                // Erfolg sieht man oben ("Keine Planung eingerichtet") und am
                // verschwundenen Button – nur Fehler werden als Text gezeigt.
                if (result.StartsWith("Fehler", StringComparison.Ordinal))
                    SetScheduleStatus(result, _orangeBrush);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                SetScheduleStatus($"Fehler beim Entfernen der Planung: {ex.Message}", _orangeBrush);
            }
            finally
            {
                ScheduleApplyButton.IsEnabled = true;
                ScheduleRemoveButton.IsEnabled = true;
            }
        }

        // ------------------------------------------------------------------
        // Update-Check mit drehendem Pfeil
        // ------------------------------------------------------------------

        /// <summary>
        /// Dreht das Update-Symbol genau eine volle Umdrehung. Ist die Prüfung
        /// danach noch nicht fertig, dreht es weiter – immer in ganzen Umdrehungen,
        /// erst dann erscheint das Ergebnis.
        /// </summary>
        private async Task SpinUntilAsync(Task work)
        {
            do
            {
                var done = new TaskCompletionSource<bool>();
                var storyboard = new Storyboard();
                var anim = new DoubleAnimation
                {
                    From = 0,
                    To = -360,
                    Duration = new Duration(TimeSpan.FromMilliseconds(800))
                };
                Storyboard.SetTarget(anim, UpdateCheckRotation);
                Storyboard.SetTargetProperty(anim, "Angle");
                storyboard.Children.Add(anim);
                storyboard.Completed += (s, e) => done.TrySetResult(true);
                storyboard.Begin();
                await done.Task;
                storyboard.Stop();
                UpdateCheckRotation.Angle = 0;
            }
            while (!work.IsCompleted);
        }

        private void StopUpdateSpin()
        {
            UpdateCheckRotation.Angle = 0;
            UpdateCheckIcon.Visibility = Visibility.Visible; // Icon bleibt sichtbar
            CheckUpdateButton.IsEnabled = true;
        }

        // ------------------------------------------------------------------
        // Einstellungen-Aktionen
        // ------------------------------------------------------------------

        // ------------------------------------------------------------------
        // Verlauf löschen (Tab "Verlauf" → Bereinigen / Reparatur)
        // ------------------------------------------------------------------

        private async void ClearCleanHistory_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "Bereinigungsverlauf löschen?",
                Content = "Alle bisherigen Einträge der Bereinigungen werden unwiderruflich gelöscht. Deine Dateien und eine eingerichtete Planung bleiben davon unberührt.",
                PrimaryButtonText = "Löschen",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Close
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
                return;

            HistoryStore.Clear();
            RefreshHistoryUI();
        }

        private async void ClearRepairHistory_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "Reparaturverlauf löschen?",
                Content = "Alle bisherigen Ergebnisse von DISM, SFC und CHKDSK werden unwiderruflich gelöscht. An Windows selbst ändert sich dadurch nichts.",
                PrimaryButtonText = "Löschen",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Close
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
                return;

            RepairHistoryStore.Clear();
            RefreshRepairHistoryUI();
        }

        private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            // Altes Ergebnis ausblenden – das neue erscheint erst nach der Drehung.
            UpdateStatusText.Foreground = PrimaryBrush;
            SetTextWithFade(UpdateStatusText, "");
            CheckUpdateButton.IsEnabled = false;
            await CheckForUpdatesInternalAsync(manual: true);
            StopUpdateSpin();
        }

        // ------------------------------------------------------------------
        // Auto-Update (GitHub) – wird beim Start verzögert geprüft und
        // zusätzlich manuell über den Button in den Einstellungen.
        // ------------------------------------------------------------------

        private async void MainWindow_Loaded_CheckUpdate(object sender, RoutedEventArgs e)
        {
            if (_updateChecked) return;
            _updateChecked = true;

            // Update-Prüfung erst nach dem Start laufen lassen, damit das
            // Fenster sofort da ist und der Kaltstart nicht gebremst wird.
            await Task.Delay(2500);
            await CheckForUpdatesInternalAsync(manual: false);
        }

        private async Task CheckForUpdatesInternalAsync(bool manual)
        {
            if (_updateCheckRunning) return;
            _updateCheckRunning = true;

            try
            {
                var updateTask = GitHubUpdater.CheckForUpdatesAsync();
                if (manual)
                    await SpinUntilAsync(updateTask); // erst drehen, dann Ergebnis zeigen
                var update = await updateTask;

                if (!update.IsUpdateAvailable || string.IsNullOrEmpty(update.DownloadUrl))
                {
                    if (manual)
                    {
                        // Primärfarbe: weiß im Dark Mode, schwarz im Light Mode.
                        UpdateStatusText.Foreground = PrimaryBrush;
                        SetTextWithFade(UpdateStatusText, update.IsUpdateAvailable
                            ? "Update gefunden, aber keine Installationsdatei im Release."
                            : $"Du bist auf dem neuesten Stand (Version {DisplayVersion(GitHubUpdater.GetCurrentVersion())}).");
                    }
                    if (manual) StopUpdateSpin();
                    return;
                }

                if (manual)
                {
                    UpdateStatusText.Foreground = _blueBrush;
                    SetTextWithFade(UpdateStatusText, $"Version {update.LatestVersion} gefunden.");
                }
                if (manual) StopUpdateSpin();

                var contentPanel = new StackPanel { Spacing = 8 };

                contentPanel.Children.Add(new TextBlock
                {
                    Text = "Eine neue Version von Windows Cleaner steht bereit. Möchtest du sie jetzt herunterladen und installieren?",
                    TextWrapping = TextWrapping.Wrap
                });

                if (!string.IsNullOrEmpty(update.HtmlUrl) && Uri.TryCreate(update.HtmlUrl, UriKind.Absolute, out Uri? releaseUri))
                {
                    contentPanel.Children.Add(new HyperlinkButton
                    {
                        Content = "Änderungen auf GitHub ansehen",
                        NavigateUri = releaseUri,
                        Padding = new Thickness(0, 2, 0, 2)
                    });
                }

                var buttonGrid = new Grid
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                buttonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                buttonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var progressFill = new Border
                {
                    Background = AccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    CornerRadius = new CornerRadius(4)
                };
                Grid.SetColumnSpan(progressFill, 2);
                progressFill.Width = 0;

                var buttonLabel = new TextBlock
                {
                    Text = "Jetzt aktualisieren",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumnSpan(buttonLabel, 2);

                buttonGrid.Children.Add(progressFill);
                buttonGrid.Children.Add(buttonLabel);

                var dialog = new ContentDialog
                {
                    Title = $"Update verfügbar ({update.LatestVersion})",
                    Content = contentPanel,
                    PrimaryButtonText = "Jetzt aktualisieren",
                    CloseButtonText = "Später",
                    DefaultButton = ContentDialogButton.Primary
                };

                Button? primaryBtn = null;
                dialog.Opened += (s, args) =>
                {
                    primaryBtn = FindVisualChild<Button>(dialog, b => b.Content?.ToString() == "Jetzt aktualisieren");
                    if (primaryBtn != null)
                    {
                        primaryBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
                        primaryBtn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                        primaryBtn.VerticalContentAlignment = VerticalAlignment.Stretch;
                        primaryBtn.Content = buttonGrid;
                    }
                };

                dialog.PrimaryButtonClick += async (s, args) =>
                {
                    args.Cancel = true;

                    dialog.IsPrimaryButtonEnabled = false;
                    dialog.IsSecondaryButtonEnabled = false;
                    if (primaryBtn != null) primaryBtn.IsEnabled = false;

                    var closeBtn = FindVisualChild<Button>(dialog, b => b.Content?.ToString() == "Später");
                    if (closeBtn != null) closeBtn.IsEnabled = false;

                    buttonLabel.Text = "0 %";

                    var progress = new Progress<double>(percent =>
                    {
                        double totalWidth = buttonGrid.ActualWidth;
                        if (totalWidth > 0)
                            progressFill.Width = totalWidth * (percent / 100.0);
                        buttonLabel.Text = $"{Math.Round(percent)} %";
                    });

                    try
                    {
                        await GitHubUpdater.DownloadAndInstallUpdateAsync(update.DownloadUrl, progress);
                    }
                    catch (Exception ex)
                    {
                        // Erneut versuchen oder schließen ermöglichen.
                        progressFill.Width = 0;
                        buttonLabel.Text = "Fehler – erneut versuchen";
                        dialog.IsPrimaryButtonEnabled = true;
                        if (primaryBtn != null) primaryBtn.IsEnabled = true;
                        if (closeBtn != null) closeBtn.IsEnabled = true;
                        Debug.WriteLine($"Download-Fehler: {ex.Message}");
                    }
                };

                await ShowDialogAsync(dialog);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Update-Prüfung fehlgeschlagen: {ex.Message}");
                if (manual)
                {
                    UpdateStatusText.Foreground = _orangeBrush;
                    SetTextWithFade(UpdateStatusText, "Update-Prüfung fehlgeschlagen – Internetverbindung prüfen.");
                }
            }
            finally
            {
                _updateCheckRunning = false;
                if (manual) StopUpdateSpin();
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent, Func<T, bool>? predicate = null) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild && (predicate == null || predicate(typedChild)))
                    return typedChild;

                var result = FindVisualChild(child, predicate);
                if (result != null)
                    return result;
            }
            return null;
        }
    }
}
