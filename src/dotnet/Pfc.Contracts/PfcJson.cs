// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pfc.Contracts;

/// <summary>Source-generated serializer metadata (trimming and AOT safe). camelCase, enums as strings, nulls omitted.</summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    AllowOutOfOrderMetadataProperties = true,
    WriteIndented = false)]
[JsonSerializable(typeof(ClientMessage))]
[JsonSerializable(typeof(ServerMessage))]
[JsonSerializable(typeof(PairStartRequest))]
[JsonSerializable(typeof(PairStartResponse))]
[JsonSerializable(typeof(PairCompleteRequest))]
[JsonSerializable(typeof(PairCompleteResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(StateResponse))]
[JsonSerializable(typeof(StepRequest))]
[JsonSerializable(typeof(GotoItemRequest))]
[JsonSerializable(typeof(OnOffRequest))]
[JsonSerializable(typeof(ClearRequest))]
[JsonSerializable(typeof(CommandResponse))]
public sealed partial class PfcJsonContext : JsonSerializerContext;

/// <summary>Convenience wrappers around <see cref="PfcJsonContext"/>.</summary>
public static class PfcJson
{
    public static string Serialize(ClientMessage message) => JsonSerializer.Serialize(message, PfcJsonContext.Default.ClientMessage);
    public static string Serialize(ServerMessage message) => JsonSerializer.Serialize(message, PfcJsonContext.Default.ServerMessage);
    public static byte[] SerializeToUtf8(ClientMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, PfcJsonContext.Default.ClientMessage);
    public static byte[] SerializeToUtf8(ServerMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, PfcJsonContext.Default.ServerMessage);

    /// <summary>Parses a client message; null for JSON null. Throws <see cref="JsonException"/> for malformed or unknown messages.</summary>
    public static ClientMessage? DeserializeClient(ReadOnlySpan<byte> utf8) => JsonSerializer.Deserialize(utf8, PfcJsonContext.Default.ClientMessage);
    public static ClientMessage? DeserializeClient(string json) => JsonSerializer.Deserialize(json, PfcJsonContext.Default.ClientMessage);

    /// <summary>Parses a server message; null for JSON null. Throws <see cref="JsonException"/> for malformed or unknown messages.</summary>
    public static ServerMessage? DeserializeServer(ReadOnlySpan<byte> utf8) => JsonSerializer.Deserialize(utf8, PfcJsonContext.Default.ServerMessage);
    public static ServerMessage? DeserializeServer(string json) => JsonSerializer.Deserialize(json, PfcJsonContext.Default.ServerMessage);
}
