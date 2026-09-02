using System.Windows;
using System.Windows.Controls;

namespace GustavosClothes.App.Views.Pages;

/// <summary>
/// The 6-category launcher (Kleidung, Fahrzeuge, Flugzeuge, Boote, Waffenskins, MLOs) — the app's
/// landing hub. Each card routes into its module: Kleidung enters the existing clothing workflow;
/// the others open their module page via the shell's <see cref="MainWindow.GoTo"/>.
/// </summary>
public partial class CategoryHubPage : Page
{
    public CategoryHubPage() => InitializeComponent();

    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string tag })
            MainWindow.Instance?.GoTo(tag);
    }
}
