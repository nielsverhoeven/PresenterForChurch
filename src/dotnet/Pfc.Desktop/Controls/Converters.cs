// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Pfc.Desktop.ViewModels;
using Pfc.Domain;

namespace Pfc.Desktop.Controls;

/// <summary>Converters used by the XAML.</summary>
public static class Converters
{
    private static object? Lookup(string key) =>
        Application.Current is { } app && app.TryGetResource(key, Avalonia.Styling.ThemeVariant.Dark, out object? value) ? value : null;

    /// <summary>Status level to brush.</summary>
    public static FuncValueConverter<StatusLevel, IBrush?> StatusBrush { get; } = new(level =>
    {
        string key = level switch
        {
            StatusLevel.Green => "OkBrush",
            StatusLevel.Orange => "WarnBrush",
            StatusLevel.Red => "BadBrush",
            _ => "IdleBrush",
        };
        return Lookup(key) as IBrush;
    });

    /// <summary>Service item kind to icon geometry.</summary>
    public static FuncValueConverter<ServiceItemKind, Geometry?> KindIcon { get; } = new(kind =>
    {
        string key = kind switch
        {
            ServiceItemKind.Song => "IconSong",
            ServiceItemKind.BiblePassage => "IconBible",
            ServiceItemKind.Image => "IconImage",
            _ => "IconText",
        };
        return Lookup(key) as Geometry;
    });

    /// <summary>A colour text (#RRGGBB) to a brush; transparent when it does not parse.</summary>
    public static FuncValueConverter<string?, IBrush?> ColorBrush { get; } = new(text =>
        Color.TryParse(text?.Trim() ?? string.Empty, out Color c) ? new SolidColorBrush(c) : Brushes.Transparent);

    /// <summary>True when an integer is zero.</summary>
    public static FuncValueConverter<int, bool> IsZero { get; } = new(n => n == 0);

    /// <summary>True when the number is not zero.</summary>
    public static FuncValueConverter<int, bool> IsNotZero { get; } = new(n => n != 0);

    /// <summary>True when a string is not empty.</summary>
    public static FuncValueConverter<string?, bool> NotEmpty { get; } = new(s => !string.IsNullOrEmpty(s));
}
