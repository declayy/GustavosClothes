using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Dialogs;

/// <summary>
/// Build-time dialog: lets the user give every part a readable name (e.g. "ADVHose") before the
/// resource is built. Names are written straight back onto the drawables, so they persist in the
/// project/library and feed the build's install note.
/// </summary>
public partial class BuildNamingDialog : Window
{
    public sealed class Row : INotifyPropertyChanged
    {
        public ClothDrawable Drawable { get; init; } = null!;
        public string Badge => (Drawable.Sex == ClothSex.Male ? "♂ " : "♀ ") + Drawable.Type.Label();
        public string SubText => $"[{Drawable.Index:D3}]  {Drawable.Textures.Count} Textur(en)";

        private string _name = "";
        public string Name
        {
            get => _name;
            set { _name = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly ObservableCollection<Row> _rows = new();

    /// <summary>True when the user ticked "don't ask again".</summary>
    public bool DontAskAgain { get; private set; }

    private BuildNamingDialog(IReadOnlyList<ClothDrawable> drawables)
    {
        InitializeComponent();
        foreach (var d in drawables.OrderBy(d => d.Sex).ThenBy(d => d.Type).ThenBy(d => d.Index))
            _rows.Add(new Row { Drawable = d, Name = d.Name });
        RowsHost.ItemsSource = _rows;
    }

    /// <summary>
    /// Shows the naming dialog. On confirm, writes the (sanitized, non-empty) names back onto the
    /// drawables and returns true. Returns false if the user cancelled.
    /// </summary>
    public static bool Ask(Window? owner, IReadOnlyList<ClothDrawable> drawables, out bool dontAskAgain)
    {
        dontAskAgain = false;
        if (drawables.Count == 0) return true;

        var dlg = new BuildNamingDialog(drawables);
        if (owner != null) dlg.Owner = owner;
        if (dlg.ShowDialog() != true) return false;

        foreach (var r in dlg._rows)
        {
            var n = (r.Name ?? "").Trim();
            if (n.Length > 0) r.Drawable.Name = n;   // empty → keep the existing name
        }
        dontAskAgain = dlg.DontAskAgain;
        return true;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DontAskAgain = DontAskCheck.IsChecked == true;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}
