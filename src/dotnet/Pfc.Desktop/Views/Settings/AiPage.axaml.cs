// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Settings;

/// <summary>The AI tools page: Claude and other AI tools on this PC.</summary>
public sealed partial class AiPage : UserControl
{
    /// <summary>Creates the page.</summary>
    public AiPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel vm)
            {
                vm.Ai.WriteClipboard = text => TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.CompletedTask;
            }
        };
    }
}
