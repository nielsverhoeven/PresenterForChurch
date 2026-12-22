// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Pfc.Desktop.Views.Sources;

/// <summary>
/// A text field inside a list row for typing a new name. It takes the focus when it appears; Enter or leaving the field
/// confirms (<see cref="CommittedEvent"/>), Escape cancels (<see cref="CancelledEvent"/>).
/// </summary>
public sealed class RenameBox : TextBox
{
    /// <summary>Raised when the name is confirmed.</summary>
    public static readonly RoutedEvent<RoutedEventArgs> CommittedEvent =
        RoutedEvent.Register<RenameBox, RoutedEventArgs>(nameof(Committed), RoutingStrategies.Bubble);

    /// <summary>Raised when typing is cancelled.</summary>
    public static readonly RoutedEvent<RoutedEventArgs> CancelledEvent =
        RoutedEvent.Register<RenameBox, RoutedEventArgs>(nameof(Cancelled), RoutingStrategies.Bubble);

    private bool _done = true;

    /// <summary>Creates the field.</summary>
    public RenameBox() => Classes.Add("rename");

    /// <summary>Raised when the name is confirmed.</summary>
    public event EventHandler<RoutedEventArgs> Committed
    {
        add => AddHandler(CommittedEvent, value);
        remove => RemoveHandler(CommittedEvent, value);
    }

    /// <summary>Raised when typing is cancelled.</summary>
    public event EventHandler<RoutedEventArgs> Cancelled
    {
        add => AddHandler(CancelledEvent, value);
        remove => RemoveHandler(CancelledEvent, value);
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(TextBox);

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && change.GetNewValue<bool>())
        {
            Begin();
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (IsVisible)
        {
            Begin();
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Finish(CommittedEvent);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Finish(CancelledEvent);
            e.Handled = true;
        }
        else
        {
            base.OnKeyDown(e);
        }
    }

    /// <inheritdoc />
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Finish(CommittedEvent);
    }

    private void Begin()
    {
        _done = false;
        // After the row is laid out: a field that is not yet arranged cannot take the focus.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (!_done && IsEffectivelyVisible)
                {
                    Focus();
                    SelectAll();
                }
            },
            DispatcherPriority.Loaded);
    }

    private void Finish(RoutedEvent<RoutedEventArgs> routedEvent)
    {
        if (!_done)
        {
            _done = true;
            RaiseEvent(new RoutedEventArgs(routedEvent));
        }
    }
}
