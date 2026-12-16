using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Configurations;
using Protostar.Cli.Harness;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="SecretMatcher"/> and <see cref="RegistrySecretPatterns"/>: the registry's patterns where it serves them, never fewer than the built-in ones (protostar-cli#224).</summary>
public sealed class SecretMatcherTests
{
    private static readonly Uri Registry = new("https://registry.test/");

    private static ServedSecretPattern Pattern(string type, string regex, string? group = null, params string[] options) =>
        new() { Type = type, Regex = regex, SecretGroup = group, Options = options.Length > 0 ? options : ["CultureInvariant", "ExplicitCapture"] };

    private static SecretMatcher Served(params ServedSecretPattern[] patterns) =>
        SecretMatcher.FromServed(new ServedSecretPatterns { Version = "v1", MatchTimeoutMilliseconds = 5000, Patterns = patterns });

    [Theory]
    [InlineData("nothing secret here")]
    [InlineData("password=hunter2-long")]
    [InlineData("")]
    public void The_built_in_matcher_finds_exactly_what_the_built_in_patterns_find(string text)
    {
        Assert.Equal(SecretPatterns.Find(text), SecretMatcher.BuiltIn.Find(text));
        Assert.Equal(SecretPatterns.Find(ConfigurationDocumentTests.GitHubToken), SecretMatcher.BuiltIn.Find(ConfigurationDocumentTests.GitHubToken));
        Assert.Null(SecretMatcher.BuiltIn.Version);
    }

    [Fact]
    public void A_served_pattern_the_built_in_set_lacks_is_found_by_its_type()
    {
        var matcher = Served(Pattern("acme-key", "acme_[0-9]{6,}"));

        Assert.Equal(["acme-key"], matcher.Find("key is acme_1234567"));
        Assert.Empty(SecretPatterns.Find("key is acme_1234567"));
        Assert.Equal("v1", matcher.Version);
    }

    [Fact]
    public void What_the_built_in_patterns_hold_back_is_held_back_whatever_the_registry_serves()
    {
        Assert.Equal(["github-token"], Served().Find(ConfigurationDocumentTests.GitHubToken));
        Assert.Equal(["github-token"], Served(Pattern("acme-key", "acme_[0-9]{6,}")).Find(ConfigurationDocumentTests.GitHubToken));
    }

    [Fact]
    public void The_registrys_type_is_named_when_its_patterns_find_the_value()
    {
        var matcher = Served(Pattern("vendor-token", "gh[pousr]_[A-Za-z0-9]{36,}"));

        Assert.Equal(["vendor-token"], matcher.Find(ConfigurationDocumentTests.GitHubToken));
    }

    [Fact]
    public void A_served_secret_group_replaces_only_the_group_before_the_next_pattern_runs()
    {
        // The second pattern would match the name too if the first replaced the whole match.
        var matcher = Served(Pattern("one", "name=(?<s>[0-9]{4,})", "s"), Pattern("two", "name="));

        Assert.Equal(["one", "two"], matcher.Find("name=12345"));
    }

    [Theory]
    [InlineData("(unclosed", null, "CultureInvariant")]
    [InlineData("acme_[0-9]+", "missing", "CultureInvariant")]
    [InlineData("acme_[0-9]+", null, "Compiled")]
    [InlineData("acme_[0-9]+", null, "NoSuchOption")]
    public void A_served_pattern_that_cannot_be_used_is_left_out_and_the_rest_still_run(string regex, string? group, string option)
    {
        var matcher = Served(Pattern("broken", regex, group, option), Pattern("acme-key", "acme_[0-9]{6,}"));

        Assert.Equal(1, matcher.ServedCount);
        Assert.Equal(["acme-key"], matcher.Find("acme_1234567"));
    }

    [Fact]
    public async Task A_registry_without_the_capability_gets_the_built_in_patterns_and_is_not_asked()
    {
        var api = new Api();
        var source = new RegistrySecretPatterns(new Capabilities(RegistryCapability.ConfigSnapshots), api);

        Assert.Same(SecretMatcher.BuiltIn, await source.ForAsync(Registry, "token", CancellationToken.None));
        Assert.Equal(0, api.Calls);
    }

    [Fact]
    public async Task A_registry_with_the_capability_is_asked_once_per_process()
    {
        var api = new Api { Answer = ApiResult<ServedSecretPatterns>.Success(new ServedSecretPatterns { Version = "v7", Patterns = [Pattern("acme-key", "acme_[0-9]{6,}")] }) };
        var source = new RegistrySecretPatterns(new Capabilities(RegistryCapability.ConfigSnapshots, RegistryCapability.SecretPatterns), api);

        var first = await source.ForAsync(Registry, "token", CancellationToken.None);
        var second = await source.ForAsync(Registry, "token", CancellationToken.None);

        Assert.Equal("v7", first.Version);
        Assert.Same(first, second);
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public async Task A_failed_read_falls_back_to_the_built_in_patterns_and_is_asked_again_next_time()
    {
        var api = new Api { Answer = ApiResult<ServedSecretPatterns>.Fail("down") };
        var source = new RegistrySecretPatterns(new Capabilities(RegistryCapability.SecretPatterns), api);

        Assert.Same(SecretMatcher.BuiltIn, await source.ForAsync(Registry, "token", CancellationToken.None));
        Assert.Same(SecretMatcher.BuiltIn, await source.ForAsync(Registry, "token", CancellationToken.None));
        Assert.Equal(2, api.Calls);
    }

    [Fact]
    public void A_document_built_with_served_patterns_holds_back_what_they_flag_and_what_the_built_in_ones_flag()
    {
        var document = ConfigurationDocument.Build(
            "claude-code",
            new HarnessConfiguration("/home/me", [
                new HarnessConfigurationEntry("settings/acme", "setting", JsonValue.Create("acme_1234567")),
                new HarnessConfigurationEntry("settings/gh", "setting", JsonValue.Create(ConfigurationDocumentTests.GitHubToken)),
            ], []),
            ignoreCase: false,
            secrets: Served(Pattern("acme-key", "acme_[0-9]{6,}")));

        Assert.DoesNotContain("acme_1234567", document.Json);
        Assert.DoesNotContain(ConfigurationDocumentTests.GitHubToken, document.Json);
        Assert.Equal(["acme-key", "github-token"], document.HeldBack.OrderBy(h => h.Key).Select(h => h.Reason));
    }

    private sealed class Capabilities(params string[] listed) : IRegistryCapabilities
    {
        public Task<RegistryCheck> RequireAsync(Uri registry, CancellationToken cancellationToken, params string[] capabilities) =>
            Task.FromResult(new RegistryCheck(RegistryCheckFailure.None, null, null, new RegistryMeta { ApiMajors = [1], Capabilities = listed }));

        public Task<RegistryCheck> RequireListedAsync(Uri registry, CancellationToken cancellationToken, params string[] capabilities) =>
            RequireAsync(registry, cancellationToken, capabilities);
    }

    private sealed class Api : ISecretPatternApi
    {
        public ApiResult<ServedSecretPatterns> Answer { get; init; } = ApiResult<ServedSecretPatterns>.Fail("not set");

        public int Calls { get; private set; }

        public Task<ApiResult<ServedSecretPatterns>> GetSecretPatternsAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Answer);
        }
    }
}
