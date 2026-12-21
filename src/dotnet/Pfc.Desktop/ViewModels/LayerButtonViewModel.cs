// SPDX-License-Identifier: GPL-3.0-only
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Pfc.Desktop.Resources;
using Pfc.Show;

namespace Pfc.Desktop.ViewModels;

/// <summary>
/// One button of the layer rail beside the live picture. It lights up while its layer is on screen; a click takes that layer
/// off. There is one for every <see cref="ClearLayer"/>.
/// </summary>
public sealed partial class LayerButtonViewModel : ObservableObject
{
    /// <summary>True while the layer is on screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    private bool _isOn;

    /// <summary>Creates the button.</summary>
    public LayerButtonViewModel(ClearLayer layer, ICommand clear)
    {
        Layer = layer;
        ClearCommand = clear;
    }

    /// <summary>The layer.</summary>
    public ClearLayer Layer { get; }

    /// <summary>Clears the layer (through the show controller).</summary>
    public ICommand ClearCommand { get; }

    /// <summary>Key of the icon in the styles of the Live area.</summary>
    public string IconKey => "IconLayer" + Layer;

    /// <summary>Name of the layer.</summary>
    public string Name => Loc.Get(Layer switch
    {
        ClearLayer.Slide => "Live.Layer.Text",
        ClearLayer.LowerThird => "Live.Tab.NameRole",
        ClearLayer.Announcement => "Live.Tab.Notice",
        ClearLayer.Message => "Live.Tab.Message",
        _ => "Live.Layer.All",
    });

    /// <summary>Tooltip and accessible name: the layer, whether it is on screen and what a click does.</summary>
    public string Tip => IsOn ? Loc.Format("Live.Layer.OnTip", Name) : Loc.Format("Live.Layer.OffTip", Name);

    /// <summary>True when the layer is on screen in this state. "All" is on while one of the other layers or the logo is there.</summary>
    public static bool IsOnScreen(ClearLayer layer, ShowState s) => layer switch
    {
        ClearLayer.Slide => s.Live is not null,
        ClearLayer.LowerThird => s.LowerThird is not null,
        ClearLayer.Announcement => s.Announcement is not null,
        ClearLayer.Message => s.Message is not null,
        _ => s.Live is not null || s.LowerThird is not null || s.Announcement is not null || s.Message is not null || s.Logo,
    };
}
