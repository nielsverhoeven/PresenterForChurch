// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Pfc.Desktop.Resources;

namespace Pfc.Desktop.Views;

/// <summary>A small window shown while the library opens (or when it cannot be opened).</summary>
public sealed class StartupWindow : Window
{
    private readonly TextBlock _text;

    /// <summary>Creates the window.</summary>
    public StartupWindow()
    {
        Width = 420;
        Height = 160;
        Title = "Presenter for Church";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        CanResize = false;
        _text = new TextBlock
        {
            Text = Loc.Get("Startup.Opening"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(20),
            Foreground = Pfc.Desktop.Controls.Tokens.Brush("TextStrong"),
        };
        Content = _text;
    }

    /// <summary>Shows why the app cannot start.</summary>
    public void ShowError(string message) => _text.Text = Loc.Format("Startup.Failed", message);
}
