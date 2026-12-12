namespace Protostar.Cli.Infrastructure;

/// <summary>The user's home folder, from the operating system.</summary>
internal static class HomeFolder
{
    /// <summary>The absolute path of the home folder, which need not exist; <c>null</c> when the user has none.</summary>
    // DoNotVerify: a home folder that does not exist would otherwise come back empty, and `.protostar` or `.claude` would
    // land in the current folder, usually someone's checkout.
    public static string? Find() => Usable(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
        Environment.GetEnvironmentVariable("HOME"));

    /// <summary><paramref name="reported"/> when it names a home folder, given what <c>HOME</c> is.</summary>
    /// <remarks>
    /// On Unix .NET answers <c>/</c> for a user with no <c>HOME</c> and no entry in the user database. That is nobody's home
    /// unless <c>HOME</c> says so, as it does in a container started with a user id the image does not know.
    /// </remarks>
    internal static string? Usable(string reported, string? homeVariable) =>
        !Path.IsPathFullyQualified(reported) || (reported == "/" && string.IsNullOrEmpty(homeVariable)) ? null : reported;
}
