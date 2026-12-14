namespace Protostar.Cli.Machines;

/// <summary>What a machine name may be, checked before anything is sent: the registry keeps up to 200 characters of it.</summary>
internal static class MachineName
{
    /// <summary>The most characters the registry keeps.</summary>
    public const int MaxLength = 200;

    /// <summary>Why <paramref name="name"/> cannot name a machine, or <c>null</c> when it can.</summary>
    /// <param name="name">The name as given.</param>
    /// <param name="what">How the command line calls it, for the message: <c>NEW</c>, <c>--machine-name</c>.</param>
    public static string? Check(string? name, string what) =>
        string.IsNullOrWhiteSpace(name) ? $"{what} needs a name for the machine, such as `work-laptop`."
        : name.Trim().Length > MaxLength ? $"{what} is longer than {MaxLength} characters."
        : name.Any(char.IsControl) ? $"{what} holds a control character."
        : null;
}
