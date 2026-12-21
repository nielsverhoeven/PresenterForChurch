// SPDX-License-Identifier: GPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Bible;

/// <summary>
/// The Bible workspace (work package UX7). The view only passes on what a binding cannot: Enter in the reference field, Shift
/// with a click on a verse, and the focus when the workspace opens.
/// </summary>
public sealed partial class BibleWorkspaceView : UserControl
{
    private MainViewModel? _vm;
    private bool _shift;

    /// <summary>Creates the view.</summary>
    public BibleWorkspaceView()
    {
        InitializeComponent();
        ReferenceBox.KeyDown += OnReferenceKeyDown;
        // Shift is remembered on the way down, because the Click of a button does not say which keys were held.
        VerseList.AddHandler(PointerPressedEvent, (_, e) => _shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel, handledEventsToo: true);
        VerseList.AddHandler(KeyDownEvent, (_, e) => _shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_vm is not null)
        {
            _vm.Bible.ReferenceFocusRequested -= FocusReference;
            _vm.Bible.PropertyChanged -= OnBibleChanged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is not null)
        {
            _vm.Bible.ReferenceFocusRequested += FocusReference;
            _vm.Bible.PropertyChanged += OnBibleChanged;
        }
    }

    /// <summary>The cursor goes to the reference field once the workspace is on screen: Ctrl+3, type, Enter.</summary>
    private void FocusReference() => Dispatcher.UIThread.Post(() =>
    {
        if (IsEffectivelyVisible && ReferenceBox.IsEffectivelyVisible)
        {
            ReferenceBox.Focus();
            ReferenceBox.SelectAll();
        }
    }, DispatcherPriority.Input);

    /// <summary>A new passage: its first verse is scrolled into view in the verse list.</summary>
    private void OnBibleChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BibleViewModel.CurrentReference))
        {
            Dispatcher.UIThread.Post(() =>
            {
                // Only when part of the passage is out of sight: then its first verse goes to the top, with one verse above it.
                if (_vm?.Bible.Verses is { } verses && verses.FirstOrDefault(v => v.IsSelected) is { } first
                    && VerseList.ContainerFromItem(first) is { } top
                    && VerseList.ContainerFromItem(verses.Last(v => v.IsSelected)) is { } bottom)
                {
                    double view = VerseScroll.Viewport.Height;
                    double offset = VerseScroll.Offset.Y;
                    if (top.Bounds.Top < offset || bottom.Bounds.Bottom > offset + view)
                    {
                        VerseScroll.Offset = new Vector(0, Math.Max(0, top.Bounds.Top - top.Bounds.Height));
                    }
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private void OnReferenceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _vm is not null)
        {
            // The binding writes the text on every key, so the view model already has what was typed.
            _ = _vm.Bible.LookupAsync();
            ReferenceBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnVerseClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Button { DataContext: BibleVerseRow row })
        {
            _ = _vm.Bible.SelectVerseAsync(row.Number, _shift);
        }

        _shift = false;
    }
}
