using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Hooks;
using Protostar.Cli.Install;
using Protostar.Cli.Machines;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The <c>--json</c> objects of <c>auth login</c>, <c>logout</c>, <c>token create</c> and <c>revoke</c>, <c>install</c>, <c>uninstall</c> and <c>install-hooks</c> (cli#343).</summary>
/// <remarks>Each is read back through <see cref="SessionsJson.Serialize"/>, as it is printed: one line, absent values left out.</remarks>
public sealed class AuthInstallJsonTests
{
    private static readonly ClaudeCodeHarness Claude = new(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand());
    private static readonly HarnessCatalog Catalog = new([Claude]);

    private static readonly AccessTokenInfo Token = new()
    {
        Id = Guid.Parse("11111111-1111-4111-8111-111111111111"),
        Name = "ci",
        ReadOnly = true,
        MachineId = Guid.Parse("22222222-2222-4222-8222-222222222222"),
        CreatedAt = DateTimeOffset.Parse("2026-12-01T10:00:00Z"),
        ExpiresAt = DateTimeOffset.Parse("2027-03-01T10:00:00Z"),
    };

    private static JsonObject Printed(JsonNode node)
    {
        var line = SessionsJson.Serialize(node);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("null", line);
        return JsonNode.Parse(line)!.AsObject();
    }

    [Fact]
    public void Token_create_prints_the_token_its_value_and_the_registry()
    {
        var record = Printed(AccessTokenPresenter.CreatedRecord(new CreatedAccessToken { AccessToken = Token, Value = "protostar_pat_abc" }, "https://registry.example"));

        Assert.Equal(["id", "name", "readOnly", "machineId", "createdAt", "expiresAt", "value", "registry"], record.Select(p => p.Key));
        Assert.Equal("ci", (string?)record["name"]);
        Assert.True((bool)record["readOnly"]!);
        Assert.Equal("protostar_pat_abc", (string?)record["value"]);
        Assert.Equal("https://registry.example", (string?)record["registry"]);
    }

    [Fact]
    public void Token_revoke_prints_the_token_as_token_list_does_without_a_value()
    {
        var record = Printed(AccessTokenPresenter.Record(Token));

        Assert.Equal(["id", "name", "readOnly", "machineId", "createdAt", "expiresAt"], record.Select(p => p.Key));
        Assert.Equal(Token.Id.ToString(), (string?)record["id"]);
    }

    [Fact]
    public void Login_prints_the_registry_login_machine_and_token_but_never_its_value()
    {
        var signedIn = new SignInResult(SignInFailure.None, null, new Uri("https://registry.example/"), "octocat") { Token = Token };

        var record = Printed(SignInPresenter.LoginRecord(signedIn, "work-laptop"));

        Assert.Equal("https://registry.example", (string?)record["registry"]);
        Assert.Equal("octocat", (string?)record["login"]);
        Assert.Equal("work-laptop", (string?)record["machine"]);
        Assert.Equal(["name", "readOnly", "expiresAt"], record["accessToken"]!.AsObject().Select(p => p.Key));
        Assert.DoesNotContain("value", SessionsJson.Serialize(record));
    }

    [Theory]
    [InlineData(nameof(SignInFailure.Rejected), "invalid_token")]
    [InlineData(nameof(SignInFailure.RegistryUnreachable), "registry_unreachable")]
    [InlineData(nameof(SignInFailure.NotARegistry), "registry_unreachable")]
    [InlineData(nameof(SignInFailure.Incompatible), "registry_incompatible")]
    [InlineData(nameof(SignInFailure.SaveFailed), "credentials_unusable")]
    public void A_login_that_failed_has_the_code_setup_gives_it(string failure, string code) =>
        Assert.Equal(code, SignInPresenter.LoginCode(Enum.Parse<SignInFailure>(failure)));

    [Fact]
    public void Logout_says_what_it_did_and_leaves_out_flags_that_are_false()
    {
        var signedOut = Printed(SignInPresenter.LogoutRecord("https://registry.example", signedOut: true, accessToken: true, environmentToken: false));
        var nothing = Printed(SignInPresenter.LogoutRecord("https://registry.example", signedOut: false, accessToken: false, environmentToken: true));

        Assert.Equal("""{"registry":"https://registry.example","outcome":"signedOut","accessToken":true}""", signedOut.ToJsonString());
        Assert.Equal("""{"registry":"https://registry.example","outcome":"notSignedIn","environmentToken":true}""", nothing.ToJsonString());
    }

    [Fact]
    public void Install_hooks_prints_each_harness_with_its_change_or_its_error()
    {
        var run = new HookRunResult(HookRunFailure.None, null,
        [
            new HookApplyResult(Claude, new HookChangeSet(HookChange.Added, "/h/.claude/settings.json", "added"), null),
            new HookApplyResult(Claude, null, "settings.json is not JSON"),
        ]);

        var record = Printed(HookInstallPresenter.Record(run, dryRun: true, Catalog));

        Assert.True((bool)record["dryRun"]!);
        var harnesses = record["harnesses"]!.AsArray();
        Assert.Equal("""{"harness":"claude-code","change":"added","settings":"/h/.claude/settings.json"}""", harnesses[0]!.ToJsonString());
        Assert.Equal("""{"harness":"claude-code","error":"settings.json is not JSON"}""", harnesses[1]!.ToJsonString());
    }

    [Fact]
    public void A_hook_run_that_stopped_before_any_harness_is_an_error_with_its_code()
    {
        var record = Printed(HookInstallPresenter.Record(HookRunResult.Fail(HookRunFailure.UnknownHarness, "nope"), dryRun: false, Catalog));

        Assert.Equal("unknown_harness", (string?)record["error"]!["code"]);
        Assert.Contains("Unknown harness 'nope'", (string?)record["error"]!["message"]);
        Assert.DoesNotContain("[", (string?)record["error"]!["message"]);
    }

    [Fact]
    public void Install_prints_the_binary_path_and_hooks()
    {
        var hooks = new HookRunResult(HookRunFailure.None, null, [new HookApplyResult(Claude, new HookChangeSet(HookChange.Unchanged, "/h/s.json", "unchanged"), null)]);

        var record = Printed(InstallJson.Install(InstallJson.OutcomeInstalled, "/bin/protostar", frameworkDependent: false, onPath: false, "Add it to your PATH", hooks, Catalog));

        Assert.Equal(["outcome", "path", "version", "onPath", "pathHint", "hooks"], record.Select(p => p.Key));
        Assert.Equal("installed", (string?)record["outcome"]);
        Assert.Equal("unchanged", (string?)record["hooks"]!["harnesses"]![0]!["change"]);
        Assert.False(InstallJson.HooksFailed(hooks));
        Assert.True(InstallJson.HooksFailed(HookRunResult.Fail(HookRunFailure.MissingExecutable)));
    }

    [Fact]
    public void Uninstall_prints_what_it_removed_and_what_it_kept()
    {
        var record = Printed(InstallJson.Uninstall(InstallJson.OutcomeRemoved, "/bin", keptFolder: true, finishesOnExit: false, hooks: null, Catalog));

        Assert.Equal("""{"outcome":"removed","dir":"/bin","keptFolder":true}""", record.ToJsonString());
    }

    [Fact]
    public void A_machine_rename_says_whether_the_name_changed_and_what_it_was()
    {
        var before = new RemoteMachine(Guid.Parse("33333333-3333-4333-8333-333333333333"), "vm-dev-01", "linux", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        var renamed = new MachineRenameResult(SessionSyncFailure.None, null, new Uri("https://registry.example"), before.Id, before, "work-laptop", true, []);
        var unchanged = renamed with { Name = "vm-dev-01" };

        var record = Printed(MachinesPresenter.RenameRecord(renamed));

        Assert.Equal("""{"outcome":"renamed","id":"33333333-3333-4333-8333-333333333333","name":"work-laptop","previousName":"vm-dev-01","thisMachine":true}""", record.ToJsonString());
        Assert.Equal("unchanged", (string?)Printed(MachinesPresenter.RenameRecord(unchanged))["outcome"]);
    }
}
