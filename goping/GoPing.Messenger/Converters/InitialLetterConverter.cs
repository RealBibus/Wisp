using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace GoPing.Converters;

public sealed class InitialLetterConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = (value as string)?.Trim() ?? string.Empty;
        return text.Length == 0 ? "?" : StringInfo.GetNextTextElement(text).ToUpperInvariant();
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => BindingOperations.DoNothing;
}
