using Protostar.Cli.Auth;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Machines;

/// <summary>How many machines the signed-in account has, which <c>auth status</c> and <c>setup</c> name beside the sign-in.</summary>
/// <remarks>
/// Testers who signed in "as dev" read the other machines' items as a stranger's (council wave 3). Every machine on an account
/// is its owner's, so the sign-in line says so with the count, from the registry's <c>GET /v1/machines</c>.
/// </remarks>
internal interface IAccountMachines
{
    /// <summary>How many machines the registry lists for the account signed in to <paramref name="registry"/>; <c>null</c> when it could not be asked.</summary>
    /// <remarks>Never fails: the sign-in line is complete without the count.</remarks>
    Task<int?> CountAsync(Uri registry, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IAccountMachines"/>.</summary>
internal sealed class AccountMachines : IAccountMachines
{
    private readonly IAccessTokenProvider _tokens;
    private readonly ITranscriptApi _transcripts;

    public AccountMachines(IAccessTokenProvider tokens, ITranscriptApi transcripts)
    {
        _tokens = tokens;
        _transcripts = transcripts;
    }

    /// <inheritdoc />
    public async Task<int?> CountAsync(Uri registry, CancellationToken cancellationToken)
    {
        var lookup = await _tokens.GetSessionAsync(registry, cancellationToken);
        if (lookup is not { State: SessionState.Current, Session: { } session })
            return null;
        var listed = await _transcripts.ListMachinesAsync(registry, session.AccessToken, cancellationToken);
        return listed.Ok ? listed.Value!.Count : null;
    }
}

/// <summary>An <see cref="IAccountMachines"/> that never knows: the sign-in line then leaves the count out.</summary>
internal sealed class NoAccountMachines : IAccountMachines
{
    public static readonly NoAccountMachines Instance = new();

    /// <inheritdoc />
    public Task<int?> CountAsync(Uri registry, CancellationToken cancellationToken) => Task.FromResult<int?>(null);
}
