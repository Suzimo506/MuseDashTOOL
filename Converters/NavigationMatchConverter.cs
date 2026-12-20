using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MdModManager.ViewModels;

namespace MdModManager.Converters;

public sealed class NavigationMatchConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (parameter is not Type type) return false;
        if (type == typeof(AlbumCollectionViewModel) &&
            value is AlbumDetailViewModel or CommunityCategoryDetailViewModel) return true;
        return type.IsInstanceOfType(value);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
