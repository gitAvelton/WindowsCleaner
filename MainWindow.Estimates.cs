using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowsCleaner
{
    /// <summary>
    /// Größe neben jeder Zeile der Bereinigen-Seite: was beim Bereinigen ungefähr frei wird. Es wird nur gelesen;
    /// gerade benutzte Dateien zählen nicht mit, weil sie beim Bereinigen übersprungen werden.
    /// </summary>
    public sealed partial class MainWindow
    {
        private readonly Dictionary<TextBlock, int> _estimateVersion = new();
        private long _estimatedAt = long.MinValue / 2;
        private const int EstimateMaxAgeMs = 60_000;

        private DispatcherTimer? _estimateTimer;

        /// <summary>Solange die Bereinigen-Seite zu sehen ist, jede Minute neu messen.</summary>
        private void StartEstimateTimer()
        {
            _estimateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(EstimateMaxAgeMs) };
            _estimateTimer.Tick += (_, _) =>
            {
                bool minimized = AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized };
                if (_currentPage == "Clean" && !IsWorking && !minimized)
                    _ = RefreshEstimatesAsync(force: true);
            };
            _estimateTimer.Start();
        }

        /// <summary>Alle Zeilen messen, wenn die letzte Messung nicht mehr frisch ist.</summary>
        private async Task RefreshEstimatesAsync(bool force = false, bool includeUpdates = true)
        {
            if (!force && Environment.TickCount64 - _estimatedAt < EstimateMaxAgeMs) return;
            _estimatedAt = Environment.TickCount64;
            await Task.Delay(300);   // erst das Fenster zeigen
            await RefreshEstimateAsync(JunkSizeText);
            await RefreshEstimateAsync(ExplorerSizeText);
            await RefreshEstimateAsync(BinSizeText);
            await RefreshEstimateAsync(BrowserSizeText);
            if (includeUpdates) await RefreshEstimateAsync(UpdatesSizeText);
        }

        /// <summary>Papierkorb: Anzahl und Größe. Geht sofort, daher auch bei jeder Rückkehr ins Fenster.</summary>
        private async Task RefreshBinEstimateAsync()
        {
            var bin = await Task.Run(CleanerService.QueryRecycleBin);
            SetTextWithFade(BinSizeText, !bin.Ok || bin.Items <= 0 ? ""
                : bin.Bytes > 0 ? $"{Loc.Files(bin.Items)} · {FormatSize(bin.Bytes)}" : Loc.Files(bin.Items));
        }

        private async Task RefreshEstimateAsync(TextBlock target)
        {
            if (target == BinSizeText)
            {
                await RefreshBinEstimateAsync();
                return;
            }
            int version = _estimateVersion.GetValueOrDefault(target) + 1;
            _estimateVersion[target] = version;
            var browsers = _detectedBrowsers.ToArray();
            Func<long> measure =
                target == JunkSizeText ? () => CleanerService.MeasureDirectory(Path.GetTempPath())
                : target == ExplorerSizeText ? () => CleanerService.MeasureDirectory(GetRecentFolderPath())
                : target == BrowserSizeText ? () => browsers.SelectMany(BrowserCacheService.GetCachePaths).Sum(CleanerService.MeasureDirectory)
                : UpdateCleanupService.MeasureLeftovers;
            long bytes;
            try
            {
                bytes = await Task.Run(measure);
            }
            catch (Exception ex)
            {
                App.LogError("Größe ermitteln", ex);
                return;
            }
            if (_estimateVersion[target] != version) return;   // inzwischen neu gemessen
            SetTextWithFade(target, bytes > 0 ? FormatSize(bytes) : "");
        }
    }
}
