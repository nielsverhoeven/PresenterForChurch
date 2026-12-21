// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Controls;

namespace Pfc.Desktop.Views.Live;

/// <summary>The strip that replaces the Live column in a narrow window (work package UX4).</summary>
public sealed partial class LiveStripView : UserControl
{
    /// <summary>Below this width the strip shows the audience picture only, so that the live and next text keep their room.</summary>
    private const double AllPicturesWidth = 940;

    /// <summary>Creates the view.</summary>
    public LiveStripView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool all = e.NewSize.Width >= AllPicturesWidth;
            StreamPicture.IsVisible = all;
            StagePicture.IsVisible = all;
        };
    }
}
