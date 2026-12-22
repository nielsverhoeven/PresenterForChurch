// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pfc.Central.Contracts;

/// <summary>JSON conventions of the sync protocol: camel-case names, enums as strings, nulls left out.</summary>
public static class CentralJson
{
    /// <summary>The serializer options of the protocol. Read-only.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>Serialises a payload to its canonical element.</summary>
    public static JsonElement ToElement<T>(T payload) => JsonSerializer.SerializeToElement(payload, Options);

    /// <summary>Reads a payload; null when the element is not an object of that shape.</summary>
    public static T? Read<T>(JsonElement? element)
        where T : class
    {
        if (element is not { ValueKind: JsonValueKind.Object } e)
        {
            return null;
        }

        try
        {
            return e.Deserialize<T>(Options);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Content hash of an item: SHA-256 (lower-case hexadecimal) over the kind, the canonical JSON of the typed payload and the blob hash.
    /// The server and the application compute it the same way, so equal content gives an equal hash on both sides.
    /// </summary>
    public static string ContentHash<T>(string kind, T payload, string? blobHash = null)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload, Options);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(kind + "\n"));
        hash.AppendData(json);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes("\n" + (blobHash ?? string.Empty)));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
