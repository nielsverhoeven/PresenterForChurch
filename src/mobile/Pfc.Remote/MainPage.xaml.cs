// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Remote;

public partial class MainPage : ContentPage
{
    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
