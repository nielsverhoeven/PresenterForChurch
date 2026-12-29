// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
using Pfc.Central.Resources;
using Pfc.Domain;

namespace Pfc.Central.Services;

/// <summary>How serious a finding is. Nothing blocks saving or marking a service ready.</summary>
public enum IssueSeverity
{
    /// <summary>Something will be missing or wrong during the service.</summary>
    Problem,

    /// <summary>Worth a look.</summary>
    Warning,

    /// <summary>Only to know.</summary>
    Info,
}

/// <summary>One finding; <see cref="EntryId"/> is set when it is about one item of the order.</summary>
public sealed record ServiceIssue(IssueSeverity Severity, string Message, string? EntryId = null);

/// <summary>What is missing before a service is ready.</summary>
public static class ServiceChecker
{
    public static IReadOnlyList<ServiceIssue> Check(ServicePayload service, ServiceReferences references, DateOnly today, UiText text)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(text);
        var issues = new List<ServiceIssue>();
        if (service.Entries.Count == 0)
        {
            issues.Add(new ServiceIssue(IssueSeverity.Problem, text["Services.Check.Empty"]));
        }

        if (service.DefaultThemeId is { } defaultTheme && !references.Themes.ContainsKey(defaultTheme))
        {
            issues.Add(new ServiceIssue(IssueSeverity.Problem, text["Services.Check.DefaultTheme"]));
        }

        for (int i = 0; i < service.Entries.Count; i++)
        {
            ServiceEntry entry = service.Entries[i];
            (int number, string title) = (i + 1, ServiceText.Describe(entry, references, text).Title);
            void Add(IssueSeverity severity, string message) => issues.Add(new ServiceIssue(severity, text["Services.Check.Item", number, title, message], entry.Id));

            if (entry.ThemeId is { } theme && !references.Themes.ContainsKey(theme))
            {
                Add(IssueSeverity.Problem, text["Services.Check.Theme"]);
            }

            switch (entry.Kind)
            {
                case ServiceEntryKind.Song:
                    if (entry.SongId is not { } songId || !references.Songs.TryGetValue(songId, out SongPayload? song))
                    {
                        Add(IssueSeverity.Problem, text["Services.Check.Song"]);
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(song.CcliNumber) && string.IsNullOrWhiteSpace(song.Copyright))
                    {
                        Add(IssueSeverity.Warning, text["Services.Check.NoCcli"]);
                    }

                    if (entry.Arrangement is { } wanted && !song.Arrangements.Any(a => string.Equals(a.Name, wanted, StringComparison.OrdinalIgnoreCase)))
                    {
                        Add(IssueSeverity.Warning, text["Services.Check.Arrangement"]);
                    }

                    break;

                case ServiceEntryKind.Bible:
                    if (string.IsNullOrEmpty(entry.TranslationId) || !references.Bibles.ContainsKey(entry.TranslationId))
                    {
                        Add(IssueSeverity.Problem, text["Services.Check.Translation", entry.TranslationId]);
                    }

                    if (!BibleReference.TryParse(entry.Reference, out _))
                    {
                        Add(IssueSeverity.Problem, text["Services.Check.Reference"]);
                    }

                    break;

                case ServiceEntryKind.Media:
                    if (entry.MediaId is not { } mediaId || !references.Media.TryGetValue(mediaId, out MediaRef? media))
                    {
                        Add(IssueSeverity.Problem, text["Services.Check.Media"]);
                    }
                    else if (media.Payload.MediaType != "image")
                    {
                        Add(IssueSeverity.Problem, text["Services.Check.NotImage"]);
                    }
                    else if (!MediaFiles.IsShownByApplication(media.Payload.FileName))
                    {
                        Add(IssueSeverity.Problem, text["Services.Check.ImageType"]);
                    }

                    break;
            }
        }

        if (service.Date < today)
        {
            issues.Add(new ServiceIssue(IssueSeverity.Info, text["Services.Check.Past"]));
        }

        return issues;
    }
}
