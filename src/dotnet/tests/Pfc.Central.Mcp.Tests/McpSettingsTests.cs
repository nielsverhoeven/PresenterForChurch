// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Extensions.Configuration;

namespace Pfc.Central.Mcp.Tests;

public sealed class McpSettingsTests
{
    private const string Key = "pfc_invented";

    private static McpSettings Read(bool http, params (string Name, string Value)[] settings) => McpSettings.Read(
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Name, s.Value))).Build(), http);

    [Fact]
    public void Standard_input_works_with_an_address_and_a_key()
    {
        McpSettings settings = Read(false, (McpSettings.UrlVariable, "https://library.example.org/"), (McpSettings.KeyVariable, Key), (McpSettings.ReadOnlyVariable, "true"));
        Assert.Equal((Key, true, null), (settings.ApiKey, settings.ReadOnly, settings.OAuth));
    }

    [Theory]
    [InlineData("", Key, McpSettings.UrlVariable)]
    [InlineData("library.example.org", Key, McpSettings.UrlVariable)]
    [InlineData("http://library.example.org", Key, McpSettings.AllowHttpVariable)]
    [InlineData("https://name:word@library.example.org", Key, McpSettings.UrlVariable)]
    [InlineData("https://library.example.org", "", McpSettings.KeyVariable)]
    [InlineData("https://library.example.org", "something-else", McpSettings.KeyVariable)]
    public void Wrong_settings_are_named(string url, string key, string named)
    {
        SettingsException ex = Assert.Throws<SettingsException>(() => Read(false, (McpSettings.UrlVariable, url), (McpSettings.KeyVariable, key)));
        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("something-else", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_http_is_for_this_machine_or_on_request()
    {
        Read(false, (McpSettings.UrlVariable, "http://localhost:8080"), (McpSettings.KeyVariable, Key));
        Read(true, (McpSettings.UrlVariable, "http://central:8080"), (McpSettings.AllowHttpVariable, "true"));
    }

    [Fact]
    public void Over_http_a_key_of_the_server_needs_a_sign_in_in_front_of_it()
    {
        (string, string) url = (McpSettings.UrlVariable, "https://library.example.org");
        (string, string) key = (McpSettings.KeyVariable, Key);
        (string, string)[] oauth =
        [
            (McpSettings.AuthorityVariable, "https://id.example.org/app/"), (McpSettings.AudienceVariable, "pfc-mcp"),
            (McpSettings.PublicUrlVariable, "https://mcp.example.org/mcp"),
        ];
        Assert.Null(Read(true, url).ApiKey);
        Assert.Throws<SettingsException>(() => Read(true, url, key));
        Assert.Equal("https://id.example.org/app/", Read(true, [url, key, .. oauth]).OAuth!.Issuer);
        Assert.Throws<SettingsException>(() => Read(true, [url, .. oauth]));
        Assert.Throws<SettingsException>(() => Read(false, [url, key, .. oauth]));
        Assert.Throws<SettingsException>(() => Read(true, [url, key, oauth[0]]));
    }
}
