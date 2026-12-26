using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WindowsCleaner
{
    /// <summary>
    /// Ruhige Statuszeile. Alle Blenden laufen nacheinander, nie gegeneinander: Neue Meldungen warten, bis die
    /// sichtbare lang genug zu lesen war; kommen mehrere, zählt nur die neueste. Dadurch flackert auch bei
    /// schnellem Mehrfachklick nichts. Was sonst an der Stelle steht (Größe, Admin-Symbol), blendet beim
    /// ersten Text aus und erst wieder ein, wenn der letzte verschwunden ist.
    /// Nur im UI-Thread benutzen.
    /// </summary>
    internal sealed class StatusLine
    {
        private const int BusyDelayMs = 450;        // Zwischenstände erst zeigen, wenn es spürbar dauert
        private const int BusyMinVisibleMs = 1100;  // so lange bleiben sie mindestens stehen
        private const int ResultMinVisibleMs = 1500; // so lange bleibt ein Ergebnis, auch wenn schon Neues wartet
        private const int ResultHoldMs = 3500;      // danach blendet es aus

        private sealed class Message
        {
            public required string Text { get; init; }
            public required Brush Brush { get; init; }
            public bool Busy { get; init; }
            public bool Sticky { get; init; }
            /// <summary>Die sichtbare Meldung stimmt nicht mehr: sofort ausblenden.</summary>
            public bool DropCurrent { get; set; }
            public long RequestedAt { get; } = Environment.TickCount64;
            public TaskCompletionSource Shown { get; } = new();
        }

        private readonly TextBlock _text;
        private readonly FrameworkElement? _idle;
        private readonly Action _layoutChanged;
        private Message? _next;
        private TaskCompletionSource _wake = new();
        private bool _running;
        private int _generation;

        public StatusLine(TextBlock text, FrameworkElement? idle, Action layoutChanged)
        {
            _text = text;
            _idle = idle;
            _layoutChanged = layoutChanged;
        }

        /// <summary>Meldung anfordern. Fertig, sobald sie zu sehen ist oder von einer neueren ersetzt wurde.</summary>
        public Task Show(string text, Brush brush, bool busy, bool sticky = false, bool dropCurrent = false)
        {
            var message = new Message
            {
                Text = text,
                Brush = brush,
                Busy = busy,
                Sticky = sticky,
                DropCurrent = dropCurrent || _next?.DropCurrent == true
            };
            _next?.Shown.TrySetResult();
            _next = message;
            _wake.TrySetResult();
            if (!_running)
                _ = RunAsync(++_generation);
            return message.Shown.Task;
        }

        /// <summary>Alles abbrechen; danach darf der Text wieder direkt gesetzt werden.</summary>
        public void Stop()
        {
            _generation++;
            _running = false;
            _next?.Shown.TrySetResult();
            _next = null;
            _textFade?.Stop();
            _textFade = null;
            _text.Opacity = 1;
        }

        private async Task RunAsync(int generation)
        {
            _running = true;
            do
            {
                if (_idle != null)
                {
                    _idle.IsHitTestVisible = false;
                    await FadeIdleAsync(0, 180);
                    if (generation != _generation) return;
                }

                Message? current = null;
                long shownAt = 0;
                while (_next != null || current != null)
                {
                    long visible = Environment.TickCount64 - shownAt;
                    if (_next is not { } next)
                    {
                        // Zwischenstände und feste Meldungen bleiben, bis etwas Neues kommt.
                        if (current!.Busy || current.Sticky || visible < ResultHoldMs)
                        {
                            await WaitAsync(current.Busy || current.Sticky ? null : ResultHoldMs - visible);
                            if (generation != _generation) return;
                            continue;
                        }
                        await FadeTextAsync(0, 450);
                        if (generation != _generation) return;
                        SetText("", null);
                        current = null;
                        continue;
                    }

                    // Dieselbe Meldung noch einmal: einfach stehen lassen.
                    if (current != null && next.Text == current.Text && ReferenceEquals(next.Brush, current.Brush))
                    {
                        _next = null;
                        current = next;
                        shownAt = Environment.TickCount64;
                        next.Shown.TrySetResult();
                        continue;
                    }

                    if (next.DropCurrent)
                    {
                        next.DropCurrent = false;
                        if (current != null)
                        {
                            current = null;
                            await FadeTextAsync(0, 200);
                            if (generation != _generation) return;
                            SetText("", null);
                            continue;
                        }
                    }

                    long wait = next.Busy ? BusyDelayMs - (Environment.TickCount64 - next.RequestedAt) : 0;
                    if (current != null)
                        wait = Math.Max(wait, (current.Busy ? BusyMinVisibleMs : ResultMinVisibleMs) - visible);
                    if (wait > 0)
                    {
                        await WaitAsync(wait);
                        if (generation != _generation) return;
                        continue;   // inzwischen kann eine neuere Meldung warten
                    }

                    _next = null;
                    if (current != null)
                    {
                        await FadeTextAsync(0, 140);
                        if (generation != _generation) return;
                    }
                    _text.Opacity = 0;
                    SetText(next.Text, next.Brush);
                    await FadeTextAsync(1, 240);
                    if (generation != _generation) return;
                    current = next;
                    shownAt = Environment.TickCount64;
                    next.Shown.TrySetResult();
                }

                _text.Opacity = 1;
                if (_idle != null)
                {
                    await FadeIdleAsync(1, 320);
                    if (generation != _generation) return;
                    if (_next == null) _idle.IsHitTestVisible = true;
                }
            }
            while (_next != null);
            _running = false;
        }

        private void SetText(string text, Brush? brush)
        {
            if (brush != null) _text.Foreground = brush;
            _text.Text = text;
            _layoutChanged();
        }

        /// <summary>Wartet auf eine neue Meldung, höchstens die angegebene Zeit.</summary>
        private Task WaitAsync(long? milliseconds)
        {
            _wake = new TaskCompletionSource();
            return milliseconds is { } ms ? Task.WhenAny(_wake.Task, Task.Delay((int)Math.Max(1, ms))) : _wake.Task;
        }

        private Storyboard? _textFade, _idleFade;

        private async Task FadeTextAsync(double to, int milliseconds)
        {
            var fade = _textFade = BeginFade(_text, to, milliseconds, _textFade);
            await Task.Delay(milliseconds + 20);
            if (_textFade != fade) return;
            _textFade = null;
            _text.Opacity = to;
            fade.Stop();
        }

        /// <summary>Kommt beim Einblenden eine neue Meldung, wird an der erreichten Deckkraft umgekehrt.</summary>
        private async Task FadeIdleAsync(double to, int milliseconds)
        {
            var fade = _idleFade = BeginFade(_idle!, to, milliseconds, _idleFade);
            if (to > 0)
            {
                await WaitAsync(milliseconds + 20);
                if (_next != null) return;   // Animation läuft weiter, bis die nächste sie übernimmt
            }
            else
            {
                await Task.Delay(milliseconds + 20);
            }
            if (_idleFade != fade) return;
            _idleFade = null;
            _idle!.Opacity = to;
            fade.Stop();
        }

        private static Storyboard BeginFade(UIElement element, double to, int milliseconds, Storyboard? running)
        {
            double from = element.Opacity;
            running?.Stop();
            element.Opacity = from;
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Storyboard.SetTarget(animation, element);
            Storyboard.SetTargetProperty(animation, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Begin();
            return storyboard;
        }
    }
}
