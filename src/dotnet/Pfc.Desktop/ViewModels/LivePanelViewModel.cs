// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using Pfc.Desktop.Hosting;
using Pfc.Desktop.Resources;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>One small output view of the Live panel (a bitmap fed from <see cref="IPreviewSource"/>).</summary>
public sealed partial class OutputViewViewModel : ObservableObject
{
    private byte[] _buffer = [];
    private long _lastFrame = -1;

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

/// <summary>The LIVE panel: three output views, the next slide and the clock.</summary>
public sealed partial class LivePanelViewModel : ObservableObject
{
    private readonly IPreviewSource _source;
    private readonly TimeProvider _time;
    private bool _stopped;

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
        Clock = FormatClock();
        NextText = Loc.Get("Live.NextNone");
    }

    /// <summary>The Audience, Stream and Stage views.</summary>
    public IReadOnlyList<OutputViewViewModel> Views { get; }

    /// <summary>Pulls new preview frames (called by a 10 Hz UI timer) and updates the clock.</summary>
    public void Tick()
    {
        if (Volatile.Read(ref _stopped))
        {
            return;
        }

        foreach (OutputViewViewModel v in Views)
        {
            v.Update(_source);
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
