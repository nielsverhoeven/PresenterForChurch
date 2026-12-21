// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Resources;

namespace Pfc.Remote.Core;

/// <summary>
/// UI strings (English in <c>Resources/AppResources.resx</c>; Dutch, German and French in <c>.nl</c>, <c>.de</c> and <c>.fr.resx</c>). The language follows the device:
/// the runtime sets <see cref="CultureInfo.CurrentUICulture"/> from the system language.
/// </summary>
public static class AppResources
{
    private static readonly ResourceManager Manager = new(typeof(AppResources).FullName!, typeof(AppResources).Assembly);

    /// <summary>Overrides the culture (tests, previews); null follows <see cref="CultureInfo.CurrentUICulture"/>.</summary>
    public static CultureInfo? Culture { get; set; }

    /// <summary>The string for <paramref name="key"/>; the key itself (in brackets) when it is missing, so a gap is visible.</summary>
    public static string Get(string key) => Manager.GetString(key, Culture ?? CultureInfo.CurrentUICulture) ?? $"[{key}]";

    /// <summary>The string for <paramref name="key"/> with <see cref="string.Format(IFormatProvider, string, object[])"/> applied.</summary>
    public static string Format(string key, params object[] args) =>
        string.Format(Culture ?? CultureInfo.CurrentUICulture, Get(key), args);

    /// <summary>The resource manager, for completeness checks.</summary>
    internal static ResourceManager ResourceManager => Manager;
}
