// SPDX-License-Identifier: GPL-3.0-only
using CommunityToolkit.Mvvm.ComponentModel;
using Pfc.Remote.Core;

namespace Pfc.Remote;

public sealed partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    private string _status = $"Not connected (API v{CoreInfo.ApiVersion})";
}
