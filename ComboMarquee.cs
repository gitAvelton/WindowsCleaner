using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WindowsCleaner
{
    /// <summary>
    /// Laufschrift für ein Auswahlfeld: Ist der gewählte Text zu lang, läuft er beim Drüberfahren nach links,
    /// bis das Ende zu sehen ist, hält eine Sekunde an und läuft wieder zurück.
    /// </summary>
    internal sealed class ComboMarquee
    {
        private const double PixelsPerSecond = 45;

        private readonly ComboBox _combo;
        private readonly Canvas _layer = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly TextBlock _text = new() { TextWrapping = TextWrapping.NoWrap };
        private readonly TranslateTransform _shift = new();
        private FrameworkElement? _original;
        private Storyboard? _run;

        /// <summary>Auswahlfeld samt Laufschrift-Ebene; statt des Auswahlfelds in die Oberfläche einsetzen.</summary>
        public Grid Host { get; }

        public ComboMarquee(ComboBox combo)
        {
            _combo = combo;
            _text.RenderTransform = _shift;
            _layer.Children.Add(_text);
            Host = new Grid { VerticalAlignment = VerticalAlignment.Center };
            Host.Children.Add(combo);
            Host.Children.Add(_layer);

            combo.PointerEntered += (_, _) => Start();
            combo.PointerExited += (_, _) => Stop();
            combo.PointerCanceled += (_, _) => Stop();
            combo.DropDownOpened += (_, _) => Stop();
            combo.SelectionChanged += (_, _) => Stop();
            combo.Unloaded += (_, _) => Stop();
        }

        private void Start()
        {
            if (_run != null || _combo.IsDropDownOpen) return;
            if (FindPart(_combo, "ContentPresenter") is not { } presenter || FindText(presenter) is not { } shown) return;

            _text.Text = shown.Text;
            _text.FontSize = shown.FontSize;
            _text.FontFamily = shown.FontFamily;
            _text.FontWeight = shown.FontWeight;
            _text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));

            var origin = shown.TransformToVisual(Host).TransformPoint(new Windows.Foundation.Point(0, 0));
            double right = presenter.TransformToVisual(Host).TransformPoint(new Windows.Foundation.Point(presenter.ActualWidth, 0)).X;
            double room = right - origin.X;
            double overflow = _text.DesiredSize.Width - room;
            if (room <= 0 || overflow <= 0.5) return;

            Canvas.SetLeft(_text, origin.X);
            Canvas.SetTop(_text, origin.Y);
            _layer.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(origin.X, 0, room, Host.ActualHeight) };
            _layer.Visibility = Visibility.Visible;
            _original = shown;
            shown.Opacity = 0;

            // hin – 1 s Pause – zurück – kurze Pause, solange die Maus darauf bleibt
            double travel = Math.Max(0.5, overflow / PixelsPerSecond);
            double back = travel + 1 + travel;
            var frames = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            void At(double seconds, double x) => frames.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds)), Value = x });
            At(0, 0);
            At(0.3, 0);
            At(0.3 + travel, -overflow);
            At(1.3 + travel, -overflow);
            At(0.3 + back, 0);
            At(1.0 + back, 0);
            Storyboard.SetTarget(frames, _shift);
            Storyboard.SetTargetProperty(frames, "X");
            _run = new Storyboard();
            _run.Children.Add(frames);
            _run.Begin();
        }

        private void Stop()
        {
            if (_run == null) return;
            _run.Stop();
            _run = null;
            _shift.X = 0;
            _layer.Visibility = Visibility.Collapsed;
            if (_original != null) _original.Opacity = 1;
            _original = null;
        }

        private static FrameworkElement? FindPart(DependencyObject parent, string name)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is FrameworkElement element && element.Name == name) return element;
                if (FindPart(child, name) is { } found) return found;
            }
            return null;
        }

        private static TextBlock? FindText(DependencyObject parent)
        {
            if (parent is TextBlock text) return text;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindText(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
            return null;
        }
    }
}
