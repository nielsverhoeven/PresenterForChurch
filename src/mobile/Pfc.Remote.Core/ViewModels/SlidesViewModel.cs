// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>One slide of the live item as text.</summary>
public sealed partial class SlideRow : ObservableObject
{
    /// <summary>Creates a row.</summary>
    public SlideRow(SlideInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        Index = info.Index;
        Label = info.Label;
        Text = info.Text;
    }

    /// <summary>Zero-based index within the item.</summary>
    public int Index { get; }

    /// <summary>Label ("V1", "Chorus").</summary>
    public string Label { get; }

    /// <summary>Slide text.</summary>
    public string Text { get; }

    /// <summary>True for the live slide.</summary>
    [ObservableProperty]
    private bool _isLive;

    internal bool SameContent(SlideInfo info) => Index == info.Index && Label == info.Label && Text == info.Text;
}

/// <summary>The slides of the live item as a text list: tap a slide to put it live.</summary>
public sealed partial class SlidesViewModel : SessionViewModel
{
    private readonly IHaptics _haptics;
    private string? _itemId;

    [ObservableProperty]
    private string _itemTitle = string.Empty;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GotoCommand))]
    private bool _canControl;

    /// <summary>Creates the view model.</summary>
    public SlidesViewModel(RemoteSession session, IHaptics haptics, IUiDispatcher dispatcher)
        : base(session, dispatcher)
    {
        ArgumentNullException.ThrowIfNull(haptics);
        _haptics = haptics;
        Attach();
    }

    /// <summary>The slides of the live item.</summary>
    public ObservableCollection<SlideRow> Slides { get; } = [];

    /// <summary>Puts a slide live.</summary>
    [RelayCommand(CanExecute = nameof(CanControl))]
    private async Task GotoAsync(SlideRow? row)
    {
        if (row is null || _itemId is null)
        {
            return;
        }

        CommandOutcome outcome = await Session.GotoSlideAsync(_itemId, row.Index).ConfigureAwait(false);
        if (outcome.IsOk)
        {
            _haptics.Success();
        }
        else
        {
            _haptics.Failure();
        }
    }

    /// <inheritdoc />
    protected override void Apply(RemoteState state)
    {
        CanControl = state.CanControl;
        LiveState? live = state.Live;
        _itemId = live?.ItemId;
        ItemTitle = live?.ItemTitle ?? string.Empty;
        IReadOnlyList<SlideInfo> slides = live?.ItemId is null ? [] : live.Slides;
        bool same = slides.Count == Slides.Count;
        for (int i = 0; same && i < slides.Count; i++)
        {
            same = Slides[i].SameContent(slides[i]);
        }

        if (!same)
        {
            Slides.Clear();
            foreach (SlideInfo s in slides)
            {
                Slides.Add(new SlideRow(s));
            }
        }

        int current = live?.SlideIndex ?? -1;
        foreach (SlideRow row in Slides)
        {
            row.IsLive = row.Index == current;
        }

        IsEmpty = Slides.Count == 0;
    }
}
