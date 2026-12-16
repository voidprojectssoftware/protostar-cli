using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="MinimumRegistry"/> and <see cref="CurrentRegistryCapabilities"/>: which registries this CLI refuses (cli#372).</summary>
public sealed class MinimumRegistryTests
{
    private static readonly Uri Registry = new("https://registry.test/");

    private static RegistryMeta Meta(string? version, IEnumerable<string>? capabilities = null) =>
        new() { Version = version, ApiMajors = [1], Capabilities = capabilities is null ? [.. MinimumRegistry.Capabilities] : [.. capabilities] };

    private static IEnumerable<string> AllBut(string capability) => MinimumRegistry.Capabilities.Where(c => c != capability);

    [Theory]
    [InlineData("0.14.0")]
    [InlineData("0.14.3")]
    [InlineData("0.16.0")]
    [InlineData("1.0.0")]
    [InlineData("0.14.0+1a2b3c")]
    public void A_release_from_0_14_0_on_that_lists_every_capability_is_used(string version) =>
        Assert.Null(MinimumRegistry.Refusal(Meta(version), Registry));

    [Theory]
    [InlineData("0.13.2")]
    [InlineData("0.9.0")]
    [InlineData("0.13.9+abc")]
    public void A_release_older_than_0_14_0_is_refused_whatever_it_lists(string version)
    {
        var refusal = MinimumRegistry.Refusal(Meta(version), Registry);

        Assert.NotNull(refusal);
        Assert.Contains($"needs registry 0.14.0 or newer, but https://registry.test is {version}.", refusal);
        Assert.Contains("./registry.sh update", refusal);
        Assert.Contains(MinimumRegistry.UpdateGuide, refusal);
        Assert.Contains(CliInfo.Version, refusal);
    }

    [Theory]
    [InlineData("0.1.0-alpha.0")]
    [InlineData("0.13.1-alpha.0.7")]
    [InlineData("0.14.1-alpha.0.3")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("dev")]
    public void A_dev_build_that_lists_every_0_14_0_capability_is_used_whatever_version_it_reports(string? version) =>
        Assert.Null(MinimumRegistry.Refusal(Meta(version), Registry));

    [Theory]
    [InlineData("0.14.1-alpha.0.3")]
    [InlineData("0.15.0")]
    [InlineData(null)]
    public void A_registry_without_a_capability_every_0_14_0_registry_lists_is_refused_by_that_name(string? version)
    {
        var refusal = MinimumRegistry.Refusal(Meta(version, AllBut("sync-state")), Registry);

        Assert.NotNull(refusal);
        Assert.Contains("it does not list `sync-state`", refusal);
    }

    [Fact]
    public void A_registry_that_lists_no_capabilities_is_refused()
    {
        var refusal = MinimumRegistry.Refusal(new RegistryMeta { Version = "0.9.0-alpha.0.1", ApiMajors = [1] }, Registry);

        Assert.NotNull(refusal);
        Assert.Contains("it lists no capabilities", refusal);
    }

    [Fact]
    public void Capabilities_added_after_0_14_0_are_not_required()
    {
        Assert.DoesNotContain(RegistryCapability.MemoryWrittenAt, MinimumRegistry.Capabilities);
        Assert.DoesNotContain("otlp-relay", MinimumRegistry.Capabilities);
    }

    [Theory]
    [InlineData("0.14.0", 0, 14, 0, false)]
    [InlineData("0.14.1-alpha.0.3", 0, 14, 1, true)]
    [InlineData("0.14.0+sha", 0, 14, 0, false)]
    [InlineData(" 1.2.3 ", 1, 2, 3, false)]
    public void Parse_reads_the_release_and_whether_it_is_a_dev_build(string version, int major, int minor, int patch, bool devBuild) =>
        Assert.Equal((new Version(major, minor, patch), devBuild), MinimumRegistry.Parse(version));

    [Theory]
    [InlineData("1.2")]
    [InlineData("abc")]
    [InlineData("1.2.3.4")]
    public void Parse_treats_a_version_it_cannot_read_as_a_dev_build(string version) =>
        Assert.Equal((null, true), MinimumRegistry.Parse(version));

    [Fact]
    public async Task The_gate_throws_for_an_outdated_registry_from_the_meta_the_check_already_read()
    {
        var api = new MetaOnlyRegistry { Meta = Meta("0.13.0") };
        var gate = new CurrentRegistryCapabilities(new RegistryCapabilities(api));

        var refused = await Assert.ThrowsAsync<RegistryOutdatedException>(() => gate.RequireAsync(Registry, CancellationToken.None));
        await Assert.ThrowsAsync<RegistryOutdatedException>(() => gate.RequireAsync(Registry, CancellationToken.None));

        Assert.Equal(Registry, refused.Registry);
        Assert.Equal(1, api.MetaCalls);
    }

    [Fact]
    public async Task The_gate_passes_a_current_registry_and_an_unreachable_one_through()
    {
        var current = new CurrentRegistryCapabilities(new RegistryCapabilities(new MetaOnlyRegistry { Meta = Meta("0.14.0") }));
        var unreachable = new CurrentRegistryCapabilities(new RegistryCapabilities(new MetaOnlyRegistry { Meta = null }));

        Assert.True((await current.RequireAsync(Registry, CancellationToken.None)).Ok);
        Assert.Equal(RegistryCheckFailure.Unreachable, (await unreachable.RequireAsync(Registry, CancellationToken.None)).Failure);
    }

    // cli#394: another API major is refused the same way, with its own message and code, whatever version the registry reports.
    [Theory]
    [InlineData("0.9.0", new[] { 2 }, "the registry supports v2. Run `protostar update`")]
    [InlineData("0.20.0", new[] { 0 }, "the registry supports v0. Update the registry.")]
    [InlineData("0.14.0", new int[0], "did not report a supported API version")]
    public async Task The_gate_throws_for_a_registry_on_another_api_major(string version, int[] majors, string says)
    {
        var gate = new CurrentRegistryCapabilities(new RegistryCapabilities(new MetaOnlyRegistry { Meta = Meta(version) with { ApiMajors = majors } }));

        var refused = await Assert.ThrowsAsync<RegistryIncompatibleException>(() => gate.RequireAsync(Registry, CancellationToken.None));

        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
        Assert.Equal("registry_incompatible", refused.Code);
        Assert.Equal(Registry, refused.Registry);
    }

    [Fact]
    public void A_refusal_that_reaches_the_top_exits_1_with_the_message()
    {
        var exit = UsageErrors.Handle(new RegistryOutdatedException("needs registry 0.14.0 or newer", Registry), ["sessions", "list"]);

        Assert.Equal(1, exit);
    }
}
