// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Markup.Xaml;

namespace Pfc.Desktop.Resources;

/// <summary>XAML markup extension that looks up a UI string: <c>Text="{res:T Key}"</c>.</summary>
public sealed class TExtension : MarkupExtension
{
    /// <summary>Creates the extension.</summary>
    public TExtension(string key) => Key = key;

    /// <summary>The resource key.</summary>
    public string Key { get; set; }

    /// <inheritdoc />
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.Get(Key);
}
