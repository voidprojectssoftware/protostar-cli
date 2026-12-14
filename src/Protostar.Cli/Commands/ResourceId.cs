using Spectre.Console;

namespace Protostar.Cli.Commands;

/// <summary>The rules for a command's <c>--id</c>: a registry resource's own id (registry ADR 0009), given instead of its name.</summary>
internal static class ResourceId
{
    /// <summary>Checks that the resource is named once: by <paramref name="name"/>, or by a full <paramref name="id"/> alone.</summary>
    /// <param name="id">The <c>--id</c> given, as typed; <c>null</c> when left out.</param>
    /// <param name="name">The name argument; empty when left out.</param>
    /// <param name="kind">What it is, for the messages: <c>skill</c>, <c>agent</c>, ...</param>
    /// <param name="lister">The command that prints the ids.</param>
    public static ValidationResult Validate(string? id, string name, string kind, string lister) =>
        id is not null
            ? !Guid.TryParse(id, out _) ? ValidationResult.Error($"--id needs {(kind[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an" : "a")} {kind}'s full id, such as {Guid.Empty}; `{lister}` prints them.")
            : !string.IsNullOrWhiteSpace(name) ? ValidationResult.Error($"--id names the {kind} on its own: give it without a name.")
            : ValidationResult.Success()
        : string.IsNullOrWhiteSpace(name) ? ValidationResult.Error($"Give the {kind}'s name, or its --id. `{lister}` lists them.")
        : ValidationResult.Success();

    /// <summary>The id given, already validated; <c>null</c> when left out.</summary>
    public static Guid? Parse(string? id) => id is null ? null : Guid.Parse(id);
}
