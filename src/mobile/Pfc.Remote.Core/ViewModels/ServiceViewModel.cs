// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pfc.Contracts;

namespace Pfc.Remote.Core;

/// <summary>One row of the service list.</summary>
public sealed partial class ServiceItemRow : ObservableObject
{
    /// <summary>Creates a row.</summary>
    public ServiceItemRow(int number, ServiceItemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        Number = number;
        Id = info.Id;
        Kind = info.Kind;
        Title = info.Title;
        SlideCount = info.SlideCount;
        SlideCountText = info.SlideCount == 1 ? AppResources.Get("Service_OneSlide") : AppResources.Format("Service_Slides", info.SlideCount);
    }

    /// <summary>1-based position in the service.</summary>
    public int Number { get; }

    /// <summary>Item id.</summary>
    public string Id { get; }

    /// <summary>One of <see cref="ItemKinds"/>.</summary>
    public string Kind { get; }

    /// <summary>Title.</summary>
    public string Title { get; }

    /// <summary>Number of slides.</summary>
    public int SlideCount { get; }

    /// <summary>"3 slides".</summary>
    public string SlideCountText { get; }

    /// <summary>True for the item that is live.</summary>
    [ObservableProperty]
    private bool _isLive;

    internal bool SameContent(ServiceItemInfo info) =>
        Id == info.Id && Kind == info.Kind && Title == info.Title && SlideCount == info.SlideCount;
}

/// <summary>The service list: tap an item to put its first slide live.</summary>
public sealed partial class ServiceViewModel : SessionViewModel
{
    private readonly IHaptics _haptics;
    private ServiceOutline? _outline;

    [ObservableProperty]
    private string _serviceName = string.Empty;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GotoCommand))]
    private bool _canControl;

    /// <summary>Creates the view model.</summary>
    public ServiceViewModel(RemoteSession session, IHaptics haptics, IUiDispatcher dispatcher)
        : base(session, dispatcher)
    {
        ArgumentNullException.ThrowIfNull(haptics);
        _haptics = haptics;
        Attach();
    }

    /// <summary>The items, in service order.</summary>
    public ObservableCollection<ServiceItemRow> Items { get; } = [];

    /// <summary>Puts the first slide of the item live.</summary>
    [RelayCommand(CanExecute = nameof(CanControl))]
    private async Task GotoAsync(ServiceItemRow? row)
    {
        if (row is null)
        {
            return;
        }

        CommandOutcome outcome = await Session.GotoItemAsync(row.Id).ConfigureAwait(false);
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
        ServiceOutline? outline = state.Service;
        if (!ReferenceEquals(outline, _outline))
        {
            _outline = outline;
            Rebuild(outline);
        }

        string? live = state.Live?.ItemId;
        foreach (ServiceItemRow row in Items)
        {
            row.IsLive = live is not null && row.Id == live;
        }
    }

    private void Rebuild(ServiceOutline? outline)
    {
        ServiceName = outline?.Name ?? string.Empty;
        IReadOnlyList<ServiceItemInfo> items = outline?.Items ?? [];
        bool same = items.Count == Items.Count;
        for (int i = 0; same && i < items.Count; i++)
        {
            same = Items[i].SameContent(items[i]);
        }

        if (!same)
        {
            Items.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                Items.Add(new ServiceItemRow(i + 1, items[i]));
            }
        }

        IsEmpty = Items.Count == 0;
    }
}
