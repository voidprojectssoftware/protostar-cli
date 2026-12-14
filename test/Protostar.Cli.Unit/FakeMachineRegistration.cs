using Protostar.Cli.Sessions;

namespace Protostar.Cli.Unit;

/// <summary>Records each registry a push asked to register this machine with, and what had been pushed by then.</summary>
internal sealed class FakeMachineRegistration : IMachineRegistration
{
    /// <summary>Called when the registration is asked for; its answer is recorded with the call, such as how many pushes came before.</summary>
    public Func<int>? Before { get; set; }

    /// <summary>Each call: the registry, and <see cref="Before"/>'s answer then.</summary>
    public List<(Uri Registry, int Before)> Calls { get; } = [];

    public Task EnsureAsync(Uri registry, string accessToken, CancellationToken cancellationToken)
    {
        Calls.Add((registry, Before?.Invoke() ?? 0));
        return Task.CompletedTask;
    }
}
