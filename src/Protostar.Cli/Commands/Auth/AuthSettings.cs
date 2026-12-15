using System.ComponentModel;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands.Auth;

/// <summary>Options shared by every <c>protostar auth</c> command.</summary>
internal abstract class AuthSettings : CommandSettings
{
    [CommandOption("--registry <URL>")]
    [Description("The registry's URL, instead of the one setup saved.")]
    public string? Registry { get; init; }
}
