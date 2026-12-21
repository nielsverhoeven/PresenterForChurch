// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Domain;

namespace Pfc.Server.Simulator;

/// <summary>A built-in service with invented placeholder content.</summary>
internal static class DemoService
{
    public static CompiledService Create() => new(1, "Demo service",
    [
        Text("welcome", "Welcome", "Welcome to the demo service", "Please silence your phones"),
        Song("song-1", "Placeholder Song One", 1,
            ("V1", "First placeholder line\nSecond placeholder line"),
            ("C", "Chorus placeholder line\nAnother chorus line"),
            ("V2", "Third placeholder line\nFourth placeholder line"),
            ("C", "Chorus placeholder line\nAnother chorus line")),
        Reading("reading-1", "Placeholder Reading 1:1-4",
            ("Placeholder Reading 1:1-2", "1 Placeholder verse one.\n2 Placeholder verse two."),
            ("Placeholder Reading 1:3-4", "3 Placeholder verse three.\n4 Placeholder verse four.")),
        Song("song-2", "Placeholder Song Two", 2,
            ("V1", "Lorem placeholder line\nIpsum placeholder line"),
            ("B", "Bridge placeholder line\nBridge placeholder line two"),
            ("C", "Closing chorus placeholder\nClosing chorus placeholder two")),
        Text("announcements", "Announcements", "Placeholder announcement one", "Placeholder announcement two", "Placeholder announcement three"),
        Text("blessing", "Blessing", "Placeholder blessing text"),
    ]);

    private static CompiledServiceItem Text(string id, string title, params string[] slides) =>
        new(id, ServiceItemKind.TextSlides, title, null, slides.Select((t, i) => new Slide($"T{i + 1}", t)).ToArray());

    private static CompiledServiceItem Song(string id, string title, long songId, params (string Label, string Text)[] slides) =>
        new(id, ServiceItemKind.Song, title, null, slides.Select(s => new Slide(s.Label, s.Text)).ToArray(), songId);

    private static CompiledServiceItem Reading(string id, string title, params (string Label, string Text)[] slides) =>
        new(id, ServiceItemKind.BiblePassage, title, null, slides.Select(s => new Slide(s.Label, s.Text)).ToArray());
}
