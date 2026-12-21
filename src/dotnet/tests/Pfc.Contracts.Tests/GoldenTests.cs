// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using System.Text.Json.Nodes;
using Pfc.Contracts;

namespace Pfc.Contracts.Tests;

public sealed class GoldenTests
{
    public static IEnumerable<object[]> Files() => Samples.All.Select(s => new object[] { s.File });

    private static string GoldenDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "schema", "contracts", "golden");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        throw new DirectoryNotFoundException("schema/contracts/golden not found above " + AppContext.BaseDirectory);
    }

    private static string Normalise(string json) =>
        JsonNode.Parse(json)!.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    [Fact]
    public void Every_golden_file_has_a_sample_and_vice_versa()
    {
        string[] onDisk = Directory.GetFiles(GoldenDir(), "*.json").Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        string[] inCode = Samples.All.Select(s => s.File).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(inCode, onDisk);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Serialised_sample_matches_golden_file(string file)
    {
        Samples.Sample sample = Samples.All.Single(s => s.File == file);
        string golden = File.ReadAllText(Path.Combine(GoldenDir(), file));
        Assert.Equal(Normalise(golden), Normalise(sample.Serialize()));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Golden_file_deserialises_to_the_sample(string file)
    {
        Samples.Sample sample = Samples.All.Single(s => s.File == file);
        string golden = File.ReadAllText(Path.Combine(GoldenDir(), file));
        object? parsed = sample.Deserialize(golden);
        Assert.NotNull(parsed);
        Assert.IsType(sample.Value.GetType(), parsed);
        // Round trip: the parsed object serialises to the same JSON again (records hold lists, so compare as JSON).
        Assert.Equal(Normalise(golden), Normalise(RoundTrip(sample, parsed)));
    }

    private static string RoundTrip(Samples.Sample sample, object parsed) => parsed switch
    {
        ClientMessage c => PfcJson.Serialize(c),
        ServerMessage s => PfcJson.Serialize(s),
        _ => JsonSerializer.Serialize(parsed, PfcJsonContext.Default.GetTypeInfo(parsed.GetType())!),
    };

    [Fact]
    public void Events_never_carry_the_service_outline()
    {
        string json = PfcJson.Serialize(new EventMessage(1, Samples.Live));
        Assert.DoesNotContain("service", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_message_type_is_rejected()
    {
        Assert.Throws<JsonException>(() => PfcJson.DeserializeClient("""{"type":"nope"}"""));
    }

    [Fact]
    public void Type_discriminator_may_appear_after_other_properties()
    {
        var msg = PfcJson.DeserializeClient("""{"deviceName":"x","apiVersion":1,"type":"hello"}""");
        Assert.Equal(new HelloMessage(1, "x"), msg);
    }

    [Fact]
    public void Unknown_properties_are_ignored_for_forward_compatibility()
    {
        var msg = PfcJson.DeserializeServer("""{"type":"bye","reason":"revoked","future":123}""");
        Assert.Equal(new ByeMessage(ByeReasons.Revoked), msg);
    }

    /// <summary>Regenerates the golden files; run with PFC_UPDATE_GOLDEN=1 and review the diff.</summary>
    [Fact]
    public void Update_golden_files_when_requested()
    {
        if (Environment.GetEnvironmentVariable("PFC_UPDATE_GOLDEN") != "1")
        {
            return;
        }

        string dir = GoldenDir();
        var indented = new JsonSerializerOptions { WriteIndented = true };
        foreach (Samples.Sample s in Samples.All)
        {
            File.WriteAllText(Path.Combine(dir, s.File), JsonNode.Parse(s.Serialize())!.ToJsonString(indented) + "\n");
        }
    }
}
