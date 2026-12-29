// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Central.Resources;
using Pfc.Domain;
using Pfc.Domain.ThemeEditing;

namespace Pfc.Central.Editing;

/// <summary>
/// A theme of the library in the theme editor: the shared <see cref="ThemeDraft"/>, with the background picture as a media item. While
/// it is being edited the draft carries the id of that item in the place of the path, so that undo covers it as well.
/// </summary>
public sealed class ThemeEditModel
{
    /// <summary>Most characters in the name of a theme.</summary>
    public const int MaxNameLength = 100;

    private ThemeEditModel(ThemePayload payload) => Draft = new ThemeDraft(Carry(payload));

    /// <summary>The theme that is being edited.</summary>
    public ThemeDraft Draft { get; }

    /// <summary>The background picture.</summary>
    public Guid? BackgroundMediaId
    {
        get => Guid.TryParse(Draft.Theme.BackgroundImagePath, out Guid id) ? id : null;
        set => Draft.Edit(t => t with { BackgroundImagePath = value?.ToString("D") }, null);
    }

    public static ThemeEditModel From(ThemePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return new ThemeEditModel(payload);
    }

    /// <summary>A new theme from a built-in template, with the name of the template; the general one when there is no such template.</summary>
    public static ThemeEditModel FromTemplate(string? key, UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ThemeTemplate template = ThemeTemplates.All.FirstOrDefault(t => t.Key == key) ?? ThemeTemplates.For(ThemeKind.General)[0];
        return From(new ThemePayload(template.Theme with { Name = text.Template(template.Key) }));
    }

    /// <summary>What must be put right before the theme can be saved.</summary>
    public IReadOnlyList<string> Problems(UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Draft.Name))
        {
            problems.Add(text["Themes.NameMissing"]);
        }

        problems.AddRange(Draft.InvalidColors.Order().Select(c => text["Themes.ColorInvalid", text.Color(c)]));
        return problems;
    }

    /// <summary>What is stored when the theme is saved now.</summary>
    public ThemePayload ToPayload()
    {
        Theme theme = Draft.ToSave;
        return ThemePayload.From(theme with { Name = theme.Name.Trim() }, BackgroundMediaId);
    }

    /// <summary>The theme was stored. What was changed since <paramref name="sent"/> stays, as a change to it.</summary>
    /// <param name="stored">What was stored.</param>
    /// <param name="sent">The draft it was made of.</param>
    public void Saved(ThemePayload stored, Theme sent)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (ReferenceEquals(Draft.Theme, sent))
        {
            Draft.Load(Carry(stored), keepUndo: true);
        }
        else
        {
            Draft.Rebase(Carry(stored));
        }
    }

    private static Theme Carry(ThemePayload payload) => payload.Theme with { BackgroundImagePath = payload.BackgroundMediaId?.ToString("D") };
}
