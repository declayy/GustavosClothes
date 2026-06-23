using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Views.Dialogs;

/// <summary>
/// Asks the user to assign a clothing category to files whose type could not be detected
/// from the name. Returns a map of file-path → chosen <see cref="DrawableType"/>, or null on cancel.
/// </summary>
public partial class CategoryPickerDialog : Window
{
    public sealed class TypeOption
    {
        public DrawableType Value { get; init; }
        public string Label { get; init; } = "";
    }

    public sealed class Row
    {
        public string FilePath { get; init; } = "";
        public string FileName => Path.GetFileNameWithoutExtension(FilePath);
        public DrawableType Selected { get; set; } = DrawableType.Top;
    }

    public IReadOnlyList<TypeOption> TypeOptions { get; }
    private readonly ObservableCollection<Row> _rows = new();

    private CategoryPickerDialog(IEnumerable<string> files)
    {
        InitializeComponent();

        TypeOptions = System.Enum.GetValues<DrawableType>()
            .Select(t => new TypeOption { Value = t, Label = t.Label() })
            .ToList();

        foreach (var f in files)
            _rows.Add(new Row { FilePath = f, Selected = DrawableType.Top });

        DataContext = this;
        RowsHost.ItemsSource = _rows;
    }

    /// <summary>Shows the dialog. Returns chosen categories per file, or null if cancelled.</summary>
    public static Dictionary<string, DrawableType>? Ask(Window? owner, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return new Dictionary<string, DrawableType>();
        var dlg = new CategoryPickerDialog(files);
        if (owner != null) dlg.Owner = owner;
        return dlg.ShowDialog() == true
            ? dlg._rows.ToDictionary(r => r.FilePath, r => r.Selected)
            : null;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void ApplyAll_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ApplyAllCombo.SelectedValue is not DrawableType t) return;
        foreach (var r in _rows) r.Selected = t;
        // Rebind so the per-row ComboBoxes reflect the bulk choice.
        RowsHost.ItemsSource = null;
        RowsHost.ItemsSource = _rows;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) { DialogResult = true; Close(); }
    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}
