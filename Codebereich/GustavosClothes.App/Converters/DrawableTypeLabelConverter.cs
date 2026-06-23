using System.Globalization;
using System.Windows.Data;
using GustavosClothes.Core.Models;

namespace GustavosClothes.App.Converters;

/// <summary>Shows a DrawableType as its friendly German label while the bound value stays the enum.</summary>
public class DrawableTypeLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is DrawableType t ? t.Label() : value?.ToString() ?? string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => System.Windows.Data.Binding.DoNothing;
}
