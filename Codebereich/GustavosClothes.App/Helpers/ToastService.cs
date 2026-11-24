using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace GustavosClothes.App.Helpers;

public enum ToastType { Info, Success, Error, Warning }

/// <summary>Lightweight in-app toast notifications (top-right), a premium replacement for MessageBox.</summary>
public static class ToastService
{
    // Set once by MainWindow so the service can reach the overlay host.
    public static ItemsControl? Host { get; set; }

    public static void Info(string message)    => Show(message, ToastType.Info);
    public static void Success(string message) => Show(message, ToastType.Success);
    public static void Error(string message)   => Show(message, ToastType.Error);
    public static void Warning(string message) => Show(message, ToastType.Warning);

    public static void Show(string message, ToastType type = ToastType.Info)
    {
        var host = Host;
        if (host == null) return;

        void Build()
        {
            var (accent, glyph) = type switch
            {
                ToastType.Success => (Color.FromRgb(0x10, 0xB9, 0x81), "✓"),
                ToastType.Error   => (Color.FromRgb(0xEF, 0x44, 0x44), "✕"),
                ToastType.Warning => (Color.FromRgb(0xE8, 0xA9, 0x2A), "⚠"),
                _                 => (Color.FromRgb(0x7C, 0x3A, 0xED), "ℹ"),
            };

            var card = new Border
            {
                CornerRadius   = new CornerRadius(10),
                Background     = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x26)),
                BorderBrush    = new SolidColorBrush(accent),
                BorderThickness= new Thickness(1, 1, 1, 1),
                Padding        = new Thickness(14, 11, 16, 11),
                Margin         = new Thickness(0, 0, 0, 10),
                MaxWidth       = 360,
                HorizontalAlignment = HorizontalAlignment.Right,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                { Color = accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.45 },
                Opacity = 0,
                RenderTransform = new TranslateTransform(40, 0),
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = glyph,
                Foreground = new SolidColorBrush(accent),
                FontWeight = FontWeights.Bold,
                FontSize = 15,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF1, 0xF0, 0xFF)),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 310,
            });
            card.Child = row;
            host.Items.Add(card);

            // Slide + fade in.
            card.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(180))));
            ((TranslateTransform)card.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(40, 0, new Duration(TimeSpan.FromMilliseconds(220)))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

            // Auto-dismiss after a few seconds with fade-out.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.6) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                var fade = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(260)));
                fade.Completed += (_, _) => host.Items.Remove(card);
                card.BeginAnimation(UIElement.OpacityProperty, fade);
            };
            timer.Start();
        }

        if (host.Dispatcher.CheckAccess()) Build();
        else host.Dispatcher.Invoke(Build);
    }
}
