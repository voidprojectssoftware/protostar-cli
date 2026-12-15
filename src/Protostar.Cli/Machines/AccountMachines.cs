using Protostar.Cli.Auth;
using Protostar.Cli.Registry;
using Protostar.Cli.Sessions;

namespace Protostar.Cli.Machines;

/// <summary>Which machines the signed-in account has, which <c>auth status</c> and <c>setup</c> name beside the sign-in.</summary>
/// <remarks>
/// Testers who signed in "as dev" read the other machines' items as a stranger's (council wave 3), so the sign-in line names the
/// account's machines, from the registry's <c>GET /v1/machines</c>. A count alone confused the next wave: "1 machine" while setup
/// talked about old-laptop (council wave 6), so the line names them.
/// </remarks>
internal interface IAccountMachines
{
    /// <summary>The computers and connected apps the registry lists for the account signed in to <paramref name="registry"/>; <c>null</c> when it could not be asked.</summary>
    /// <remarks>Never fails: the sign-in line is complete without them.</remarks>
    Task<AccountMachineCount?> CountAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>What an account has: its computers, and the MCP clients registered as machines so their writes are attributed.</summary>
/// <param name="Machines">The computers, this one included when it is registered, which the sign-in line calls machines.</param>
/// <param name="ConnectedApps">The MCP clients (<see cref="RemoteMachine.ConnectedApp"/>).</param>
internal sealed record AccountMachineCount(int Machines, int ConnectedApps = 0)
{
    /// <summary>The names of the computers other than this one, most recently seen first.</summary>
    public IReadOnlyList<string> Others { get; init; } = [];

    /// <summary>This machine's name in the registry; <c>null</c> when it is not registered there yet.</summary>
    public string? RecordedAs { get; init; }

    /// <summary>The name this machine registers with from this run on, which replaces <see cref="RecordedAs"/> when they differ.</summary>
    public string? NamedHere { get; init; }

    /// <summary>Whether this machine is an access token's in <c>PROTOSTAR_TOKEN</c>, which names it after the token.</summary>
    public bool NamedByEnvironmentToken { get; init; }
}

/// <summary>Production <see cref="IAccountMachines"/>.</summary>
internal sealed class AccountMachines : IAccountMachines
{
    private readonly IAccessTokenProvider _tokens;
    private readonly ITranscriptApi _transcripts;
    private readonly IMachineIdentity _machine;
    private readonly IEnvironmentToken _environment;

    public AccountMachines(IAccessTokenProvider tokens, ITranscriptApi transcripts, IMachineIdentity machine, IEnvironmentToken environment)
    {
        _tokens = tokens;
        _transcripts = transcripts;
        _machine = machine;
        _environment = environment;
    }

    /// <inheritdoc />
    public async Task<AccountMachineCount?> CountAsync(Uri registry, CancellationToken cancellationToken)
    {
        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return null;
        var listed = await _transcripts.ListMachinesAsync(registry, session.AccessToken, cancellationToken);
        if (!listed.Ok)
            return null;
        // After the session lookup, which describes an access token, since a token's machine is the token's own.
        var here = _machine.Get();
        var computers = listed.Value!.Where(m => !m.ConnectedApp).ToList();
        return new AccountMachineCount(computers.Count, listed.Value!.Count - computers.Count)
        {
            Others = [.. computers.Where(m => m.Id != here.Id).OrderByDescending(m => m.LastSeenAt).Select(m => m.Name)],
            RecordedAs = computers.FirstOrDefault(m => m.Id == here.Id)?.Name,
            NamedHere = here.Name,
            NamedByEnvironmentToken = _environment.IsSet,
        };
    }
}

/// <summary>An <see cref="IAccountMachines"/> that never knows: the sign-in line then leaves the machines out.</summary>
internal sealed class NoAccountMachines : IAccountMachines
{
    public static readonly NoAccountMachines Instance = new();

    /// <inheritdoc />
    public Task<AccountMachineCount?> CountAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult<AccountMachineCount?>(null);
}
