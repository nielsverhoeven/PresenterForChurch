// SPDX-License-Identifier: GPL-3.0-only
using System.Text.RegularExpressions;

namespace Pfc.Central.Editing;

/// <summary>The metadata of a Bible as the form holds it.</summary>
public sealed partial class BibleForm
{
    public string TranslationId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string LicenceNote { get; set; } = string.Empty;

    /// <summary>What stops the form from being saved. <paramref name="takenIds"/> are the ids of the other Bibles.</summary>
    public IReadOnlyList<string> Validate(IEnumerable<string> takenIds)
    {
        var problems = new List<string>();
        string id = TranslationId.Trim();
        if (!IdRegex().IsMatch(id))
        {
            problems.Add("Give a translation id of 1 to 32 letters, digits or dashes.");
        }
        else if (takenIds.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add($"There is already a Bible with the translation id {id}.");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            problems.Add("Give the Bible a name.");
        }

        if (string.IsNullOrWhiteSpace(Language))
        {
            problems.Add("Give the language, for example en.");
        }

        return problems;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9\-]{1,32}\z")]
    private static partial Regex IdRegex();
}
