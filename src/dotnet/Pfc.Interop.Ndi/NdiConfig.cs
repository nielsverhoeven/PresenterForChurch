// SPDX-License-Identifier: GPL-3.0-only WITH LicenseRef-PfC-NDI-exception
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Pfc.Interop.Ndi;

/// <summary>
/// Per-gateway NDI configuration: written as <c>ndi-config.v1.json</c> into a directory of
/// its own, which <c>NDI_CONFIG_DIR</c> points to before the runtime loads. This is how
/// a gateway is bound to one network card (R6) and to a discovery server.
/// </summary>
public sealed record NdiConfig(
    IReadOnlyList<string> AllowedAdapters,
    string? DiscoveryServers,
    string? SendGroups)
{
    public const string FileName = "ndi-config.v1.json";

    public bool IsEmpty => AllowedAdapters.Count == 0 && DiscoveryServers is null && SendGroups is null;

    /// <summary>The JSON document, in the structure of the NDI configuration file.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteStartObject("ndi");
            if (AllowedAdapters.Count > 0)
            {
                w.WriteStartObject("adapters");
                w.WriteStartArray("allowed");
                foreach (var a in AllowedAdapters)
                    w.WriteStringValue(a);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            if (DiscoveryServers is not null)
            {
                w.WriteStartObject("networks");
                w.WriteString("discovery", DiscoveryServers);
                w.WriteEndObject();
            }
            if (SendGroups is not null)
            {
                w.WriteStartObject("groups");
                w.WriteString("send", SendGroups);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Writes the file into <paramref name="directory"/> and points <c>NDI_CONFIG_DIR</c> of
    /// this process at it. Must run before <see cref="NdiRuntime.Load"/>.
    /// </summary>
    public void Apply(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(System.IO.Path.Combine(directory, FileName), ToJson());
        SetNativeEnvironment("NDI_CONFIG_DIR", System.IO.Path.GetFullPath(directory));
    }

    /// <summary>
    /// Sets an environment variable so that native code sees it. On Windows .NET writes
    /// through to the process environment; on Unix it keeps a private copy, so libc's
    /// <c>setenv</c> is called as well.
    /// </summary>
    public static void SetNativeEnvironment(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        if (!OperatingSystem.IsWindows())
        {
            if (LibC.setenv(name, value, 1) != 0)
                throw new InvalidOperationException($"setenv({name}) failed.");
        }
    }
}

internal static partial class LibC
{
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int setenv(string name, string value, int overwrite);
}
