// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using Pfc.Central.Contracts;
using Pfc.Central.Editing;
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
    public static IReadOnlyList<ServiceIssue> Check(ServicePayload service, ServiceReferences references, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(references);
        var issues = new List<ServiceIssue>();
        if (service.Entries.Count == 0)
        {
            issues.Add(new ServiceIssue(IssueSeverity.Problem, "The service is empty."));
        }

        if (service.DefaultThemeId is { } defaultTheme && !references.Themes.ContainsKey(defaultTheme))
        {
            issues.Add(new ServiceIssue(IssueSeverity.Problem, "The default theme of the service is not on the server any more."));
        }

        for (int i = 0; i < service.Entries.Count; i++)
        {
            ServiceEntry entry = service.Entries[i];
            string name = string.Create(CultureInfo.InvariantCulture, $"Item {i + 1} ({ServiceText.Describe(entry, references).Title})");
            void Add(IssueSeverity severity, string message) => issues.Add(new ServiceIssue(severity, $"{name}: {message}", entry.Id));

            if (entry.ThemeId is { } theme && !references.Themes.ContainsKey(theme))
            {
                Add(IssueSeverity.Problem, "its theme is not on the server any more.");
            }

            switch (entry.Kind)
            {
                case ServiceEntryKind.Song:
                    if (entry.SongId is not { } songId || !references.Songs.TryGetValue(songId, out SongPayload? song))
                    {
                        Add(IssueSeverity.Problem, "the song is deleted or missing.");
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(song.CcliNumber) && string.IsNullOrWhiteSpace(song.Copyright))
                    {
                        Add(IssueSeverity.Warning, "no CCLI number and no copyright line.");
                    }

                    if (entry.Arrangement is { } wanted && !song.Arrangements.Any(a => string.Equals(a.Name, wanted, StringComparison.OrdinalIgnoreCase)))
                    {
                        Add(IssueSeverity.Warning, "the chosen arrangement does not exist any more; the default is used.");
                    }

                    break;

                case ServiceEntryKind.Bible:
                    if (string.IsNullOrEmpty(entry.TranslationId) || !references.Bibles.ContainsKey(entry.TranslationId))
                    {
                        Add(IssueSeverity.Problem, $"the translation \"{entry.TranslationId}\" is not on the server.");
                    }

                    if (!BibleReference.TryParse(entry.Reference, out _))
                    {
                        Add(IssueSeverity.Problem, "the reference cannot be read.");
                    }

                    break;

                case ServiceEntryKind.Media:
                    if (entry.MediaId is not { } mediaId || !references.Media.TryGetValue(mediaId, out MediaRef? media))
                    {
                        Add(IssueSeverity.Problem, "the media file is deleted or missing.");
                    }
                    else if (media.Payload.MediaType != "image")
                    {
                        Add(IssueSeverity.Problem, "not an image; the application shows only images.");
                    }
                    else if (!MediaFiles.IsShownByApplication(media.Payload.FileName))
                    {
                        Add(IssueSeverity.Problem, "the application shows only PNG, JPG and WebP pictures.");
                    }

                    break;
            }
        }

        if (service.Date < today)
        {
            issues.Add(new ServiceIssue(IssueSeverity.Info, "The date is in the past."));
        }

        return issues;
    }
}
