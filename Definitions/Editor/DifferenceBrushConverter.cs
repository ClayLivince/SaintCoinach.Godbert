using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using SaintCoinach.Schema.Calibration;

namespace Godbert.Definitions.Editor;

/// <summary>Cell background for a name difference: orange = renamed, blue = the other side knows more, grey = only written differently.</summary>
public sealed class DifferenceBrushConverter : IValueConverter
{
    public static readonly DifferenceBrushConverter Instance = new();

    private static readonly IBrush Renamed = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0x98, 0x00));
    private static readonly IBrush TheyKnowMore = new SolidColorBrush(Color.FromArgb(0x50, 0x21, 0x96, 0xF3));
    private static readonly IBrush Cosmetic = new SolidColorBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));

    public static IBrush For(NameDifference d) =>
        d switch
        {
            NameDifference.Renamed or NameDifference.RestructuredRenamed or NameDifference.IndexShifted =>
                Renamed,
            NameDifference.UnknownHere or NameDifference.MissingHere => TheyKnowMore,
            NameDifference.Brace
            or NameDifference.IndexForm
            or NameDifference.IndexOrCase
            or NameDifference.IndexOrder
            or NameDifference.Restructured => Cosmetic,
            _ => Brushes.Transparent,
        };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is NameDifference d ? For(d) : Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Red background for columns with validation issues.</summary>
public sealed class IssueBrushConverter : IValueConverter
{
    public static readonly IssueBrushConverter Instance = new();
    private static readonly IBrush Issue = new SolidColorBrush(Color.FromArgb(0x60, 0xF4, 0x43, 0x36));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Issue : Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
