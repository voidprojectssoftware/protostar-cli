using System.Text.Json;
using Protostar.Cli.EndToEnd.Support;
using Reqnroll;
using Reqnroll.UnitTestProvider;
using Xunit;

namespace Protostar.Cli.EndToEnd.Steps;

/// <summary>Step definitions for <c>Administration.feature</c>: two machines, the first account's and a second's, against the one registry.</summary>
[Binding]
public sealed class AdministrationSteps : IDisposable
{
    private readonly Machine _first;
    private readonly Machine _second = new();
    private readonly IUnitTestRuntimeProvider _runtime;
    private readonly IReqnrollOutputHelper _output;
    private Machine _current;
    private CliRun? _signIn;
    private CliRun? _last;

    public AdministrationSteps(Machine machine, IUnitTestRuntimeProvider runtime, IReqnrollOutputHelper output)
    {
        _output = output;
        _first = machine;
        _current = machine;
        _runtime = runtime;
    }

    // Each run's output in the test's log, so a reader sees what a person would; the links are this throwaway registry's.
    private CliRun Shown(CliRun run)
    {
        _output.WriteLine(run.ToString());
        return run;
    }

    private CliRun SignIn => _signIn ?? throw new InvalidOperationException("No sign-in has run yet.");

    private CliRun Last => _last ?? throw new InvalidOperationException("No command has run yet.");

    [Given("the registry has the administration API")]
    public async Task GivenTheRegistryHasTheAdministrationApi()
    {
        if (!(await EndToEndStack.CapabilitiesAsync()).Contains("administration"))
            _runtime.TestIgnore($"The registry image {EndToEndStack.RegistryImage} has no administration API (registry#323); set PROTOSTAR_E2E_REGISTRY_IMAGE to one that has.");
    }

    [When("I sign in with the dev sign-in")]
    public async Task WhenISignIn() => _signIn = Shown(await _first.SignInAsync(user: null, administrator: false));

    [When("I sign in as the administrator with the dev sign-in")]
    public async Task WhenISignInAsTheAdministrator() => _signIn = Shown(await _first.SignInAsync(user: null, administrator: true));

    [When("another machine signs in as the dev user {string}")]
    public async Task WhenAnotherMachineSignsIn(string user)
    {
        _current = _second;
        _secondUser = user;
        _signIn = Shown(await _second.SignInAsync(user, administrator: false));
    }

    private string? _secondUser;

    [When("that machine signs in as the administrator")]
    public async Task WhenThatMachineSignsInAsTheAdministrator() => _signIn = Shown(await _second.SignInAsync(_secondUser, administrator: true));

    [When("I run protostar with {string}")]
    [When("that machine runs protostar with {string}")]
    public async Task WhenIRun(string command) => _last = Shown(await _current.RunAsync(command.Split(' ')));

    [Then("the sign-in says {string}")]
    public void ThenTheSignInSays(string text) => Assert.True(SignIn.Output.Contains(text, StringComparison.Ordinal), $"The sign-in did not say '{text}': {SignIn}");

    [Then("the sign-in does not say {string}")]
    public void ThenTheSignInDoesNotSay(string text) => Assert.False(SignIn.Output.Contains(text, StringComparison.Ordinal), $"The sign-in said '{text}': {SignIn}");

    [Then("the sign-in exits {int}")]
    public void ThenTheSignInExits(int exit) => Assert.True(SignIn.ExitCode == exit, $"Expected exit {exit}: {SignIn}");

    [Then("it exits {int}")]
    public void ThenTheCommandExits(int exit) => Assert.True(Last.ExitCode == exit, $"Expected exit {exit}: {Last}");

    [Then("its standard output is a link to {string}")]
    public void ThenItsStandardOutputIsALink(string part)
    {
        var line = Assert.Single(Last.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.True(Uri.TryCreate(line, UriKind.Absolute, out var link) && link.ToString().Contains(part, StringComparison.Ordinal), $"Not a link to {part}: {Last}");
        Assert.Contains("secret", Last.Error, StringComparison.Ordinal);
    }

    [Then("its standard output says {string}")]
    public void ThenItsStandardOutputSays(string text) => Assert.True(Last.Output.Contains(text, StringComparison.Ordinal), $"Did not say '{text}': {Last}");

    [Then("its standard output is the JSON error {string}")]
    public void ThenItsStandardOutputIsTheJsonError(string code)
    {
        using var error = JsonDocument.Parse(Last.Output);
        Assert.Equal(code, error.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Then("the accounts listed include {string} as an administrator")]
    public void ThenTheAccountsListedInclude(string name)
    {
        using var accounts = JsonDocument.Parse(Last.Output);
        Assert.Contains(accounts.RootElement.EnumerateArray(),
            a => a.GetProperty("name").GetString() == name && a.GetProperty("isAdministrator").GetBoolean());
    }

    // Two sign-ins in one record: the everyday one's tokens and the administrator's are different values.
    [Then("the administrator's sign-in is stored apart from the everyday one")]
    public void ThenTheAdministratorsSignInIsStoredApart()
    {
        using var credentials = JsonDocument.Parse(File.ReadAllText(Path.Combine(_first.ConfigDir, "credentials.json")));
        var session = Assert.Single(credentials.RootElement.GetProperty("Registries").EnumerateObject()).Value;
        var administrator = session.GetProperty("Administrator");
        Assert.NotEqual(session.GetProperty("AccessToken").GetString(), administrator.GetProperty("AccessToken").GetString());
        Assert.False(string.IsNullOrEmpty(administrator.GetProperty("RefreshToken").GetString()));
    }

    public void Dispose() => _second.Dispose();
}
