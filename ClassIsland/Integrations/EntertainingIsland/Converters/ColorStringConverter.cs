using System;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace ClassIsland.Integrations.EntertainingIsland.Converters;

/// <summary>
/// 在设置中保存的颜色字符串（#AARRGGBB / #RRGGBB）与 Avalonia.Media.Color 之间双向转换，
/// 供片头动画颜色选择器绑定使用。回写时保留 Alpha 通道，方便配置半透明背景。
/// </summary>
public sealed class ColorStringConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string text && Color.TryParse(text, out var color))
        {
            return color;
        }

        return Colors.White;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Color color)
        {
            return $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        }

        return BindingOperations.DoNothing;
    }
}
