using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Contract tests for <see cref="IRegistryCapabilities"/>: what a command may assume about a registry before using it.</summary>
public sealed class RegistryCapabilitiesTests
{
    private static readonly Uri Registry = new("https://registry.test");

    private readonly MetaOnlyRegistry _api = new();

    private RegistryCapabilities Sut() => new(_api);

    [Fact]
    public async Task A_listed_capability_passes()
    {
        _api.Meta = new RegistryMeta { ApiMajors = [1], Capabilities = ["sessions", "memory"] };

        var check = await Sut().RequireAsync(Registry, CancellationToken.None);

        Assert.True(check.Ok);
        Assert.Equal(CapabilitySupport.Listed, check.Supports(RegistryCapability.Sessions));
    }

    [Fact]
    public async Task A_registry_with_no_list_has_every_capability_unknown()
    {
        _api.Meta = new RegistryMeta { ApiMajors = [1] };

        var check = await Sut().RequireAsync(Registry, CancellationToken.None);

        Assert.True(check.Ok);
        Assert.Equal(CapabilitySupport.Unknown, check.Supports(RegistryCapability.TranscriptPrefixLookup));
    }

    [Fact]
    public async Task Another_api_major_is_incompatible_whatever_it_lists()
    {
        _api.Meta = new RegistryMeta { ApiMajors = [2], Capabilities = ["memory"] };

        var check = await Sut().RequireAsync(Registry, CancellationToken.None);

        Assert.Equal(RegistryCheckFailure.Incompatible, check.Failure);
        Assert.Contains("API v1", check.Detail);
    }

    [Fact]
    public async Task An_unreachable_registry_is_unreachable_and_asked_again_next_time()
    {
        _api.Meta = null;
        var sut = Sut();

        Assert.Equal(RegistryCheckFailure.Unreachable, (await sut.RequireAsync(Registry, CancellationToken.None)).Failure);
        _api.Meta = MetaOnlyRegistry.Current;
        Assert.True((await sut.RequireAsync(Registry, CancellationToken.None)).Ok);
        Assert.Equal(2, _api.MetaCalls);
    }

    [Fact]
    public async Task Meta_is_read_once_per_registry_however_many_checks_run()
    {
        var sut = Sut();

        await sut.RequireAsync(Registry, CancellationToken.None);
        await sut.RequireAsync(Registry, CancellationToken.None);
        await sut.RequireAsync(new Uri("https://other.test"), CancellationToken.None);

        Assert.Equal(2, _api.MetaCalls);
    }

    [Fact]
    public void Names_are_compared_exactly()
    {
        var meta = new RegistryMeta { ApiMajors = [1], Capabilities = ["Memory", "future-thing"] };

        Assert.Equal(CapabilitySupport.Missing, ApiCompatibility.Supports(meta, RegistryCapability.Memory));
    }
}
