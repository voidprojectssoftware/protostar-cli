using System.Text.Json;
using System.Text.Json.Nodes;
using Protostar.Cli.Auth;
using Protostar.Cli.Harness;
using Protostar.Cli.Mcp;
using Protostar.Cli.Sessions;
using Protostar.Cli.Sync;
using Spectre.Console;

namespace Protostar.Cli.Setup;

/// <summary>What <c>setup --json</c> prints: one object with one record per step, in the shape <c>sync --json</c> uses (cli#307).</summary>
/// <remarks>
/// The skills, agents, memory and cluster configuration steps are <see cref="SyncJson.Step"/>'s records. Every step also has
/// <c>message</c>, what the step says without <c>--json</c>, in plain words, and the steps only setup runs add a few fields
/// of their own. With <c>--json</c> nothing is asked: what needs a yes is left, unless <c>--yes</c> gives it.
/// </remarks>
internal static class SetupJson
{
    /// <summary>Prints <paramref name="result"/> and returns the exit code, the one without <c>--json</c>.</summary>
    public static int Render(SetupResult result, IHarnessCatalog catalog, FormattableString pushCommand)
    {
        if (result.InvalidRegistry is { } invalid)
            return SessionsJson.Error(SessionsJson.InvalidRegistry, invalid);

        var json = Object(result, catalog, pushCommand);
        // A failure carries .error.code too, as the help tells scripts to read it (cli#346); the steps still say what each did.
        if (Error(result, catalog, pushCommand) is var (code, message))
            json["error"] = new JsonObject { ["code"] = code, ["message"] = message };
        SessionsJson.WriteObject(json);
        return result.Succeeded ? 0 : 1;
    }

    /// <summary>The code and message of a setup that did not succeed: the sign-in's own when it failed, as every other command names it, otherwise which steps failed; <c>null</c> on success.</summary>
    internal static (string Code, string Message)? Error(SetupResult result, IHarnessCatalog catalog, FormattableString pushCommand)
    {
        if (result.Succeeded)
            return null;
        if (result.Steps.FirstOrDefault(s => s is { Step: SetupStep.SignIn, Outcome: SetupOutcome.Failed }) is { } signIn)
            return (SignInCode(signIn), Markup.Remove(string.Join(" ", SetupPresenter.Body(signIn, catalog, pushCommand, summaryFollows: false))));
        if (result.NeedsYes)
            return (SessionsJson.NeedsYes, "Nothing after the sign-in was written: with --json nothing is asked, and --yes was not given. Add --yes to go ahead.");
        var failed = result.Steps.Where(s => s.Outcome == SetupOutcome.Failed).Select(s => SetupPresenter.Part(s.Step)).ToList();
        return failed.Count > 0
            ? (SessionsJson.Incomplete, $"Setup ran, but {string.Join(", ", failed)} failed; see the steps.")
            : (SessionsJson.UnknownHarness, "No supported harness was found on this machine, so this machine is not set up.");
    }

    // The error code a failed sign-in has in every other command: a registry that did not answer or speaks another API, an
    // access token it refused (a sign-in only fails as rejected when one was given, since a script has no browser), a sign-in
    // that expired or could not be read, an access token in PROTOSTAR_TOKEN that the one given would not replace, or none.
    private static string SignInCode(SetupStepResult signIn) => signIn switch
    {
        { TokenOverridden: true } => SessionsJson.AccessTokenInUse,
        { SignIn.Failure: SignInFailure.RegistryUnreachable or SignInFailure.NotARegistry } => SessionsJson.RegistryUnreachable,
        { SignIn.Failure: SignInFailure.Incompatible } => SessionsJson.RegistryIncompatible,
        { SignIn.Failure: SignInFailure.Rejected } => SessionsJson.InvalidToken,
        { SessionCheck.Verification: SessionVerification.Unreachable } => SessionsJson.RegistryUnreachable,
        { SessionCheck: { Verification: SessionVerification.Rejected, IsAccessToken: true } } => SessionsJson.InvalidToken,
        { SessionCheck.Verification: SessionVerification.Rejected or SessionVerification.Unreadable } => SessionsJson.SessionExpired,
        _ => SessionsJson.NotSignedIn,
    };

    /// <summary>The object for a setup that ran its steps.</summary>
    internal static JsonObject Object(SetupResult result, IHarnessCatalog catalog, FormattableString pushCommand) => new()
    {
        ["ok"] = result.Succeeded,
        ["registry"] = result.Registry!.GetLeftPart(UriPartial.Authority),
        ["steps"] = new JsonArray([.. result.Steps.Select(s => (JsonNode)Step(s, catalog, pushCommand))]),
        ["decisions"] = new JsonArray([.. result.Steps.SelectMany(SyncJson.Decisions)]),
        ["kept"] = new JsonArray([.. result.Steps.SelectMany(SyncJson.Kept)]),
        ["new"] = SyncJson.New([.. result.Steps.SelectMany(s => s.New)]),
        ["plan"] = result.Plan is { } plan ? Plan(plan) : null,
    };

    // What setup was about to write before it wrote anything (cli#336), as its plan shows it without --json.
    private static JsonObject Plan(SetupPlan plan) => new()
    {
        ["writes"] = new JsonArray([.. plan.Writes.Select(w => (JsonNode)new JsonObject
        {
            ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(w.Kind.ToString()),
            ["directory"] = w.Directory,
            ["project"] = w.Project,
            ["new"] = w.New,
            ["updated"] = w.Updated,
        })]),
        ["hooks"] = new JsonArray([.. plan.Hooks.Select(h => (JsonNode)JsonValue.Create(h))]),
        ["settingsFrom"] = plan.Settings is { } settings ? new JsonObject
        {
            ["machine"] = settings.Machine,
            ["version"] = settings.Planned?.Value?.Version,
            ["changes"] = settings.Planned?.Value?.Chosen(force: false, flagged: true).Count,
            ["problem"] = settings.Planned is { Ok: false } failed ? failed.Refusal?.Title ?? failed.Detail : null,
        } : null,
    };

    private static JsonObject Step(SetupStepResult step, IHarnessCatalog catalog, FormattableString pushCommand)
    {
        var json = step.Step is SetupStep.Skills or SetupStep.Agents or SetupStep.Memory or SetupStep.ClusterConfiguration
            ? SyncJson.Step(step, catalog)
            : Base(step);
        switch (step.Step)
        {
            case SetupStep.SignIn:
                json["login"] = step.SignIn?.Login ?? step.SessionCheck?.Login;
                if ((step.SignIn?.Token ?? step.SessionCheck?.Token) is { } token)
                    json["accessToken"] = new JsonObject { ["name"] = token.Name, ["readOnly"] = token.ReadOnly };
                if (step.Administrator)
                    json["administrator"] = true;
                break;
            case SetupStep.Hooks:
                json["harnesses"] = new JsonArray([.. (step.Hooks?.Results ?? []).Select(r => (JsonNode)new JsonObject
                {
                    ["harness"] = r.Harness.Id,
                    ["change"] = r.Change is { } change ? SyncJson.Node(change.Change) : null,
                    ["settings"] = r.Change?.SettingsPath,
                    ["error"] = r.Error,
                })]);
                break;
            case SetupStep.Cluster:
                json["cluster"] = step.Cluster?.Name;
                break;
            case SetupStep.Checkouts:
                json["found"] = SyncJson.Found(step.Checkouts);
                break;
            case SetupStep.Configuration:
                if (step.ConfigPush?.Value is { } pushed)
                    json["backedUp"] = new JsonObject { ["version"] = pushed.Version, ["created"] = pushed.Created, ["unchanged"] = pushed.Unchanged };
                if (step.Offer is { Asked: true } settingsFrom)
                    json["settingsFrom"] = new JsonObject { ["machine"] = settingsFrom.Machine, ["applied"] = settingsFrom.Applied };
                if (step.OtherSetups?.Value is { } listing)
                {
                    json["otherMachines"] = new JsonArray([.. listing.Snapshots.Select(m => (JsonNode)JsonValue.Create(m.MachineName))]);
                    json["configurations"] = new JsonArray([.. listing.Configurations.Configurations.Select(c => (JsonNode)JsonValue.Create(c.Name))]);
                }
                break;
            case SetupStep.Mcp when step.McpRegistration is { Outcome: McpRegistrationOutcome.NoClaudeCommand or McpRegistrationOutcome.Failed } mcp:
                json["command"] = mcp.Command;
                break;
            case SetupStep.Sessions when step.Backlog is { } backlog:
                json["pending"] = new JsonObject { ["sessions"] = backlog.Sessions, ["transcripts"] = backlog.Transcripts, ["bytes"] = backlog.Bytes };
                break;
        }

        json["message"] = Markup.Remove(string.Join("\n", SetupPresenter.Body(step, catalog, pushCommand, summaryFollows: false)));
        return json;
    }

    private static JsonObject Base(SetupStepResult step)
    {
        var json = new JsonObject
        {
            ["step"] = SyncJson.Name(step.Step),
            ["outcome"] = SyncJson.Node(step.Outcome),
        };
        if (step.Skip != SetupSkip.None)
            json["skip"] = SyncJson.Node(step.Skip);
        return json;
    }
}
