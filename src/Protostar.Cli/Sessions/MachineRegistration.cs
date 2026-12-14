using Protostar.Cli.Registry;

namespace Protostar.Cli.Sessions;

/// <summary>Registers this machine with a registry before the first thing it pushes there.</summary>
/// <remarks>
/// The registry records a version's machine name and system from the machine's row at push time (registry ADR 0012). A
/// machine not yet registered has no row, so a version it pushed first would keep only its id, and be shown by the start of
/// it. Every push of a skill or agent calls this first; memory, sessions and snapshots already register as they connect.
/// </remarks>
internal interface IMachineRegistration
{
    /// <summary>Registers this machine with <paramref name="registry"/> unless it already has, and remembers that it did.</summary>
    /// <remarks>
    /// A failure is not reported: the push goes ahead, and its version records the machine id alone, as before. Call it only
    /// with a token that may write; a read-only token cannot register.
    /// </remarks>
    Task EnsureAsync(Uri registry, string accessToken, CancellationToken cancellationToken);
}

/// <summary>Production <see cref="IMachineRegistration"/>.</summary>
internal sealed class MachineRegistration : IMachineRegistration
{
    private readonly ITranscriptApi _api;
    private readonly IMachineIdentity _machine;

    public MachineRegistration(ITranscriptApi api, IMachineIdentity machine)
    {
        _api = api;
        _machine = machine;
    }

    /// <inheritdoc />
    public async Task EnsureAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        if (_machine.IsRegisteredWith(registry))
            return;
        var machine = _machine.Get();
        if ((await _api.RegisterMachineAsync(registry, accessToken, machine.Id, machine.Name, machine.OperatingSystem, cancellationToken)).Ok)
            _machine.MarkRegistered(registry);
    }
}
