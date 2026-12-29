// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Central.Contracts;
using Pfc.Central.Resources;
using Pfc.Domain;

namespace Pfc.Central.Editing;

/// <summary>A section in the song editor. <see cref="Key"/> identifies it while kind and number change.</summary>
public sealed class SectionEdit
{
    public Guid Key { get; } = Guid.NewGuid();
    public SectionKind Kind { get; set; }
    public int Number { get; set; } = 1;
    public string CustomName { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;

    public string Label => SongSection.LabelFor(Kind, Number, Kind == SectionKind.Other ? CustomName.Trim() : null);
}

/// <summary>An arrangement in the song editor. It points to sections by key, so that renumbering a section keeps it.</summary>
public sealed class ArrangementEdit
{
    public Guid Key { get; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public List<Guid> Sections { get; } = [];
}

/// <summary>The form of the song editor, mapped from and to <see cref="SongPayload"/>.</summary>
public sealed class SongEditModel
{
    public string Title { get; set; } = string.Empty;

    /// <summary>One author per line.</summary>
    public string Authors { get; set; } = string.Empty;

    public string Copyright { get; set; } = string.Empty;
    public string CcliNumber { get; set; } = string.Empty;
    public string Songbook { get; set; } = string.Empty;
    public string SongbookNumber { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public List<SectionEdit> Sections { get; } = [];
    public List<ArrangementEdit> Arrangements { get; } = [];

    /// <summary>Key of the default arrangement; null = sections in order.</summary>
    public Guid? DefaultArrangement { get; set; }

    /// <summary>A new song with one empty verse.</summary>
    public static SongEditModel New()
    {
        var model = new SongEditModel();
        model.AddSection(SectionKind.Verse);
        return model;
    }

    public static SongEditModel From(SongPayload song)
    {
        ArgumentNullException.ThrowIfNull(song);
        var model = new SongEditModel
        {
            Title = song.Title,
            Authors = string.Join('\n', song.Authors),
            Copyright = song.Copyright ?? string.Empty,
            CcliNumber = song.CcliNumber ?? string.Empty,
            Songbook = song.Songbook ?? string.Empty,
            SongbookNumber = song.SongbookNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Language = song.Language ?? string.Empty,
        };
        model.Sections.AddRange(song.Sections.Select(s => new SectionEdit
        {
            Kind = s.Kind,
            Number = s.Number,
            CustomName = s.CustomName ?? string.Empty,
            Text = string.Join('\n', s.Lines),
        }));
        foreach (Arrangement arrangement in song.Arrangements)
        {
            var edit = new ArrangementEdit { Name = arrangement.Name };
            foreach (string label in arrangement.SectionLabels)
            {
                // A label without a section has no effect in the application and is left out.
                SectionEdit? section = model.Sections.FirstOrDefault(s => string.Equals(s.Label, label, StringComparison.OrdinalIgnoreCase));
                if (section is not null)
                {
                    edit.Sections.Add(section.Key);
                }
            }

            model.Arrangements.Add(edit);
            if (model.DefaultArrangement is null && string.Equals(arrangement.Name, song.DefaultArrangement, StringComparison.OrdinalIgnoreCase))
            {
                model.DefaultArrangement = edit.Key;
            }
        }

        return model;
    }

    /// <summary>Adds a section with the next free number of its kind.</summary>
    public SectionEdit AddSection(SectionKind kind)
    {
        var section = new SectionEdit { Kind = kind, Number = NextNumber(kind) };
        Sections.Add(section);
        return section;
    }

    /// <summary>Changes the kind of a section and gives it the next free number of that kind.</summary>
    public void SetKind(SectionEdit section, SectionKind kind)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section.Kind == kind)
        {
            return;
        }

        section.Number = NextNumber(kind);
        section.Kind = kind;
    }

    /// <summary>Removes a section, also from every arrangement.</summary>
    public void RemoveSection(SectionEdit section)
    {
        ArgumentNullException.ThrowIfNull(section);
        Sections.Remove(section);
        foreach (ArrangementEdit arrangement in Arrangements)
        {
            arrangement.Sections.RemoveAll(k => k == section.Key);
        }
    }

    public ArrangementEdit AddArrangement(UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int n = Arrangements.Count + 1;
        while (Arrangements.Any(a => string.Equals(a.Name, text["Songs.Arrangement", n], StringComparison.OrdinalIgnoreCase)))
        {
            n++;
        }

        var arrangement = new ArrangementEdit { Name = text["Songs.Arrangement", n] };
        arrangement.Sections.AddRange(Sections.Select(s => s.Key));
        Arrangements.Add(arrangement);
        return arrangement;
    }

    public void RemoveArrangement(ArrangementEdit arrangement)
    {
        ArgumentNullException.ThrowIfNull(arrangement);
        Arrangements.Remove(arrangement);
        if (DefaultArrangement == arrangement.Key)
        {
            DefaultArrangement = null;
        }
    }

    /// <summary>The label of a section by key; empty when it is gone.</summary>
    public string LabelOf(Guid key) => Sections.FirstOrDefault(s => s.Key == key)?.Label ?? string.Empty;

    /// <summary>What stops the song from being saved; empty when it may be saved.</summary>
    public IReadOnlyList<string> Validate(UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Title))
        {
            problems.Add(text["Songs.Problem.Title"]);
        }

        if (!string.IsNullOrWhiteSpace(SongbookNumber) && ParseNumber(SongbookNumber) is null)
        {
            problems.Add(text["Songs.Problem.Number"]);
        }

        if (Sections.Any(s => s.Number < 1 || s.Number > 999))
        {
            problems.Add(text["Songs.Problem.SectionNumber"]);
        }

        foreach (IGrouping<string, SectionEdit> group in Sections.GroupBy(s => s.Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            problems.Add(text["Songs.Problem.SameLabel", group.Key]);
        }

        if (Arrangements.Any(a => string.IsNullOrWhiteSpace(a.Name)))
        {
            problems.Add(text["Songs.Problem.ArrangementName"]);
        }

        foreach (IGrouping<string, ArrangementEdit> group in Arrangements.Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .GroupBy(a => a.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            problems.Add(text["Songs.Problem.SameArrangement", group.Key]);
        }

        foreach (ArrangementEdit empty in Arrangements.Where(a => a.Sections.Count == 0))
        {
            problems.Add(text["Songs.Problem.EmptyArrangement", empty.Name]);
        }

        return problems;
    }

    /// <summary>The payload of the form. Call <see cref="Validate"/> first.</summary>
    public SongPayload ToPayload() => new()
    {
        Title = Title.Trim(),
        Authors = [.. SplitLines(Authors).Select(a => a.Trim()).Where(a => a.Length > 0)],
        Copyright = Optional(Copyright),
        CcliNumber = Optional(CcliNumber),
        Songbook = Optional(Songbook),
        SongbookNumber = ParseNumber(SongbookNumber),
        Language = Optional(Language),
        Sections = [.. Sections.Select(s => new SongSection(
            s.Kind, s.Number, TextLines(s.Text), s.Kind == SectionKind.Other ? Optional(s.CustomName) : null))],
        Arrangements = [.. Arrangements.Select(a => new Arrangement(a.Name.Trim(), [.. a.Sections.Select(LabelOf).Where(l => l.Length > 0)]))],
        DefaultArrangement = Arrangements.FirstOrDefault(a => a.Key == DefaultArrangement)?.Name.Trim(),
    };

    /// <summary>The lines of a section: no trailing spaces and no empty lines at the start or the end.</summary>
    public static IReadOnlyList<string> TextLines(string text)
    {
        List<string> lines = [.. SplitLines(text).Select(l => l.TrimEnd())];
        while (lines.Count > 0 && lines[0].Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static string[] SplitLines(string? text) => (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n');

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int? ParseNumber(string value) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    private int NextNumber(SectionKind kind) => Sections.Where(s => s.Kind == kind).Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;
}
