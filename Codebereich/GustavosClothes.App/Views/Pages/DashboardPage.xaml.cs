using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GustavosClothes.App.Settings;
using GustavosClothes.License;

namespace GustavosClothes.App.Views.Pages;

public partial class DashboardPage : Page
{
    private bool _entrancePlayed;

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { RefreshStats(); PlayEntrance(); };
    }

    // Staggered fade + slight rise for each card the first time the dashboard is shown — a premium
    // landing cascade. Per-card fresh transforms (no shared-Freezable trap); opacity+translate only,
    // so it never affects layout. Runs once so re-navigating to the dashboard doesn't re-animate.
    private void PlayEntrance()
    {
        if (_entrancePlayed) return;
        _entrancePlayed = true;

        var cards = QuickStartPanel.Children.OfType<UIElement>()
            .Concat(StatsPanel.Children.OfType<UIElement>())
            .ToList();

        int i = 0;
        foreach (var card in cards)
        {
            var tt = new TranslateTransform(0, 16);
            card.RenderTransform = tt;
            card.Opacity = 0;

            var begin = TimeSpan.FromMilliseconds(i++ * 45);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(260)))
                { BeginTime = begin, EasingFunction = ease };
            var rise = new DoubleAnimation(16, 0, new Duration(TimeSpan.FromMilliseconds(300)))
                { BeginTime = begin, EasingFunction = ease };

            // Hand RenderTransform back to the card's style (its hover ScaleTransform) once the
            // entrance settles — otherwise this one-off TranslateTransform would block the hover scale.
            var animated = card;
            rise.Completed += (_, _) => animated.ClearValue(RenderTransformProperty);

            card.BeginAnimation(OpacityProperty, fade);
            tt.BeginAnimation(TranslateTransform.YProperty, rise);
        }
    }

    // Live "at a glance" figures pulled fresh each time the dashboard is shown.
    private void RefreshStats()
    {
        int assets = AppState.CurrentProject?.AllDrawables.Count() ?? 0;
        StatAssets.Text = assets.ToString();

        var lic = AppState.License;
        StatLicense.Text = lic?.Tier switch
        {
            LicenseTier.Pro   => "PRO",
            LicenseTier.Basic => "BASIC",
            _                 => "—",
        };
        StatLicenseUser.Text = string.IsNullOrWhiteSpace(lic?.Username) ? "" : $"👤 {lic!.Username}";

        var gta = AppState.Settings.GtaVFolder;
        if (string.IsNullOrWhiteSpace(gta) || !Directory.Exists(gta))
        {
            StatGta.Text = "Nicht gesetzt";
            StatGtaHint.Text = "In Einstellungen wählen →";
        }
        else
        {
            StatGta.Text = "✓ Erkannt";
            StatGtaHint.Text = Path.GetFileName(gta.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
    }

    // Quick-start cards navigate to the matching section via the shell.
    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string tag)
            MainWindow.Instance?.GoTo(tag);
    }
}
