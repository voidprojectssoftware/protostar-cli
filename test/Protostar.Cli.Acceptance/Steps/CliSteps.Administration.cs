using System.Text.Json.Nodes;
using Protostar.Cli.Acceptance.Support;
using Protostar.Cli.Infrastructure;
using Reqnroll;
using Xunit;

namespace Protostar.Cli.Acceptance.Steps;

// Administering a registry from `protostar registry` (cli#402, registry ADR 0021): a registry that lists `administration`, and a
// stored sign-in with or without an administrator's sign-in kept beside it, each token's value a word a scenario can look for.
public sealed partial class CliSteps
{
    private const string EverydayToken = "everyday-access";
    private const string AdministratorToken = "administrator-access";

    [Given("I am signed in to a registry that can be administered from protostar")]
    public void GivenAnAdministrableRegistry() => StartAdministrable(administratorSignIn: false);

    [Given("I am signed in to a registry that can be administered from protostar, with an administrator's sign-in kept")]
    public void GivenAnAdministrableRegistryWithAdministratorSignIn() => StartAdministrable(administratorSignIn: true);

    // A registry from before registry#315: the administration API, but no closing accounts.
    [Given("I am signed in to a registry that can be administered from protostar but cannot close accounts, with an administrator's sign-in kept")]
    public void GivenARegistryThatCannotCloseAccounts() => StartAdministrable(administratorSignIn: true, closing: false);

    // Every request whose line starts with the given text carried this bearer token, and there was at least one.
    [Then("every {string} request carried the {word} sign-in")]
    public void ThenEveryRequestCarried(string request, string which)
    {
        var expected = "Bearer " + (which == "administrator's" ? AdministratorToken : EverydayToken);
        var carried = _registry.Requests.Select((line, i) => (line, _registry.Authorizations[i]))
            .Where(r => r.line.StartsWith(request, StringComparison.Ordinal))
            .Select(r => r.Item2)
            .ToList();
        Assert.NotEmpty(carried);
        Assert.All(carried, authorization => Assert.Equal(expected, authorization));
    }

    // The registry received neither sign-in's token where it should not have: the administrator's anywhere but an administration route.
    [Then("the administrator's sign-in was sent only to the administration API")]
    public void ThenTheAdministratorsSignInWentOnlyToAdministration()
    {
        var requests = _registry.Requests;
        for (var i = 0; i < requests.Count; i++)
        {
            if (_registry.Authorizations[i] == "Bearer " + AdministratorToken)
                Assert.Matches(@"^\S+ /v1/(accounts|invites)", requests[i]);
        }
    }

    private void StartAdministrable(bool administratorSignIn, bool closing = true)
    {
        _registry.Start(closing
            ? """{"service":"protostar-registry","apiMajors":[1],"capabilities":["administration","account-closing","userinfo-administrator"]}"""
            : """{"service":"protostar-registry","apiMajors":[1],"capabilities":["administration","userinfo-administrator"]}""");
        using var held = Credentials.EnterScope();
        var path = Path.Combine(CliRunner.ConfigDirOverride.Value ?? CliRunner.ConfigDir, "credentials.json");
        var file = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : new JsonObject();
        var registries = file["Registries"] as JsonObject ?? (JsonObject)(file["Registries"] = new JsonObject());
        var session = new JsonObject
        {
            ["Registry"] = _registry.Url,
            ["AccessToken"] = EverydayToken,
            ["RefreshToken"] = "everyday-refresh",
            ["ExpiresAtUtc"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
            ["Login"] = "ada",
        };
        if (administratorSignIn)
        {
            session["Administrator"] = new JsonObject
            {
                ["AccessToken"] = AdministratorToken,
                ["RefreshToken"] = "administrator-refresh",
                ["ExpiresAtUtc"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
            };
        }

        registries[_registry.Url] = session;
        File.WriteAllText(path + ".new", file.ToJsonString());
        FileRetry.Replace(path + ".new", path);
    }
}
