using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MdModManager.Services;

namespace MdModManager.Converters;

/// <summary>将字体系列名称字符串转换为 Avalonia FontFamily，用于项目模板。</summary>
public class StringToFontFamilyConverter : IValueConverter
{
    public static readonly StringToFontFamilyConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => AppFonts.Resolve(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
