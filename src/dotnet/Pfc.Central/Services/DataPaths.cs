// SPDX-License-Identifier: GPL-3.0-only
namespace Pfc.Central.Services;

internal static class DataPaths
{
    /// <summary>The data directory; a relative path is relative to the content root.</summary>
    public static string Resolve(CentralOptions options, IHostEnvironment environment) =>
        Path.GetFullPath(options.DataDirectory, environment.ContentRootPath);
}
