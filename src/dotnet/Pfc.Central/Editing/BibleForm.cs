// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;
using Pfc.Central.Resources;

namespace Pfc.Central.Editing;

/// <summary>The metadata of a Bible as the form holds it.</summary>
public sealed partial class BibleForm
{
    public string TranslationId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string LicenceNote { get; set; } = string.Empty;

    /// <summary>What stops the form from being saved. <paramref name="takenIds"/> are the ids of the other Bibles.</summary>
    public IReadOnlyList<string> Validate(IEnumerable<string> takenIds, UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<string>();
        string id = TranslationId.Trim();
        if (!IdRegex().IsMatch(id))
        {
            problems.Add(text["Bibles.Problem.Id"]);
        }
        else if (takenIds.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add(text["Bibles.Problem.IdTaken", id]);
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            problems.Add(text["Bibles.Problem.Name"]);
        }

        if (string.IsNullOrWhiteSpace(Language))
        {
            problems.Add(text["Bibles.Problem.Language"]);
        }

        return problems;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9\-]{1,32}\z")]
    private static partial Regex IdRegex();
}
