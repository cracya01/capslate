using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Capslate.UI;

/// <summary>Height → CornerRadius of half the height (pill / circle shapes).</summary>
public sealed class HalfConverter : IValueConverter
{
    public static readonly HalfConverter Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => new CornerRadius(value is double d ? d / 2 : 0);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>"#RRGGBB" → brush.</summary>
public sealed class HexBrushConverter : IValueConverter
{
    public static readonly HexBrushConverter Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(value as string ?? "#888888"));
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>bool → "on" / null, for the icon buttons' filled state.</summary>
public sealed class OnTagConverter : IValueConverter
{
    public static readonly OnTagConverter Instance = new();
    public object? Convert(object value, Type t, object p, CultureInfo c) => value is true ? "on" : null;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Font size setting → size used for result text (one point larger, like the Mac version).</summary>
public sealed class PlusOneConverter : IValueConverter
{
    public static readonly PlusOneConverter Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => value is double d ? d + 1 : 15.0;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
