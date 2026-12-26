using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowsCleaner
{
    /// <summary>
    /// Solange bereinigt, geprüft oder repariert wird: Das Fenster lässt sich nicht schließen, und die
    /// Reparatur-Seite zeigt mit Ring und Laufzeit, dass noch gearbeitet wird.
    /// </summary>
    public sealed partial class MainWindow
    {
        private bool _closeHintOpen;
        private DispatcherTimer? _repairClock;
        private readonly Stopwatch _repairElapsed = new();

        private bool IsWorking => _isBusy || _isRepairRunning;

        private void InitCloseGuard() => AppWindow.Closing += (sender, e) =>
        {
            if (!IsWorking) return;
            e.Cancel = true;
            _ = ShowCloseBlockedAsync(closeWhenDone: true);
        };

        /// <summary>Hinweis, warum das Programm offen bleibt; verschwindet von selbst, sobald die Arbeit fertig ist.</summary>
        private async Task ShowCloseBlockedAsync(bool closeWhenDone)
        {
            if (_closeHintOpen) return;
            _closeHintOpen = true;
            try
            {
                // Ist die Arbeit gleich vorbei, braucht es keinen Hinweis: dann wie gewünscht schließen.
                for (int i = 0; i < 8 && IsWorking; i++) await Task.Delay(100);
                if (!IsWorking)
                {
                    if (closeWhenDone) Close();
                    return;
                }

                bool repair = _isRepairRunning;
                var dialog = new ContentDialog
                {
                    Title = Loc.Get(repair ? "Close_RepairTitle" : "Close_CleanTitle"),
                    Content = new TextBlock { Text = Loc.Get(repair ? "Close_RepairText" : "Close_CleanText"), TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = Loc.Get("Dialog_OK"),
                    DefaultButton = ContentDialogButton.Close
                };
                var shown = ShowDialogAsync(dialog);
                while (!shown.IsCompleted)
                {
                    await Task.WhenAny(shown, Task.Delay(300));
                    if (!IsWorking && !shown.IsCompleted) dialog.Hide();
                }
            }
            finally
            {
                _closeHintOpen = false;
            }
        }

        private void ShowRepairActivity(bool running)
        {
            RepairActivity.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            RepairRing.IsActive = running;
            if (!running)
            {
                _repairClock?.Stop();
                _repairElapsed.Reset();
                RepairElapsedText.Text = "";
                return;
            }
            if (_repairElapsed.IsRunning) return;   // nächstes Werkzeug: Zeit läuft weiter
            _repairElapsed.Restart();
            if (_repairClock == null)
            {
                _repairClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _repairClock.Tick += (_, _) => UpdateRepairElapsed();
            }
            _repairClock.Start();
            UpdateRepairElapsed();
        }

        private void UpdateRepairElapsed()
        {
            var time = _repairElapsed.Elapsed;
            RepairElapsedText.Text = time.TotalHours >= 1
                ? $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}"
                : $"{time.Minutes}:{time.Seconds:D2}";
        }
    }
}
