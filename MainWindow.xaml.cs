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

        // Zahlen und Datum in der Sprache der Oberfläche (de-DE bzw. Englisch).
        private static CultureInfo UiFormat => Loc.Culture;

        private readonly SolidColorBrush _orangeBrush = new(Color.FromArgb(255, 255, 165, 0));
        private readonly SolidColorBrush _greenBrush = new(Color.FromArgb(255, 76, 175, 80));
        private readonly SolidColorBrush _blueBrush = new(Color.FromArgb(255, 33, 150, 243));
        private readonly SolidColorBrush _transparentBrush = new(Colors.Transparent);
        private Brush GrayBrush => ThemeBrush("TextFillColorSecondaryBrush");
        private Brush PrimaryBrush => ThemeBrush("TextFillColorPrimaryBrush");
        private Brush AccentBrush => ThemeBrush("AccentFillColorDefaultBrush");
        // Ausgewählter Tab = Hover-Farbe (Subtle, kein Akzent/Lila). Hover und
        // Gedrückt laufen über die Standard-Visual-States der Buttons – das
        // wird im Dark Mode heller, im Light Mode dunkler, wie bei allen Buttons.
        private Brush TabSelectedBrush => ThemeBrush("SubtleFillColorSecondaryBrush");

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
        private Windows.Graphics.SizeInt32? _automaticSize;   // zuletzt vom Programm gesetzte Fenstergröße
        private bool _fittingWindow;
        private bool _updateChecked;
        private bool _updateCheckRunning;
        private bool _isBusy;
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
                ExplorerButton, DnsButton, UpdatesButton, BinButton, CleanAllButton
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

            this.Title = "Windows Cleaner";   // für Taskleiste und Alt+Tab
            this.ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            VersionText.Text = Loc.Format("Settings_Version", DisplayVersion(GitHubUpdater.GetCurrentVersion()));
            FillWeekdayNames();
            FillSettingsPaths();
            BuildBrowserTiles();
            _ = LoadGitHubAvatarAsync();

            InitTheme();
            if (this.Content is FrameworkElement rootElement)
            {
                rootElement.Loaded += (s, e) =>
                {
                    // Fenster wurde bereits vor Activate() zentriert – hier nur
                    // die verzögerte Update-Prüfung, damit der Start schnell bleibt.
                    _ = ShowNewsAfterUpdateAsync();
                    MainWindow_Loaded_CheckUpdate(s, e);
                    // Akzentstrich des Start-Tabs: Vor dem ersten Laden ist das
                    // Layout noch nicht fertig, daher hier noch einmal setzen.
                    StyleMainTabs();
                };
            }

            this.Closed += (s, e) =>
            {
                _uptimeTimer?.Stop();
                _estimateTimer?.Stop();
                _repairClock?.Stop();
                _repairCts?.Cancel();
                _historyWatcher?.Dispose();
                _historyDebounce?.Stop();
            };

            InitCloseGuard();
            StartEstimateTimer();
            StartHistoryWatcher();
            InitLanguageSelection();
            InitNavPane();
            InitTweakHints();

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

        /// <summary>Wochentage im Planung-Tab in der Sprache der Oberfläche.</summary>
        private void FillWeekdayNames()
        {
            foreach (var obj in ScheduleWeekdayComboBox.Items)
            {
                if (obj is ComboBoxItem item && Enum.TryParse(item.Tag?.ToString(), out DayOfWeek day))
                    item.Content = Loc.DayName(day);
            }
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
            UpdatesDownloadPathText.Text = UpdateCleanupService.DownloadFolder;
            UpdatesDeliveryPathText.Text = UpdateCleanupService.DeliveryOptimizationCache;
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
                    Text = Loc.Get("Browser_NoneFound"),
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
            ToolTipService.SetToolTip(button, Loc.Format("Browser_OnlyTip", browser));
            AutomationProperties.SetName(button, Loc.Format("Browser_OnlyName", browser));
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
                int targetWidth = Math.Max(contentWidth + frameWidthOffset, (int)Math.Ceiling(880 * scale)); // 216 Seitenleiste + Inhalt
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
                _automaticSize = new Windows.Graphics.SizeInt32(targetWidth, targetHeight);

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
                    var size = AppWindow.Size;
                    // Hat der Nutzer das Fenster selbst größer gezogen, bleibt es so; nur wachsen, wenn etwas nicht hineinpasst.
                    bool automatic = _automaticSize == null || (size.Width == _automaticSize.Value.Width && size.Height == _automaticSize.Value.Height);
                    if (!automatic)
                    {
                        newWidth = Math.Max(newWidth, size.Width);
                        newHeight = Math.Max(newHeight, size.Height);
                    }
                    if (!maximized && (size.Width != newWidth || size.Height != newHeight))
                        AppWindow.Resize(new Windows.Graphics.SizeInt32(newWidth, newHeight));
                    if (automatic) _automaticSize = AppWindow.Size;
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
            if (sender is not Button button || button.Tag is not string page)
                return;

            // Unterpunkte des Verlaufs: "History:Clean" / "History:Repair".
            if (page.StartsWith("History:", StringComparison.Ordinal))
                ShowPage("History", page.Substring("History:".Length));
            else if (page == "History")
            {
                // Bleibt offen, bis ein anderer Tab gewählt wird.
                if (_currentPage != "History")
                    ShowPage("History", _activeHistorySubTab);
            }
            else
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
            TweaksRoot.Visibility = page == "Tweaks" ? Visibility.Visible : Visibility.Collapsed;
            ShortcutsPage.Visibility = page == "Shortcuts" ? Visibility.Visible : Visibility.Collapsed;

            if (page != "Shortcuts") StopKeyRecording();
            _currentPage = page;
            StyleMainTabs();

            if (page == "Clean")
                _ = RefreshEstimatesAsync();
            else if (page == "History")
            {
                _activeHistorySubTab = historySubTab;
                UpdateHistorySubTabUI();
                RefreshHistory();
            }
            else if (page == "Repair")
                LoadRepairHistoryState();
            else if (page == "Schedule")
                LoadScheduleState();
            else if (page == "Tweaks")
                RefreshTweaks();
            else if (page == "Shortcuts")
                BuildShortcutsPage();
            else if (page == "Settings")
                BuildReleaseNotes();
        }

        private string _currentPage = "Clean";

        private void StyleMainTabs()
        {
            StyleTabButton(CleanTabButton, _currentPage == "Clean");
            StyleTabButton(SystemInfoTabButton, _currentPage == "SystemInfo");
            StyleTabButton(RepairTabButton, _currentPage == "Repair");
            StyleTabButton(ScheduleTabButton, _currentPage == "Schedule");
            StyleTabButton(SettingsTabButton, _currentPage == "Settings");
            StyleTabButton(TweaksTabButton, _currentPage == "Tweaks");
            StyleTabButton(ShortcutsTabButton, _currentPage == "Shortcuts");

            // Verlauf: Die Unterpunkte sind zu sehen, solange die Seite offen ist; markiert ist der gewählte Unterpunkt.
            bool historyOpen = _currentPage == "History";
            StyleTabButton(HistoryTabButton, false);
            StyleTabButton(HistoryCleanSubTab, historyOpen && _activeHistorySubTab == "Clean");
            StyleTabButton(HistoryRepairSubTab, historyOpen && _activeHistorySubTab == "Repair");
            SlideHistoryNav(historyOpen);
            if (historyOpen)
                ShowWithFade(HistoryNavGroup, _navCollapsed);
        }

        private const double HistoryNavHeight = 80;   // zwei Untertabs (36) mit je 4 Abstand darüber
        private bool _historyNavOpen;
        private Storyboard? _historyNavStoryboard;

        /// <summary>Untertabs fahren unter "Verlauf" heraus bzw. wieder hinein; die Tabs darunter rücken mit.</summary>
        private void SlideHistoryNav(bool open)
        {
            if (_historyNavOpen == open) return;
            _historyNavOpen = open;

            double from = HistoryNavHost.Visibility == Visibility.Visible ? HistoryNavHost.ActualHeight : 0;
            double to = open ? HistoryNavHeight : 0;
            _historyNavStoryboard?.Stop();
            HistoryNavHost.Height = from;
            HistoryNavHost.Visibility = Visibility.Visible;

            var storyboard = new Storyboard();
            void Animate(DependencyObject target, string property, double start, double end, bool layout = false)
            {
                var animation = new DoubleAnimation
                {
                    From = start,
                    To = end,
                    Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    EnableDependentAnimation = layout
                };
                Storyboard.SetTarget(animation, target);
                Storyboard.SetTargetProperty(animation, property);
                storyboard.Children.Add(animation);
            }
            Animate(HistoryNavHost, "Height", from, to, layout: true);
            Animate(HistoryNavSlide, "Y", from - HistoryNavHeight, to - HistoryNavHeight, layout: true);
            Animate(HistoryNavChevron, "Opacity", 1 - from / HistoryNavHeight, open ? 0 : 1);
            if (!open) Animate(HistoryNavGroup, "Opacity", 1, 0);

            storyboard.Completed += (_, _) =>
            {
                if (_historyNavStoryboard != storyboard) return;
                HistoryNavHost.Height = open ? double.NaN : 0;
                HistoryNavSlide.Y = 0;
                // Offen kein Pfeil: Der Bereich lässt sich nicht von Hand zuklappen.
                HistoryNavChevron.Opacity = open ? 0 : 1;
                if (!open)
                {
                    HistoryNavHost.Visibility = Visibility.Collapsed;
                    HistoryNavGroup.Visibility = Visibility.Collapsed;
                    HistoryNavGroup.Opacity = 1;
                }
                storyboard.Stop();
                _historyNavStoryboard = null;
            };
            _historyNavStoryboard = storyboard;
            storyboard.Begin();
        }
        // ------------------------------------------------------------------
        // Seitenleiste ein-/ausklappen (wie im Task-Manager): eingeklappt nur Symbole
        // ------------------------------------------------------------------
        private const double NavExpandedWidth = 216;
        private const double NavCollapsedWidth = 52;
        private bool _navCollapsed;

        private void InitNavPane()
        {
            bool collapsed = false;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WindowsCleaner");
                collapsed = key?.GetValue("NavCollapsed") is int value && value == 1;
            }
            catch
            {
            }
            SetNavCollapsed(collapsed, animate: false);
        }

        private void NavToggle_Click(object sender, RoutedEventArgs e)
        {
            SetNavCollapsed(!_navCollapsed, animate: true);
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\WindowsCleaner");
                key.SetValue("NavCollapsed", _navCollapsed ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                App.LogError("Seitenleiste speichern", ex);
            }
        }

        private IEnumerable<Button> NavButtons() => new[]
        {
            CleanTabButton, ScheduleTabButton, HistoryTabButton, HistoryCleanSubTab, HistoryRepairSubTab,
            RepairTabButton, TweaksTabButton, SystemInfoTabButton, ShortcutsTabButton, SettingsTabButton
        };

        /// <summary>Beschriftung eines Seitenleisten-Eintrags (TextBlock im Inhalt des Buttons).</summary>
        private static TextBlock? NavLabel(Button button)
        {
            StackPanel? panel = button.Content as StackPanel
                                ?? (button.Content as Grid)?.Children.OfType<StackPanel>().FirstOrDefault();
            return panel?.Children.OfType<TextBlock>().FirstOrDefault();
        }

        private void SetNavCollapsed(bool collapsed, bool animate)
        {
            _navCollapsed = collapsed;
            double target = collapsed ? NavCollapsedWidth : NavExpandedWidth;

            foreach (var button in NavButtons())
            {
                var label = NavLabel(button);
                if (label == null) continue;

                // Eingeklappt: Name als Tooltip.
                bool isSubTab = button == HistoryCleanSubTab || button == HistoryRepairSubTab;
                string name = isSubTab ? $"{Loc.Get("Tab_History")} – {label.Text}" : label.Text;
                ToolTipService.SetToolTip(button, collapsed ? name : null);

                if (collapsed)
                    label.Visibility = Visibility.Collapsed;
            }
            HistoryNavChevron.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            LayoutRestartBadge(collapsed);
            // Unterpunkte des Verlaufs: eingerückt unter dem Text, in der schmalen Leiste direkt unter dem Symbol
            if (collapsed) HistoryNavChildren.Margin = new Thickness(0, 4, 0, 0);
            StyleMainTabs();

            // Tooltip sagt, was ein Klick auslöst.
            string toggleText = Loc.Get(collapsed ? "Nav_Open" : "Nav_Close");
            ToolTipService.SetToolTip(NavToggleButton, toggleText);
            AutomationProperties.SetName(NavToggleButton, toggleText);

            void ShowLabels()
            {
                if (_navCollapsed) return;
                HistoryNavChildren.Margin = new Thickness(26, 4, 0, 0);
                foreach (var button in NavButtons())
                {
                    var label = NavLabel(button);
                    if (label == null || label.Visibility == Visibility.Visible) continue;
                    label.Visibility = Visibility.Visible;
                    if (animate) FadeIn(label);
                }
                StyleMainTabs();
            }

            if (!animate)
            {
                NavPane.Width = target;
                ShowLabels();
                return;
            }

            var animation = new DoubleAnimation
            {
                From = NavPane.ActualWidth > 0 ? NavPane.ActualWidth : NavPane.Width,
                To = target,
                Duration = new Duration(TimeSpan.FromMilliseconds(200)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, NavPane);
            Storyboard.SetTargetProperty(animation, "Width");
            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Completed += (_, _) =>
            {
                storyboard.Stop();
                NavPane.Width = target;
                ShowLabels();
            };
            storyboard.Begin();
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
                StyleMainTabs();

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
                    _ = ShowMessage(status, Loc.Get("Status_FolderNotFound"), GrayBrush);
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
                _ = ShowMessage(status, Loc.Get("Status_FolderOpenFailed"), _orangeBrush);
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

        private void UpdatesFolder_Click(object sender, RoutedEventArgs e) =>
            OpenFolder(UpdateCleanupService.DownloadFolder, UpdatesStatusText);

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
                _ = ShowMessage(BinStatusText, Loc.Get("Status_BinOpenFailed"), _orangeBrush);
            }
        }

        // ------------------------------------------------------------------
        // Bereinigungs-Aktionen
        // ------------------------------------------------------------------

        private const int BusyButtonsDelayMs = 300, BusyButtonsMinMs = 500;
        private int _busyVersion;
        private long _buttonsGrayAt;

        /// <summary>
        /// Sperrt weitere Klicks sofort. Ausgegraut werden die Knöpfe erst, wenn die Arbeit spürbar dauert, und dann
        /// für eine Mindestzeit – sonst würden sie bei schnellen Aktionen nur kurz aufblitzen.
        /// </summary>
        private async void SetBusy(bool busy)
        {
            _isBusy = busy;
            int version = ++_busyVersion;
            bool gray = !CleanAllButton.IsEnabled;
            if (busy == gray) return;
            int wait = busy ? BusyButtonsDelayMs : (int)Math.Max(0, BusyButtonsMinMs - (Environment.TickCount64 - _buttonsGrayAt));
            if (wait > 0) await Task.Delay(wait);
            if (version != _busyVersion) return;
            if (busy) _buttonsGrayAt = Environment.TickCount64;
            foreach (var button in _allButtons)
                button.IsEnabled = !busy;
        }
        private static string FormatSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024L * 1024)
                return $"{(bytes / 1024.0).ToString("N1", UiFormat)} KB";
            if (bytes < 1024L * 1024 * 1024)
                return $"{(bytes / (1024.0 * 1024)).ToString("N1", UiFormat)} MB";
            return $"{(bytes / (1024.0 * 1024 * 1024)).ToString("N2", UiFormat)} GB";
        }

        private static string FormatCount(long count) => count.ToString("N0", UiFormat);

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
                    .Where(en => en.Trigger == HistoryTriggers.Scheduled && en.Timestamp > _scheduledSeenUntil)
                    .ToList();
                if (newScheduled.Count > 0)
                {
                    _scheduledSeenUntil = newScheduled.Max(en => en.Timestamp);
                    _totalBytesFreed += newScheduled.Sum(en => en.BytesFreed);
                    _totalFilesDeleted += newScheduled.Sum(en => en.FilesDeleted);
                    UpdateTotalTexts();
                    _ = RefreshEstimatesAsync(force: true);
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
                ? Loc.Get("Clean_NothingYet")
                : Loc.Format("Total_FilesDeleted", Loc.Files(_totalFilesDeleted));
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
            msg += Loc.Format("Status_Deleted", Loc.Files(result.FilesDeleted));
            if (result.BytesFreed > 0)
                msg += $" · {FormatSize(result.BytesFreed)}";
            _ = ShowMessage(status, msg, _greenBrush);

            AddToTotal(result);
            RecordHistory(category, result, trigger);
        }

        private async Task<CleanResult> CleanDirectoryAsync(string path, TextBlock status, string emptyMessage,
            string category, string trigger = HistoryTriggers.Single)
        {
            _ = ShowMessage(status, Loc.Get("Status_Cleaning"), _blueBrush);
            var result = await Task.Run(() => CleanerService.CleanDirectory(path));
            ReportResult(status, result, emptyMessage, category, trigger);
            return result;
        }

        private async Task<CleanResult> CleanBrowserAsync(string browser, string trigger = HistoryTriggers.Single)
        {
            var paths = await Task.Run(() => BrowserCacheService.GetCachePaths(browser));
            if (paths.Count == 0)
            {
                _ = ShowMessage(BrowserStatusText, Loc.Format("Browser_NotFound", browser), GrayBrush);
                return CleanResult.Zero;
            }

            _ = ShowMessage(BrowserStatusText, Loc.Format("Browser_Cleaning", browser), _blueBrush);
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

            ReportResult(BrowserStatusText, result, Loc.Format("Browser_NoMoreCache", browser),
                HistoryCategories.Browser(browser), trigger, prefix: browser);
            return result;
        }

        /// <summary>Papierkorb leeren. Anzahl und Größe stehen schon vorher neben dem Knopf.</summary>
        private async Task EmptyRecycleBinAsync()
        {
            _ = ShowMessage(BinStatusText, Loc.Get("Bin_Emptying"), _blueBrush);
            var query = await Task.Run(() => CleanerService.QueryRecycleBin());
            if (!query.Ok || query.Items <= 0)
            {
                _ = ShowMessage(BinStatusText, Loc.Get("Bin_Empty"), GrayBrush);
                return;
            }

            if (!await Task.Run(() => CleanerService.EmptyRecycleBin()))
            {
                _ = ShowMessage(BinStatusText, Loc.Get("Bin_EmptyFailed"), _orangeBrush);
                return;
            }

            var result = new CleanResult(query.Bytes, (int)Math.Min(int.MaxValue, query.Items), 0);
            string msg = Loc.Get("Bin_Emptied");
            if (result.BytesFreed > 0)
                msg += $" · {FormatSize(result.BytesFreed)}";
            _ = ShowMessage(BinStatusText, msg, _greenBrush);
            AddToTotal(result);
            RecordHistory(HistoryCategories.RecycleBin, result, HistoryTriggers.Single);
        }
        private async Task FlushDnsAsync(TextBlock status, string trigger = HistoryTriggers.Single)
        {
            _ = ShowMessage(status, Loc.Get("Dns_Flushing"), _blueBrush);
            var result = await Task.Run(() => CleanerService.FlushDnsWithCheck(ElevationMessages(status, "Dns_Flushing")));
            switch (result)
            {
                case DnsFlushResult.Empty:
                    _ = ShowMessage(status, Loc.Get("Dns_Empty"), GrayBrush);
                    break;
                case DnsFlushResult.Cancelled:
                    _ = ShowMessage(status, Loc.Get("Dns_CancelledNoAdmin"), GrayBrush);
                    break;
                case DnsFlushResult.Flushed:
                    _ = ShowMessage(status, Loc.Get("Dns_Flushed"), _greenBrush);
                    HistoryStore.Add(new HistoryEntry(DateTimeOffset.Now, HistoryCategories.Dns, 0, 0, 0, trigger));
                    break;
                default:
                    _ = ShowMessage(status, Loc.Get("Dns_Failed"), _orangeBrush);
                    break;
            }
        }

        /// <summary>
        /// Meldungen rund um die Adminabfrage: Der Hinweis steht nur, solange Windows fragt. Ist sie bestätigt,
        /// verschwindet er sofort; dauert die Arbeit danach spürbar, erscheint die normale Zwischenmeldung.
        /// </summary>
        private Action<ElevationStep> ElevationMessages(TextBlock status, string workingKey) =>
            step => DispatcherQueue.TryEnqueue(() =>
            {
                if (step == ElevationStep.Asking)
                {
                    _ = ShowMessage(status, Loc.Get("Status_AskingAdmin"), _blueBrush);
                    return;
                }
                _ = ShowMessage(status, Loc.Get(workingKey), _blueBrush, dropCurrent: true);
            });

        private async void CleanJunk_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try { await CleanDirectoryAsync(Path.GetTempPath(), JunkStatusText, Loc.Get("Junk_NoMore"), HistoryCategories.Junk); }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(JunkStatusText, Loc.Get("Status_CleanError"), _orangeBrush); }
            finally { SetBusy(false); _ = RefreshEstimateAsync(JunkSizeText); }
        }

        private async void BrowserButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            string browser = (sender as Button)?.Tag?.ToString() ?? "Edge";
            SetBusy(true);
            try { await CleanBrowserAsync(browser); }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(BrowserStatusText, Loc.Get("Status_CleanError"), _orangeBrush); }
            finally { SetBusy(false); _ = RefreshEstimateAsync(BrowserSizeText); }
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
                    _ = ShowMessage(BrowserStatusText, Loc.Get("Browser_NoneFoundStatus"), GrayBrush);
                    return;
                }

                _ = ShowMessage(BrowserStatusText, Loc.Get("Browser_AllCleaning"), _blueBrush);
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
                    string msg = Loc.Format("Browser_Summary", Loc.Files(files));
                    if (bytes > 0)
                        msg += $" · {FormatSize(bytes)}";
                    _ = ShowMessage(BrowserStatusText, msg, _greenBrush);
                }
            }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(BrowserStatusText, Loc.Get("Status_CleanError"), _orangeBrush); }
            finally { SetBusy(false); _ = RefreshEstimateAsync(BrowserSizeText); }
        }

        private async void CleanExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try
            {
                string recentPath = GetRecentFolderPath();
                await CleanDirectoryAsync(recentPath, ExplorerStatusText, Loc.Get("Explorer_NoHistory"), HistoryCategories.Explorer);
            }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(ExplorerStatusText, Loc.Get("Status_CleanError"), _orangeBrush); }
            finally { SetBusy(false); _ = RefreshEstimateAsync(ExplorerSizeText); }
        }

        private async void FlushDns_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try { await FlushDnsAsync(DnsStatusText); }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(DnsStatusText, Loc.Get("Dns_Error"), _orangeBrush); }
            finally { SetBusy(false); }
        }

        private async void CleanUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try { await CleanUpdatesAsync(); }
            catch (Exception ex) { Debug.WriteLine(ex); _ = ShowMessage(UpdatesStatusText, Loc.Get("Updates_Failed"), _orangeBrush); }
            finally { SetBusy(false); _ = RefreshEstimateAsync(UpdatesSizeText); }
        }

        private async Task CleanUpdatesAsync()
        {
            // Erst prüfen (geht ohne Adminrechte); die Adminabfrage kommt nur, wenn es etwas zu entfernen gibt.
            _ = ShowMessage(UpdatesStatusText, Loc.Get("Updates_Scanning"), _blueBrush);
            var result = await Task.Run(() => UpdateCleanupService.IsUpdatePending() || UpdateCleanupService.HasLeftovers()
                ? UpdateCleanupService.Clean(ElevationMessages(UpdatesStatusText, "Updates_Cleaning"))
                : new UpdateCleanupService.Result(UpdateCleanupService.Outcome.Done, 0, 0, 0));
            switch (result.Outcome)
            {
                case UpdateCleanupService.Outcome.UpdatePending:
                    _ = ShowMessage(UpdatesStatusText, Loc.Get("Updates_Pending"), GrayBrush);
                    break;
                case UpdateCleanupService.Outcome.Cancelled:
                    _ = ShowMessage(UpdatesStatusText, Loc.Get("Updates_Cancelled"), GrayBrush);
                    break;
                case UpdateCleanupService.Outcome.Failed:
                    _ = ShowMessage(UpdatesStatusText, Loc.Get("Updates_Failed"), _orangeBrush);
                    break;
                default:
                    ReportResult(UpdatesStatusText, new CleanResult(result.BytesFreed, result.FilesDeleted, result.FailedCount),
                        Loc.Get("Updates_NoMore"), HistoryCategories.Updates, HistoryTriggers.Single);
                    break;
            }
        }

        private async void EmptyBin_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            try { await EmptyRecycleBinAsync(); }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                _ = ShowMessage(BinStatusText, Loc.Get("Bin_Error"), _orangeBrush);
            }
            finally { SetBusy(false); _ = RefreshEstimateAsync(BinSizeText); }
        }

        private async void CleanAll_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            SetBusy(true);
            long bytesBefore = _totalBytesFreed;
            try
            {
                _ = ShowMessage(AllStatusText, Loc.Get("All_Junk"), _blueBrush);
                await CleanDirectoryAsync(Path.GetTempPath(), JunkStatusText, Loc.Get("Junk_NoMore"), HistoryCategories.Junk, HistoryTriggers.CleanAll);

                _ = ShowMessage(AllStatusText, Loc.Get("All_Browser"), _blueBrush);
                long browserBytes = 0;
                int browserFiles = 0;
                foreach (string browser in _detectedBrowsers)
                {
                    var r = await CleanBrowserAsync(browser, HistoryTriggers.CleanAll);
                    browserBytes += r.BytesFreed;
                    browserFiles += r.FilesDeleted;
                }
                if (browserFiles > 0)
                {
                    string msg = Loc.Format("Browser_Summary", Loc.Files(browserFiles));
                    if (browserBytes > 0)
                        msg += $" · {FormatSize(browserBytes)}";
                    _ = ShowMessage(BrowserStatusText, msg, _greenBrush);
                }

                _ = ShowMessage(AllStatusText, Loc.Get("All_Explorer"), _blueBrush);
                string recentPath = GetRecentFolderPath();
                await CleanDirectoryAsync(recentPath, ExplorerStatusText, Loc.Get("Explorer_NoHistory"), HistoryCategories.Explorer, HistoryTriggers.CleanAll);

                // Papierkorb wird bewusst ausgelassen.
                _ = ShowMessage(AllStatusText, Loc.Get("All_Dns"), _blueBrush);
                await FlushDnsAsync(DnsStatusText, HistoryTriggers.CleanAll);

                long gained = _totalBytesFreed - bytesBefore;
                _ = ShowMessage(AllStatusText, gained > 0
                    ? Loc.Format("All_Done", FormatSize(gained))
                    : Loc.Get("All_DoneNothing"), gained > 0 ? _greenBrush : GrayBrush, sticky: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                _ = ShowMessage(AllStatusText, Loc.Get("All_DoneError"), _orangeBrush, sticky: true);
            }
            finally { SetBusy(false); _ = RefreshEstimatesAsync(force: true, includeUpdates: false); }
        }

        // ------------------------------------------------------------------
        // Statusmeldungen (Ablauf und Zeiten: siehe StatusLine)
        // ------------------------------------------------------------------

        private readonly Dictionary<TextBlock, Storyboard> _fadeStoryboards = new();
        private readonly Dictionary<TextBlock, StatusLine> _statusLines = new();

        private void CancelFade(TextBlock textBlock)
        {
            if (_statusLines.TryGetValue(textBlock, out var line))
                line.Stop();

            // Eine laufende/gehaltene Ausblend-Animation hat Vorrang vor dem lokalen
            // Opacity-Wert – sie muss gestoppt werden, sonst bleibt der Text unsichtbar.
            if (_fadeStoryboards.TryGetValue(textBlock, out var sb))
            {
                sb.Stop();
                _fadeStoryboards.Remove(textBlock);
            }
            textBlock.Opacity = 1.0;
        }

        private static bool IsBusyMessage(string message) => message.EndsWith("...", StringComparison.Ordinal);

        /// <summary>Statusmeldung zeigen; fertig, sobald sie zu sehen ist oder von einer neueren ersetzt wurde.</summary>
        private Task ShowMessage(TextBlock textBlock, string message, Brush brush, bool sticky = false, bool dropCurrent = false)
        {
            if (!_statusLines.TryGetValue(textBlock, out var line))
            {
                FrameworkElement? idle =
                    textBlock == JunkStatusText ? JunkIdle
                    : textBlock == BrowserStatusText ? BrowserIdle
                    : textBlock == ExplorerStatusText ? ExplorerIdle
                    : textBlock == DnsStatusText ? DnsIdle
                    : textBlock == UpdatesStatusText ? UpdatesIdle
                    : textBlock == BinStatusText ? BinIdle
                    : null;
                _statusLines[textBlock] = line = new StatusLine(textBlock, idle, EnsureContentVisible);
            }
            return line.Show(message, brush, IsBusyMessage(message), sticky, dropCurrent);
        }
        // ------------------------------------------------------------------
        // Verlauf-Ansicht
        // ------------------------------------------------------------------

        /// <summary>Inhalt mindestens so hoch wie der sichtbare Bereich, damit der Leertext mittig steht.</summary>
        private void HistoryContent_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is ScrollViewer { Content: FrameworkElement content })
                content.MinHeight = Math.Max(0, Math.Floor(e.NewSize.Height - content.Margin.Top - content.Margin.Bottom));
        }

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
                ? Loc.Get("History_NoneYet")
                : Loc.DateAndTime(last.Timestamp.LocalDateTime);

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
                SetTextWithFade(HistoryScheduleText, Loc.Get("History_NoSchedule"));
                SetTextWithFade(HistoryScheduleNextText, Loc.Get("History_ScheduleHint"));
            }
            else if (!enabled)
            {
                SetTextWithFade(HistoryScheduleText, Loc.Get("History_ScheduleDisabled"));
                SetTextWithFade(HistoryScheduleNextText, "");
            }
            else
            {
                string describe = settings.Describe();
                SetTextWithFade(HistoryScheduleText, char.ToUpper(describe[0], UiFormat) + describe.Substring(1));
                SetTextWithFade(HistoryScheduleNextText, next.HasValue
                    ? Loc.Format("History_NextClean",
                        $"{next.Value.ToString("dddd", UiFormat)}, {Loc.Date(next.Value)} {Loc.Time(next.Value)}")
                    : "");
            }
            HistoryScheduleNextText.Visibility = string.IsNullOrEmpty(HistoryScheduleNextText.Text)
                ? Visibility.Collapsed : Visibility.Visible;
            ShowWithFade(HistoryScheduleRemoveButton, exists);
            ShowWithFade(HistoryScheduleActiveBadge, exists && enabled);
        }

        /// <summary>Stift im Verlauf: direkt zum Planung-Tab.</summary>
        private void HistoryScheduleEdit_Click(object sender, RoutedEventArgs e) => ShowPage("Schedule");

        /// <summary>Kreuz im Verlauf: Planung entfernen, ohne den Tab zu wechseln.</summary>
        private async void HistoryScheduleRemove_Click(object sender, RoutedEventArgs e)
        {
            HistoryScheduleRemoveButton.IsEnabled = false;
            try
            {
                var result = await Task.Run(() => ScheduleManager.RemoveTask());
                if (result.IsError)
                {
                    SetTextWithFade(HistoryScheduleText, Loc.Get("History_RemoveFailed"));
                    SetTextWithFade(HistoryScheduleNextText, result.Message);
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
                Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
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
                        Background = ThemeBrush("DividerStrokeColorDefaultBrush")
                    });
                }

                var (glyph, color, statusLabel) = entry.Status switch
                {
                    RepairModes.StatusSuccess => ("", (Brush)_greenBrush, Loc.Get("Repair_StatusSuccess")),
                    RepairModes.StatusCancelled => ("", GrayBrush, Loc.Get("Repair_StatusCancelled")),
                    _ => ("", (Brush)_orangeBrush, Loc.Get("Repair_StatusErrors"))
                };

                var row = new Grid { Padding = new Thickness(14, 10, 14, 10), ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // Status-Symbol: runder, leicht eingefärbter Hintergrund
                var tint = color is SolidColorBrush sc
                    ? new SolidColorBrush(Color.FromArgb(38, sc.Color.R, sc.Color.G, sc.Color.B))
                    : ThemeBrush("SubtleFillColorSecondaryBrush");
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
                    Text = Loc.RepairTools(entry.Tool),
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
                    Text = Loc.Date(entry.Timestamp.LocalDateTime),
                    FontSize = 12,
                    Foreground = PrimaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Right
                });
                when.Children.Add(new TextBlock
                {
                    Text = Loc.Time(entry.Timestamp.LocalDateTime),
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
                string dayText = Loc.IsGerman ? day.ToString("dd.MM.", UiFormat) : day.ToString("MMM d", UiFormat);
                ToolTipService.SetToolTip(bar, $"{dayText} · {FormatSize(bytes)}");

                var weekday = day.ToString("ddd", UiFormat);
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
                    Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 8, 14, 8),
                    ColumnSpacing = 12
                };
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(new TextBlock
                {
                    Text = Loc.Category(entry.Category),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PrimaryBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                string when = Loc.DateAndTime(entry.Timestamp.LocalDateTime);
                if (entry.Trigger == HistoryTriggers.CleanAll)
                    when += " · " + Loc.Get("Clean_All");
                else if (entry.Trigger == HistoryTriggers.Scheduled)
                    when += " · " + Loc.Get("History_TriggerScheduled"); // bereits ausgeführt, nicht "anstehend"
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
                         : entry.Category == AutoCleanRunner.NothingToCleanCategory ? Loc.Get("History_NothingToDelete")
                         : Loc.Get("History_Done"),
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
                        Text = Loc.Files(entry.FilesDeleted),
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

        // Id = Schlüssel der Beschriftung ("SysInfo_" + Id) und der Werte unten.
        private static readonly (string Id, string Glyph)[] SystemInfoCards =
        {
            ("DeviceName", "\uE7F8"),   // Gerät
            ("Processor", "\uE950"),    // Chip
            ("Graphics", "\uE7F4"),     // Monitor
            ("Memory", "\uEEA0"),       // Speicherriegel
            ("Storage", "\uEDA2"),      // Festplatte
            ("Windows", "\uE770"),      // System
            ("Model", "\uE977"),        // PC
            ("Uptime", "\uE916")        // Stoppuhr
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
                var (id, glyph) = SystemInfoCards[i];
                var card = CreateInfoCard(Loc.Get("SysInfo_" + id), Loc.Get("SysInfo_Loading"), glyph, out var valueTb);
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                SystemInfoGrid.Children.Add(card);
                _systemInfoValueBlocks[id] = valueTb;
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

            string platform = Loc.Get("Unknown");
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
                ["DeviceName"] = Environment.MachineName,
                ["Processor"] = ValueOrUnknown(Get("CPU")),
                ["Graphics"] = ValueOrUnknown(Get("GPU")),
                ["Memory"] = long.TryParse(Get("RAM"), out long ram) && ram > 0 ? FormatSize(ram) : Loc.Get("Unknown"),
                ["Storage"] = FormatDriveSpace(long.TryParse(Get("DISK"), out long disk) ? disk : 0),
                ["Windows"] = GetWindowsVersion(),
                ["Model"] = platform,
                ["Uptime"] = FormatUptime(GetUptime())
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
            string.IsNullOrWhiteSpace(value) ? Loc.Get("Unknown") : value.Trim();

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
                if (key == null) return Loc.Get("Unknown");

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
                return string.IsNullOrWhiteSpace(productName) ? Loc.Get("Unknown") : productName;
            }
            catch { return Loc.Get("Unknown"); }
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
                    _systemInfoValueBlocks.TryGetValue("Uptime", out var valueTb))
                    valueTb.Text = FormatUptime(GetUptime());
            };
            _uptimeTimer.Start();
        }

        private Border CreateInfoCard(string label, string value, string glyph, out TextBlock valueBlock)
        {
            var border = new Border
            {
                Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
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
            if (bytes <= 0) return Loc.Get("Unknown");
            if (bytes >= 1000L * 1024 * 1024 * 1024)
                return $"{(bytes / (1024.0 * 1024 * 1024 * 1024)).ToString("N2", UiFormat)} TB";
            return FormatSize(bytes);
        }

        private static string FormatUptime(TimeSpan ts)
        {
            int days = (int)ts.TotalDays;
            string time = $"{ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
            return days switch
            {
                0 => time,
                1 => Loc.Format("Uptime_OneDay", time),
                _ => Loc.Format("Uptime_Days", days, time)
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

            ShowRepairActivity(running);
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
            RepairProgressPercentText.Text = Loc.Format("Percent", Math.Floor(value).ToString("0", UiFormat));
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
                _ = ShowMessage(RepairProgressText, Loc.Get("Repair_SelectTool"), _orangeBrush);
                return;
            }

            // Gespeichert wird der feste Wert (RepairModes), angezeigt der übersetzte.
            string mode = fix ? RepairModes.Fix : RepairModes.Scan;
            _repairCts = new CancellationTokenSource();
            var token = _repairCts.Token;
            SetRepairRunning(true, Loc.Get(fix ? "Repair_PreparingFix" : "Repair_PreparingScan"), 0);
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
                        ? Loc.Format("Repair_ChkdskScheduling", index, tools.Count)
                        : Loc.Format(fix ? "Repair_RunningFix" : "Repair_RunningScan", tool, index, tools.Count);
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
                    string status = result.Success ? Loc.Get("Repair_ToolSuccess") : Loc.Format("Repair_ToolError", result.ExitCode);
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

            string title = Loc.Get(fix ? "Repair_ResultsFix" : "Repair_ResultsScan");
            string text = string.Join("\n\n---\n\n", sections);

            string overall = cancelled ? RepairModes.StatusCancelled
                : succeeded == tools.Count ? RepairModes.StatusSuccess
                : succeeded == 0 ? RepairModes.StatusError
                : RepairModes.StatusPartial;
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
                CloseButtonText = Loc.Get("Dialog_OK"),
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
                    Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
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
                if (result.Cancelled) { glyph = ""; label = Loc.Get("Repair_StatusCancelled"); brush = GrayBrush; }
                else if (result.Success) { glyph = ""; label = Loc.Get("Repair_StatusSuccess"); brush = _greenBrush; }
                else { glyph = ""; label = Loc.Format("Repair_StatusExitCode", result.ExitCode); brush = _orangeBrush; }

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
                        Background = ThemeBrush("SubtleFillColorSecondaryBrush"),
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
                        Background = ThemeBrush("DividerStrokeColorDefaultBrush"),
                        Margin = new Thickness(0, 6, 0, 2)
                    });
                    card.Children.Add(new TextBlock
                    {
                        Text = Loc.Get("Repair_Details"),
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
                            AddRow($"{amount.ToString("0.##", UiFormat)} {(ms ? "ms" : "s")}", Loc.Format("Repair_Duration", dur.Groups[1].Value));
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
                            AddRow(n.ToString("N0", UiFormat), num.Groups[2].Value);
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
            return string.Join("\n", lines.TakeLast(maxLines)) + "\n" + Loc.Format("Repair_LinesHidden", lines.Length - maxLines);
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
                dialog.RequestedTheme = IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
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
            ScheduleUpdatesCheckBox.IsChecked = settings.CleanUpdates;
            ScheduleRecycleBinCheckBox.IsChecked = settings.CleanRecycleBin;

            // Tage 1–31 einmalig eintragen.
            if (ScheduleMonthDayComboBox.Items.Count == 0)
            {
                for (int d = 1; d <= 31; d++)
                    ScheduleMonthDayComboBox.Items.Add(new ComboBoxItem { Content = Loc.DayOfMonth(d), Tag = d });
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
                    ? Loc.Get("Schedule_Disabled")
                    : Loc.Get("Schedule_None"));
            string tooltip = settings.Interval == "Monthly" && settings.MonthlyDay > 28
                ? Loc.Get("Schedule_CatchUpMonthly")
                : Loc.Get("Schedule_CatchUp");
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
            ScheduleApplyText.Text = Loc.Get("Schedule_Saved");
            await FadeAsync(ScheduleApplyContent, 1, 180);

            await Task.Delay(1600);
            if (id != _savedFlashId) return; // erneut gespeichert – neuer Durchlauf übernimmt

            await FadeAsync(ScheduleApplyContent, 0, 160);
            if (id != _savedFlashId) return;
            ScheduleApplyIcon.Glyph = "";
            ScheduleApplyIcon.ClearValue(FontIcon.ForegroundProperty);
            ScheduleApplyText.Text = Loc.Get("Schedule_Save");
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
                settings.CleanUpdates = ScheduleUpdatesCheckBox.IsChecked ?? false;
                settings.CleanRecycleBin = ScheduleRecycleBinCheckBox.IsChecked ?? false;
                settings.Interval = (ScheduleIntervalComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Weekly";
                int hour = (ScheduleHourComboBox.SelectedItem as ComboBoxItem)?.Tag is int hh ? hh : 12;
                int minute = (ScheduleMinuteComboBox.SelectedItem as ComboBoxItem)?.Tag is int mm ? mm : 12;
                settings.TimeOfDay = new TimeSpan(hour, minute, 0);
                if (Enum.TryParse((ScheduleWeekdayComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out DayOfWeek day))
                    settings.WeeklyDay = day;
                if ((ScheduleMonthDayComboBox.SelectedItem as ComboBoxItem)?.Tag is int monthDay)
                    settings.MonthlyDay = monthDay;

                // Nur DNS und Windows-Update-Cache brauchen Adminrechte – der Papierkorb gehört dem Benutzer.
                settings.RunWithHighestPrivileges = settings.CleanDns || settings.CleanUpdates;

                ScheduleStore.Save(settings);

                HideScheduleStatus();

                var result = await Task.Run(() => ScheduleManager.CreateOrUpdateTask(settings));
                await RefreshScheduleStatusAsync(settings, keepStatusText: true);

                if (result.IsSuccess)
                    _ = FlashScheduleSavedAsync();   // Bestätigung direkt im Button
                else if (result.IsError)
                    SetScheduleStatus(result.Message, _orangeBrush);
                else
                    SetScheduleStatus(result.Message, GrayBrush); // z. B. "keine Bereiche gewählt"
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                SetScheduleStatus(ScheduleManager.Failed("Schedule_SaveError", ex).Message, _orangeBrush);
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

                var result = await Task.Run(() => ScheduleManager.RemoveTask());
                await RefreshScheduleStatusAsync(ScheduleStore.Load(), keepStatusText: true);
                // Erfolg sieht man oben ("Keine Planung eingerichtet") und am
                // verschwundenen Button – nur Fehler werden als Text gezeigt.
                if (result.IsError)
                    SetScheduleStatus(result.Message, _orangeBrush);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                SetScheduleStatus(ScheduleManager.Failed("Schedule_RemoveError", ex).Message, _orangeBrush);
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
                Title = Loc.Get("Dialog_ClearCleanTitle"),
                Content = Loc.Get("Dialog_ClearCleanText"),
                PrimaryButtonText = Loc.Get("Dialog_Delete"),
                CloseButtonText = Loc.Get("Dialog_Cancel"),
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
                Title = Loc.Get("Dialog_ClearRepairTitle"),
                Content = Loc.Get("Dialog_ClearRepairText"),
                PrimaryButtonText = Loc.Get("Dialog_Delete"),
                CloseButtonText = Loc.Get("Dialog_Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary)
                return;

            RepairHistoryStore.Clear();
            RefreshRepairHistoryUI();
        }

        // ------------------------------------------------------------------
        // Sprache (gespeichert in HKCU\Software\WindowsCleaner\Language)
        // ------------------------------------------------------------------
        private void InitLanguageSelection()
        {
            string current = Loc.IsGerman ? "de" : "en";
            LanguageCombo.SelectedIndex = current == "de" ? 0 : 1;
            LanguageCombo.SelectionChanged += LanguageCombo_SelectionChanged;
        }

        private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string language })
                return;
            try
            {
                Loc.SavedLanguage = language;
            }
            catch (Exception ex)
            {
                App.LogError("Sprache speichern", ex);
            }
            bool changed = language != (Loc.IsGerman ? "de" : "en");
            ShowWithFade(LanguageRestartButton, changed);
        }

        private void LanguageRestart_Click(object sender, RoutedEventArgs e)
        {
            if (IsWorking)
            {
                _ = ShowCloseBlockedAsync(closeWhenDone: false);
                return;
            }
            try
            {
                string? exe = Environment.ProcessPath;
                if (exe != null)
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                Application.Current.Exit();
            }
            catch (Exception ex)
            {
                App.LogError("Neustart nach Sprachwechsel", ex);
            }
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
                            ? Loc.Get("Update_NoInstaller")
                            : Loc.Format("Update_UpToDate", DisplayVersion(GitHubUpdater.GetCurrentVersion())));
                    }
                    if (manual) StopUpdateSpin();
                    return;
                }

                if (manual)
                {
                    UpdateStatusText.Foreground = _blueBrush;
                    SetTextWithFade(UpdateStatusText, Loc.Format("Update_Found", update.LatestVersion));
                }
                if (manual) StopUpdateSpin();

                // Das Update beendet das Programm: erst anbieten, wenn keine Bereinigung oder Reparatur mehr läuft.
                while (IsWorking) await Task.Delay(500);

                var contentPanel = new StackPanel { Spacing = 8 };

                contentPanel.Children.Add(new TextBlock
                {
                    Text = Loc.Get("Update_Text"),
                    TextWrapping = TextWrapping.Wrap
                });

                if (!string.IsNullOrEmpty(update.HtmlUrl) && Uri.TryCreate(update.HtmlUrl, UriKind.Absolute, out Uri? releaseUri))
                {
                    contentPanel.Children.Add(new HyperlinkButton
                    {
                        Content = Loc.Get("Update_ViewChanges"),
                        NavigateUri = releaseUri,
                        Padding = new Thickness(0, 2, 0, 2)
                    });
                }

                string updateNowText = Loc.Get("Update_Now");
                string laterText = Loc.Get("Update_Later");

                // Der Knopf wird beim Herunterladen selbst zum Fortschrittsbalken: Die Akzentfläche füllt ihn
                // ganz aus und wird von links nach rechts aufgedeckt. Die Schrift gibt es zweimal, damit sie
                // auf der gefüllten und auf der leeren Fläche lesbar ist.
                TextBlock ButtonLabel() => new()
                {
                    Text = updateNowText,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var buttonLabel = ButtonLabel();
                var fillLabel = ButtonLabel();
                fillLabel.Foreground = ThemeBrush("TextOnAccentFillColorPrimaryBrush");
                var fillClip = new RectangleGeometry();
                var progressFill = new Grid
                {
                    Background = AccentBrush,
                    CornerRadius = new CornerRadius(4),
                    Clip = fillClip,
                    Visibility = Visibility.Collapsed
                };
                progressFill.Children.Add(fillLabel);
                var buttonGrid = new Grid();
                buttonGrid.Children.Add(buttonLabel);
                buttonGrid.Children.Add(progressFill);

                void ShowDownload(double percent)
                {
                    buttonLabel.Text = fillLabel.Text = Loc.Format("Percent", Math.Round(percent));
                    fillClip.Rect = new Windows.Foundation.Rect(0, 0, buttonGrid.ActualWidth * percent / 100.0, buttonGrid.ActualHeight);
                }

                var dialog = new ContentDialog
                {
                    Title = Loc.Format("Update_Title", update.LatestVersion),
                    Content = contentPanel,
                    PrimaryButtonText = updateNowText,
                    CloseButtonText = laterText,
                    DefaultButton = ContentDialogButton.Primary
                };

                dialog.PrimaryButtonClick += async (s, args) =>
                {
                    args.Cancel = true;

                    // Knöpfe über ihren Namen in der Dialogvorlage suchen, der Text ist dafür nicht zuverlässig.
                    var primaryBtn = FindVisualChild<Button>(dialog, b => b.Name == "PrimaryButton");
                    var closeBtn = FindVisualChild<Button>(dialog, b => b.Name == "CloseButton");
                    if (primaryBtn != null && !ReferenceEquals(primaryBtn.Content, buttonGrid))
                    {
                        // Ohne Innenabstand und Rahmen, sonst wäre der Balken kleiner als der Knopf.
                        primaryBtn.MinHeight = primaryBtn.ActualHeight;
                        primaryBtn.Padding = new Thickness(0);
                        primaryBtn.BorderThickness = new Thickness(0);
                        primaryBtn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                        primaryBtn.VerticalContentAlignment = VerticalAlignment.Stretch;
                        primaryBtn.Content = buttonGrid;
                    }

                    dialog.IsPrimaryButtonEnabled = false;
                    if (primaryBtn != null) primaryBtn.IsEnabled = false;
                    if (closeBtn != null) closeBtn.IsEnabled = false;
                    buttonLabel.Foreground = PrimaryBrush;
                    progressFill.Visibility = Visibility.Visible;
                    ShowDownload(0);
                    var progress = new Progress<double>(ShowDownload);

                    try
                    {
                        await GitHubUpdater.DownloadAndInstallUpdateAsync(update.DownloadUrl, progress);
                    }
                    catch (Exception ex)
                    {
                        // Erneut versuchen oder schließen ermöglichen.
                        progressFill.Visibility = Visibility.Collapsed;
                        buttonLabel.ClearValue(TextBlock.ForegroundProperty);
                        buttonLabel.Text = Loc.Get("Update_Retry");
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
                    SetTextWithFade(UpdateStatusText, Loc.Get("Update_CheckFailed"));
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
