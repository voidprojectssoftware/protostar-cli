using System.Net;
using Protostar.Cli.Registry;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>Tests for what a push tells the registry about where it comes from (registry ADR 0012), and how a version's provenance reads.</summary>
public sealed class ClientProvenanceTests
{
    [Fact]
    public void The_header_percent_encodes_values_and_leaves_out_the_unknown() =>
        Assert.Equal(
            "os=windows; os-version=11%2026100; cli=0.31.0",
            ClientProvenance.Build([("os", "windows"), ("os-version", "11 26100"), ("arch", null), ("cli", "0.31.0"), ("harness-version", " ")]));

    [Theory]
    [InlineData(10, 0, 26100, "11 26100")]
    [InlineData(10, 0, 22000, "11 22000")]
    [InlineData(10, 0, 19045, "10 19045")]
    [InlineData(6, 3, 9600, "6.3 9600")]
    public void Windows_names_its_release_and_build(int major, int minor, int build, string expected) =>
        Assert.Equal(expected, ClientProvenance.WindowsRelease(new Version(major, minor, build)));

    [Fact]
    public void Linux_names_its_distribution_and_version() =>
        Assert.Equal("ubuntu 24.04", ClientProvenance.LinuxRelease("NAME=\"Ubuntu\"\nVERSION_ID=\"24.04\"\nID=ubuntu\nID_LIKE=debian\n"));

    [Fact]
    public void A_rolling_distribution_has_no_version() => Assert.Equal("arch", ClientProvenance.LinuxRelease("NAME=\"Arch Linux\"\nID=arch\n"));

    [Fact]
    public void An_os_release_without_an_id_is_unknown() => Assert.Null(ClientProvenance.LinuxRelease("NAME=Something\n"));

    [Fact]
    public void Claude_Codes_version_comes_from_the_executable_it_names_in_a_hook() =>
        Assert.Equal("2.1.346", ClientProvenance.ClaudeCodeVersion(
            name => name == "CLAUDE_CODE_EXECPATH" ? "/home/alice/.local/share/claude/versions/2.1.346" : null, home: null));

    [Fact]
    public void An_executable_path_that_is_not_a_version_says_nothing() =>
        Assert.Null(ClientProvenance.ClaudeCodeVersion(name => name == "CLAUDE_CODE_EXECPATH" ? "/usr/bin/node" : null, home: null));

    [Fact]
    public void Claude_Codes_version_comes_from_the_native_launcher_link()
    {
        var home = Directory.CreateTempSubdirectory("pst164-home-").FullName;
        try
        {
            var target = Path.Combine(home, ".local", "share", "claude", "versions", "2.1.300");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "");
            Directory.CreateDirectory(Path.Combine(home, ".local", "bin"));
            File.CreateSymbolicLink(Path.Combine(home, ".local", "bin", "claude"), target);

            Assert.Equal("2.1.300", ClientProvenance.ClaudeCodeVersion(_ => null, home));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Theory]
    [InlineData("/home/alice/.claude/skills/deploy", "~/.claude/skills/deploy")]
    [InlineData("/home/alice", "~")]
    [InlineData("/home/alice/.claude/projects/-home-alice-src-demo/memory", "~/.claude/projects/~-src-demo/memory")]
    [InlineData("/srv/shared/.claude/skills/deploy", "/srv/shared/.claude/skills/deploy")]
    [InlineData("/home/alicex/skills", "~/skills")]
    [InlineData("/mnt/c/Users/alice/src/demo", "~/src/demo")]
    [InlineData("/mnt/d/users/Bob", "~")]
    [InlineData(@"D:\Users\alice\src\demo", @"~\src\demo")]
    [InlineData("/home/alice/.claude/projects/-mnt-c-Users-alice-src-demo/memory", "~/.claude/projects/~-src-demo/memory")]
    [InlineData("/mnt/c/Users/bob/.claude/projects/-mnt-c-Users-bob-src-demo/memory", "~/.claude/projects/~-src-demo/memory")]
    [InlineData("/home/alice/.claude/projects/C--Users-alice-src/memory", "~/.claude/projects/~-src/memory")]
    [InlineData("/home/alice/.claude/projects/-mnt-c-Users-alicex-src/memory", "~/.claude/projects/-mnt-c-Users-alicex-src/memory")]
    [InlineData("/mnt/c/Windows/System32", "/mnt/c/Windows/System32")]
    [InlineData("/mnt/data/Users/alice", "/mnt/data/Users/alice")]
    public void A_source_names_the_home_folder_as_a_tilde(string path, string expected) =>
        Assert.Equal(expected, PushSource.HomeRelative(path, "/home/alice"));

    [Fact]
    public void A_source_names_another_drive_s_home_folder_as_a_tilde_on_windows() =>
        Assert.Equal(@"~\src\demo", PushSource.HomeRelative(@"D:\Users\alice\src\demo", @"C:\Users\alice"));

    [Fact]
    public async Task A_push_carries_its_source_and_a_read_carries_nothing()
    {
        var seen = new List<(HttpMethod Method, string? Header)>();
        using var client = new HttpClient(new ProvenanceHandler(new Recording(seen)));

        using (PushSource.Begin("/nowhere/skills/deploy"))
            await client.PostAsync("https://registry.test/v1/skills", new StringContent(""));
        await client.PutAsync("https://registry.test/v1/memory/x/files", new StringContent(""));
        await client.GetAsync("https://registry.test/v1/skills");

        Assert.Contains("source=%2Fnowhere%2Fskills%2Fdeploy", seen[0].Header);
        Assert.Contains($"cli={Uri.EscapeDataString(CliInfo.Version)}", seen[0].Header);
        Assert.DoesNotContain("source=", seen[1].Header);
        Assert.Null(seen[2].Header);
    }

    [Theory]
    [InlineData("linux", "ubuntu 24.04", "alice-laptop (ubuntu 24.04)")]
    [InlineData("windows", "11 26100", "alice-laptop (windows 11 26100)")]
    [InlineData("macos", null, "alice-laptop (macos)")]
    [InlineData(null, null, "alice-laptop")]
    public void A_version_reads_as_its_machine_and_system(string? os, string? release, string expected) =>
        Assert.Equal(expected, RegistryProvenance.Compact(new RegistryProvenance(Guid.NewGuid(), "alice-laptop", os, release, null, null, null, null, null)));

    [Fact]
    public void A_version_from_a_machine_with_no_name_says_so_with_the_start_of_its_id()
    {
        var id = Guid.Parse("6f1c2a8e-0b7d-4c1e-9f3a-2d4b5c6e7f80");
        Assert.Equal("unregistered machine 6f1c2a8e", RegistryProvenance.Compact(new RegistryProvenance(id, null, null, null, null, null, null, null, null)));
        Assert.Null(RegistryProvenance.Compact(null));
    }

    [Fact]
    public void The_machines_name_now_wins_over_its_name_when_it_pushed()
    {
        var provenance = new RegistryProvenance(Guid.NewGuid(), "old-name", "linux", "ubuntu 24.04", null, null, null, null, null);
        Assert.Equal("new-name (ubuntu 24.04)", RegistryProvenance.Compact(provenance, "new-name"));
    }

    private sealed class Recording(List<(HttpMethod, string?)> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Add((request.Method, request.Headers.TryGetValues(ClientProvenance.Header, out var values) ? values.Single() : null));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
