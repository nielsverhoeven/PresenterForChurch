// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;

namespace Pfc.Desktop.Views.Settings;

/// <summary>
/// One row of a settings page: a name, one line of explanation and the control on the right (the content). The look is in
/// <c>Styles/Settings.axaml</c>. With the class <c>stacked</c> the content sits below the text and takes the full width
/// (a folder field, a table).
/// </summary>
public sealed class SettingRow : ContentControl
{
    /// <summary>The name of the setting.</summary>
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<SettingRow, string?>(nameof(Title));

    /// <summary>One line of explanation (optional).</summary>
    public static readonly StyledProperty<string?> HelpProperty = AvaloniaProperty.Register<SettingRow, string?>(nameof(Help));

    /// <summary>The name of the setting.</summary>
    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    /// <summary>One line of explanation (optional).</summary>
    public string? Help { get => GetValue(HelpProperty); set => SetValue(HelpProperty, value); }
}
