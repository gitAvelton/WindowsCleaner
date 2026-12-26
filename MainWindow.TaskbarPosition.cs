using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

namespace WindowsCleaner
{
    /// <summary>
    /// Zeile "Position der Taskleiste": vier Pfeile um einen kleinen Bildschirm, in dem die Leiste an die gewählte
    /// Kante gleitet. Die Ausrichtung der Symbole darunter richtet sich danach (links bzw. oben).
    /// </summary>
    public sealed partial class MainWindow
    {
        private const string TaskbarPositionId = "TaskbarPosition";
        private const double ScreenWidth = 46, ScreenHeight = 28, BarThickness = 5;
        // Rechts vom Wort so viel Platz wie links bis zum sichtbaren (i): Spaltenabstand 14 + Rand im 28er-Feld 7
        private const double ControlSpacing = 4, BadgeGap = 21;

        private readonly Dictionary<TaskbarEdge, ToggleButton> _edgeButtons = new();
        private TextBlock? _edgeName;
        private Rectangle? _edgeBar;
        private Storyboard? _edgeGlide;
        private TaskbarEdge _edge = TaskbarEdge.Bottom;
        private TaskbarEdge? _edgeWanted;
        private bool _edgeApplying;

        private FrameworkElement BuildTaskbarPositionRow()
        {
            _edgeName = new TextBlock
            {
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var badge = new Border
            {
                MinWidth = 66,   // gleiche Breite für alle Wörter, die Pfeile bleiben an ihrem Platz
                Padding = new Thickness(10, 3, 10, 4),
                Margin = new Thickness(0, 0, BadgeGap - ControlSpacing, 0),
                CornerRadius = new CornerRadius(10),
                VerticalAlignment = VerticalAlignment.Center,
                Background = ThemeBrush("SubtleFillColorSecondaryBrush"),
                Child = _edgeName
            };

            _edgeBar = new Rectangle { Fill = ThemeBrush("AccentFillColorDefaultBrush"), RadiusX = 1.5, RadiusY = 1.5 };
            var canvas = new Canvas { Width = ScreenWidth, Height = ScreenHeight };
            canvas.Children.Add(_edgeBar);
            var screen = new Border
            {
                Padding = new Thickness(1),
                Margin = new Thickness(2, 0, 2, 0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                BorderBrush = ThemeBrush("ControlStrongStrokeColorDefaultBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = canvas
            };

            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = ControlSpacing };
            controls.Children.Add(badge);
            controls.Children.Add(EdgeButton(TaskbarEdge.Left, "\uE72B"));
            controls.Children.Add(EdgeButton(TaskbarEdge.Top, "\uE74A"));
            controls.Children.Add(screen);
            controls.Children.Add(EdgeButton(TaskbarEdge.Bottom, "\uE74B"));
            controls.Children.Add(EdgeButton(TaskbarEdge.Right, "\uE72A"));
            ShowEdge(TaskbarPosition.Get(), animate: false);
            return BuildTweakRow(TaskbarPositionId, GroupGlyphs[TweakService.GroupTaskbar], controls);
        }

        private ToggleButton EdgeButton(TaskbarEdge edge, string glyph)
        {
            var button = new ToggleButton
            {
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center,
                Content = new FontIcon { Glyph = glyph, FontSize = 12 }
            };
            string name = Loc.Get($"TaskbarEdge_{edge}");
            AutomationProperties.SetAutomationId(button, $"TaskbarEdge{edge}");
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.Click += async (_, _) => await ApplyEdgeAsync(edge);
            _edgeButtons[edge] = button;
            return button;
        }

        /// <summary>Kante anzeigen: Knopf, Wort, gleitende Leiste und die passende Beschriftung der Ausrichtung.</summary>
        private void ShowEdge(TaskbarEdge edge, bool animate)
        {
            if (_edgeBar == null || _edgeName == null) return;
            foreach (var (key, button) in _edgeButtons)
                button.IsChecked = key == edge;
            _edgeName.Text = Loc.Get($"TaskbarEdge_{edge}");
            bool moved = _edge != edge;
            _edge = edge;
            UpdateAlignmentTexts();
            if (animate && !moved) return;

            bool vertical = TaskbarPosition.IsVertical(edge);
            double width = vertical ? BarThickness : ScreenWidth, height = vertical ? ScreenHeight : BarThickness;
            double left = edge == TaskbarEdge.Right ? ScreenWidth - BarThickness : 0;
            double top = edge == TaskbarEdge.Bottom ? ScreenHeight - BarThickness : 0;
            if (!animate)
            {
                _edgeGlide?.Stop();
                _edgeBar.Width = width;
                _edgeBar.Height = height;
                Canvas.SetLeft(_edgeBar, left);
                Canvas.SetTop(_edgeBar, top);
                return;
            }

            // Startet immer dort, wo die Leiste gerade zu sehen ist – auch mitten in einer Bewegung.
            var from = (_edgeBar.Width, _edgeBar.Height, Canvas.GetLeft(_edgeBar), Canvas.GetTop(_edgeBar));
            _edgeGlide?.Stop();
            _edgeBar.Width = width;
            _edgeBar.Height = height;
            Canvas.SetLeft(_edgeBar, left);
            Canvas.SetTop(_edgeBar, top);
            var glide = new Storyboard { FillBehavior = FillBehavior.Stop };
            void Animate(string property, double start, double end)
            {
                var animation = new DoubleAnimation
                {
                    From = start,
                    To = end,
                    Duration = new Duration(TimeSpan.FromMilliseconds(260)),
                    EnableDependentAnimation = true,
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                };
                Storyboard.SetTarget(animation, _edgeBar);
                Storyboard.SetTargetProperty(animation, property);
                glide.Children.Add(animation);
            }
            Animate("Width", from.Item1, width);
            Animate("Height", from.Item2, height);
            Animate("(Canvas.Left)", from.Item3, left);
            Animate("(Canvas.Top)", from.Item4, top);
            _edgeGlide = glide;
            glide.Begin();
        }

        private async Task ApplyEdgeAsync(TaskbarEdge edge)
        {
            ShowEdge(edge, animate: true);   // sofort reagieren; Windows folgt gleich danach
            _edgeWanted = edge;
            _tweaksVersion++;
            if (_edgeApplying) return;   // die laufende Änderung nimmt den neuesten Wunsch gleich mit

            _edgeApplying = true;
            _tweaksApplying++;
            bool ok = true;
            try
            {
                while (_edgeWanted is { } wanted)
                {
                    _edgeWanted = null;
                    ok = TaskbarPosition.Get() == wanted || await Task.Run(() => TaskbarPosition.Set(wanted));
                }
            }
            catch (Exception ex)
            {
                ok = false;
                App.LogError("Position der Taskleiste", ex);
            }
            finally
            {
                _edgeApplying = false;
                _tweaksApplying--;
            }
            ShowEdge(TaskbarPosition.Get(), animate: true);
            if (!ok) ShowToast(Loc.Get("TaskbarPosition_Failed"), showRestart: false);
        }
    }
}
