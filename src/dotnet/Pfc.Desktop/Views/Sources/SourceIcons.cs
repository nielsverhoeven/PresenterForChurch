// SPDX-License-Identifier: GPL-3.0-only
using Avalonia.Data.Converters;
using Avalonia.Media;
using Pfc.Desktop.Controls;
using Pfc.Desktop.ViewModels;

namespace Pfc.Desktop.Views.Sources;

/// <summary>The icons of the rows of the source list.</summary>
public static class SourceIcons
{
    /// <summary>Kind of source to icon geometry.</summary>
    public static FuncValueConverter<SourceKind, Geometry?> ForKind { get; } = new(kind => Tokens.Resource(kind switch
    {
        SourceKind.Service => "IconService",
        SourceKind.AllSongs => "IconSong",
        SourceKind.Songbook => "IconSongbook",
        SourceKind.Texts => "IconText",
        SourceKind.Pictures => "IconImage",
        _ => "IconBible",
    }) as Geometry);
}
