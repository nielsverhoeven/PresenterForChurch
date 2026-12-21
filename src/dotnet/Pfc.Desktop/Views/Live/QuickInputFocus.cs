// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Live;

/// <summary>
/// The keyboard behaviour of the quick inputs, shared by the Live column and the strip of a narrow window: <c>Ctrl+M</c> and
/// <c>Ctrl+L</c> put the cursor in the field, <c>Enter</c> shows, and <c>Escape</c> (or Show, or Clear) gives the keys back to
/// the slides. While a field has the cursor the view model's <see cref="MainViewModel.Prompt"/> is set; that is what the window
/// looks at for <c>Escape</c>.
/// </summary>
internal sealed class QuickInputFocus
{
    private readonly Control _host;
    private readonly TextBox _text;
    private readonly TextBox _role;
    private MainViewModel? _vm;

    private QuickInputFocus(Control host, TextBox text, TextBox role)
    {
        _host = host;
        _text = text;
        _role = role;
        host.DataContextChanged += (_, _) => Bind();
        foreach (TextBox box in new[] { text, role })
        {
            box.Classes.Add("quickinput");
            box.GotFocus += (_, _) => OnGotFocus();
            box.LostFocus += (_, _) => Dispatcher.UIThread.Post(OnLostFocus, DispatcherPriority.Input);
            box.KeyDown += OnKeyDown;
        }

        Bind();
    }

    /// <summary>Wires the two fields of a view (the text and the role).</summary>
    public static void Attach(Control host, TextBox text, TextBox role) => _ = new QuickInputFocus(host, text, role);

    private bool HasCursor => _text.IsFocused || _role.IsFocused;

    private void Bind()
    {
        if (_vm is not null)
        {
            _vm.InputFocusRequested -= OnFocusRequested;
            _vm.PropertyChanged -= OnVmChanged;
        }

        _vm = _host.DataContext as MainViewModel;
        if (_vm is not null)
        {
            _vm.InputFocusRequested += OnFocusRequested;
            _vm.PropertyChanged += OnVmChanged;
        }
    }

    private void OnFocusRequested()
    {
        // The column and the strip both listen; the one that is on screen takes the cursor.
        if (_host.IsEffectivelyVisible && _text.IsEffectivelyVisible)
        {
            _text.Focus();
            _text.SelectAll();
        }
    }

    private void OnGotFocus()
    {
        if (_vm is not null)
        {
            _vm.Prompt = _vm.SelectedInput;
        }
    }

    private void OnLostFocus()
    {
        if (_vm is null || HasCursor || AnyInputHasCursor())
        {
            return;
        }

        // The view was hidden with the cursor in it (the window crossed the narrow limit): the other view takes over.
        if (!_host.IsEffectivelyVisible && _vm.Prompt is not null)
        {
            _vm.RequestInputFocus();
            if (AnyInputHasCursor())
            {
                return;
            }
        }

        _vm.Prompt = null;
    }

    // The column and the strip each have their own fields; both carry the class "quickinput".
    private bool AnyInputHasCursor() =>
        TopLevel.GetTopLevel(_host)?.FocusManager?.GetFocusedElement() is TextBox box && box.Classes.Contains("quickinput");

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Escape, Show and Clear end the input: the cursor leaves the field, so that the keys page the slides again.
        if (e.PropertyName == nameof(MainViewModel.Prompt) && _vm?.Prompt is null && HasCursor)
        {
            TopLevel.GetTopLevel(_host)?.FocusManager?.Focus(null);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _vm?.SelectedInput is not { } input)
        {
            return;
        }

        // Enter shows; on an emptied field it takes off what is on screen (the way to clear a stage message by keyboard).
        if (input.SubmitCommand.CanExecute(null))
        {
            input.SubmitCommand.Execute(null);
            e.Handled = true;
        }
        else if (input.IsOn)
        {
            input.ClearOutputCommand.Execute(null);
            e.Handled = true;
        }
    }
}
