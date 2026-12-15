using Protostar.Cli.Harness;
using Protostar.Cli.Harness.ClaudeCode;
using Protostar.Cli.Machines;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>An MCP client the registry registered as a machine is a connected app, not one of your computers (cli#331).</summary>
public sealed class ConnectedAppsTests
{
    private static readonly Uri Registry = new("https://registry.test");
    private static readonly HarnessCatalog Catalog = new([new ClaudeCodeHarness(new ClaudeCodeSkillParser(), new ClaudeCodeSkillMapper(), new FakeClaudeCommand())]);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly RemoteMachine Laptop = new(Guid.NewGuid(), "priya-laptop", "linux", Now.AddDays(-30), Now.AddMinutes(-5));
    private static readonly RemoteMachine Client = new(Guid.NewGuid(), "Claude Code (localhost)", "mcp-client", Now.AddDays(-2), Now.AddHours(-3));

    private static MachineListResult OneOfEach() => new(SessionSyncFailure.None, null, Registry,
    [
        new MachineHoldings(Client, false, 0, null, null, 1, 1),
        new MachineHoldings(Laptop, true, 4, Now.AddMinutes(-5), null, 3, 1),
    ], SnapshotsKnown: true);

    [Fact]
    public void Only_a_machine_the_registry_records_as_an_mcp_client_is_a_connected_app()
    {
        Assert.True(Client.ConnectedApp);
        Assert.False(Laptop.ConnectedApp);
    }

    [Fact]
    public void Machines_lists_the_computers_in_the_table_and_the_client_under_connected_apps()
    {
        var lines = Render(() => MachinesPresenter.Render(OneOfEach(), json: false, Catalog)).Split('\n');

        var header = Array.FindIndex(lines, l => l.Contains("Machine", StringComparison.Ordinal) && l.Contains("Sessions", StringComparison.Ordinal));
        var apps = Array.IndexOf(lines, "Connected apps");
        Assert.True(header >= 0 && apps > header, string.Join('\n', lines));
        Assert.Contains(lines[header..apps], l => l.Contains("priya-laptop (this machine)", StringComparison.Ordinal));
        Assert.DoesNotContain(lines[..apps], l => l.Contains("Claude Code", StringComparison.Ordinal));
        Assert.Contains(lines[apps..], l => l.StartsWith("  Claude Code (localhost)  last seen 3 h ago", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("1 machine and 1 connected app on https://registry.test.", StringComparison.Ordinal));
    }

    [Fact]
    public void Machines_says_what_last_seen_and_a_connected_app_are_and_that_protostar_cli_is_this_cli()
    {
        var cli = new RemoteMachine(Guid.NewGuid(), "protostar-cli", "mcp-client", Now.AddDays(-2), Now.AddMinutes(-1));
        var result = OneOfEach() with { Machines = [.. OneOfEach().Machines, new MachineHoldings(cli, false, 0, null, null, 0, 0)] };

        var lines = Render(() => MachinesPresenter.Render(result, json: false, Catalog)).Split('\n');

        var apps = Array.IndexOf(lines, "Connected apps");
        Assert.Contains(lines[..apps], l => l == MachinesPresenter.LastSeen);
        Assert.Contains(MachinesPresenter.ConnectedApps, string.Join('\n', lines[apps..]));
        Assert.Contains(MachinesPresenter.ThisCli, string.Join('\n', lines[apps..]));
        Assert.Contains("`protostar auth login`", MachinesPresenter.ThisCli);
    }

    [Fact]
    public void Another_client_alone_is_not_called_this_cli()
    {
        var output = Render(() => MachinesPresenter.Render(OneOfEach(), json: false, Catalog));

        Assert.Contains(MachinesPresenter.ConnectedApps, output);
        Assert.DoesNotContain("protostar-cli", output);
    }

    [Fact]
    public void Without_a_client_there_is_no_connected_apps_section()
    {
        var result = OneOfEach() with { Machines = [OneOfEach().Machines[1]] };

        var output = Render(() => MachinesPresenter.Render(result, json: false, Catalog));

        Assert.DoesNotContain("Connected apps", output);
        Assert.Contains("1 machine on https://registry.test.", output);
    }

    [Fact]
    public void Machines_json_keeps_the_client_with_its_kind()
    {
        var records = OneOfEach().Machines.Select(MachinesPresenter.Record).ToList();

        Assert.Equal(["mcp-client", "computer"], records.Select(r => r!["kind"]!.GetValue<string>()));
        Assert.Equal("Claude Code (localhost)", records[0]!["name"]!.GetValue<string>());
    }

    private static string Render(Func<int> render)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No, ColorSystem = ColorSystemSupport.NoColors, Out = new AnsiConsoleOutput(output), Interactive = InteractionSupport.No,
        });
        console.Profile.Width = 120;
        using (FlowConsole.Capture(console))
            Assert.Equal(0, render());
        return output.ToString().Replace("\r", "");
    }
}
