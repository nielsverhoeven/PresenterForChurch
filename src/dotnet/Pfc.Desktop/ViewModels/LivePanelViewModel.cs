// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>One output picture of the Live column (a bitmap fed from <see cref="IPreviewSource"/>).</summary>
public sealed partial class OutputViewViewModel : ObservableObject
{
    private byte[] _buffer = [];
    private long _lastFrame = -1;
    private readonly List<Func<bool>> _watchers = [];
    private bool _everWatched;

    /// <summary>True while this is the output the large picture shows.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>True while the Live column shows this output: it is the chosen one, or all three are shown.</summary>
    [ObservableProperty]
    private bool _isShown;

    [ObservableProperty]
    private bool _hasSignal;

    [ObservableProperty]
    private bool _hasAlpha;

    [ObservableProperty]
    private bool _isStale;

    /// <summary>Creates the view for a profile.</summary>
    public OutputViewViewModel(PreviewProfile profile) => Profile = profile;

    /// <summary>The profile this view shows.</summary>
    public PreviewProfile Profile { get; }

    /// <summary>Title shown above the view.</summary>
    public string Title => Loc.Get("Output." + Profile);

    /// <summary>The bitmap, or null before the first frame.</summary>
    public WriteableBitmap? Bitmap { get; private set; }

    /// <summary>Raised on the UI thread when the bitmap content changed.</summary>
    public event Action? FrameChanged;

    /// <summary>
    /// True when somebody looks at this picture: a control that shows it is on screen now. A picture that no control ever
    /// showed (a host without a window, a test) counts as watched, so that it behaves as before.
    /// </summary>
    public bool IsWatched
    {
        get
        {
            if (!_everWatched)
            {
                return true;
            }

            foreach (Func<bool> onScreen in _watchers)
            {
                if (onScreen())
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>A control starts showing this picture; <paramref name="onScreen"/> says whether it is visible at this moment. Only watched pictures are copied from the preview ring.</summary>
    public void AddWatcher(Func<bool> onScreen)
    {
        _everWatched = true;
        _watchers.Add(onScreen);
    }

    /// <summary>A control stops showing this picture.</summary>
    public void RemoveWatcher(Func<bool> onScreen) => _watchers.Remove(onScreen);

    /// <summary>Copies a newer frame into the bitmap when there is one. Returns true when the picture changed.</summary>
    public bool Update(IPreviewSource source)
    {
        bool stale = source.HeartbeatAge(Profile) > IPreviewSource.StaleAfter;
        if (stale != IsStale)
        {
            IsStale = stale;
            FrameChanged?.Invoke();
        }

        if (!source.TryGetSize(Profile, out int w, out int h) || w <= 0 || h <= 0)
        {
            if (HasSignal)
            {
                HasSignal = false;
                FrameChanged?.Invoke();
            }

            return false;
        }

        int needed = checked(w * h * 4);
        if (_buffer.Length < needed)
        {
            _buffer = new byte[needed];
        }

        if (!source.TryCopyNewest(Profile, _lastFrame, _buffer.AsSpan(0, needed), out PreviewFrameInfo info) || info.Width <= 0 || info.Height <= 0)
        {
            return false;
        }

        _lastFrame = info.FrameId;
        if (Bitmap is null || Bitmap.PixelSize.Width != info.Width || Bitmap.PixelSize.Height != info.Height)
        {
            Bitmap?.Dispose();
            Bitmap = new WriteableBitmap(new PixelSize(info.Width, info.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        using (ILockedFramebuffer fb = Bitmap.Lock())
        {
            int rowBytes = info.Width * 4;
            for (int y = 0; y < info.Height; y++)
            {
                Marshal.Copy(_buffer, y * info.Stride, fb.Address + (y * fb.RowBytes), rowBytes);
            }
        }

        HasAlpha = info.HasAlpha;
        HasSignal = true;
        FrameChanged?.Invoke();
        return true;
    }
}

/// <summary>The Live column: one large picture of the chosen output (or all three), the live and next text and the clock.</summary>
public sealed partial class LivePanelViewModel : ObservableObject
{
    private readonly IPreviewSource _source;
    private readonly TimeProvider _time;
    private bool _stopped;

    /// <summary>The output the large picture shows.</summary>
    [ObservableProperty]
    private OutputViewViewModel _selected;

    /// <summary>True when the three outputs are shown below each other instead of the chosen one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOne))]
    private bool _showAll;

    [ObservableProperty]
    private string _nextText = string.Empty;

    [ObservableProperty]
    private string _liveText = string.Empty;

    [ObservableProperty]
    private string _clock = string.Empty;

    /// <summary>Creates the panel.</summary>
    public LivePanelViewModel(IPreviewSource source, TimeProvider time)
    {
        _source = source;
        _time = time;
        Views = [new OutputViewViewModel(PreviewProfile.Audience), new OutputViewViewModel(PreviewProfile.Stream), new OutputViewViewModel(PreviewProfile.Stage)];
        _selected = Views[0];
        MarkSelected();
        Clock = FormatClock();
        NextText = Loc.Get("Live.NextNone");
    }

    /// <summary>True when only the chosen output is shown.</summary>
    public bool ShowOne => !ShowAll;

    /// <summary>Chooses the output of the large picture (a tab above it) and goes back to one picture.</summary>
    [RelayCommand]
    private void Select(OutputViewViewModel? view)
    {
        if (view is not null && Views.Contains(view))
        {
            Selected = view;
            ShowAll = false;
        }
    }

    /// <summary>Chooses the next output (the strip of a narrow window has no room for tabs).</summary>
    [RelayCommand]
    private void SelectNext() => Select(Views[(Views.ToList().IndexOf(Selected) + 1) % Views.Count]);

    /// <summary>Switches between the chosen output and all three (double-click on the picture).</summary>
    [RelayCommand]
    private void ToggleAll() => ShowAll = !ShowAll;

    partial void OnSelectedChanged(OutputViewViewModel value) => MarkSelected();

    partial void OnShowAllChanged(bool value) => MarkSelected();

    // With all three on screen no single tab is the open one.
    private void MarkSelected()
    {
        foreach (OutputViewViewModel v in Views)
        {
            v.IsSelected = !ShowAll && ReferenceEquals(v, Selected);
            v.IsShown = ShowAll || ReferenceEquals(v, Selected);
        }
    }

    /// <summary>The Audience, Stream and Stage views.</summary>
    public IReadOnlyList<OutputViewViewModel> Views { get; }

    /// <summary>Pulls new preview frames for the pictures that are shown (called by a 10 Hz UI timer) and updates the clock.</summary>
    public void Tick()
    {
        if (Volatile.Read(ref _stopped))
        {
            return;
        }

        // Only the pictures that are on screen are copied: one in the normal layout, where version 0.1 copied three.
        foreach (OutputViewViewModel v in Views)
        {
            if (v.IsWatched)
            {
                v.Update(_source);
            }
        }

        Clock = FormatClock();
    }

    /// <summary>
    /// Stops reading the preview source for good (shutdown). Called on the UI thread before the host disposes the preview rings,
    /// so that no tick can still be copying from a mapping that is being closed.
    /// </summary>
    public void Stop() => Volatile.Write(ref _stopped, true);

    /// <summary>Renders the state (UI thread).</summary>
    public void Update(ShowState state)
    {
        LiveText = state.Live is { } l ? Loc.Format("Live.Now", l.Label, l.ItemTitle) : Loc.Get("Live.NothingLive");
        NextText = state.Next is { } n
            ? (state.Live is { } cur && cur.ItemId == n.ItemId ? Loc.Format("Live.Next", n.Label) : Loc.Format("Live.NextItem", n.Label, n.ItemTitle))
            : Loc.Get("Live.NextNone");
    }

    private string FormatClock() => _time.GetLocalNow().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
