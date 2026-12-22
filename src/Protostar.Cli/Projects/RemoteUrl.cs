using System.Text.RegularExpressions;

namespace Protostar.Cli.Projects;

/// <summary>Drops the user part from a git remote's URL, and with it any password or token (protostar-registry#312).</summary>
/// <remarks>
/// <para>
/// A remote can carry credentials in its address (<c>https://user:token@host/owner/repo</c>). The registry matches projects by
/// the normalised remote, which never had the user part, so the CLI does not send it. The two patterns are the registry's
/// <c>RemoteUrl</c> patterns, which its <c>Normalise</c> reads an address with, so what is left normalises to the same text and
/// the folder matches the same project. Change them only together with the registry's.
/// </para>
/// <para>
/// <c>https://alice:token@github.com/owner/repo</c> becomes <c>https://github.com/owner/repo</c>,
/// <c>ssh://git@github.com/owner/repo</c> becomes <c>ssh://github.com/owner/repo</c>, and the scp-like
/// <c>git@github.com:owner/repo</c> becomes <c>github.com:owner/repo</c>. A local path comes back unchanged.
/// </para>
/// </remarks>
internal static partial class RemoteUrl
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*://(?<user>[^@/]*@)?(?<host>[^/:]*)(?::\d*)?(?<path>/.*)?$")]
    private static partial Regex WithScheme();

    // scp-like syntax: [user@]host:path, where host is not a single letter (that is a Windows drive).
    [GeneratedRegex(@"^(?<user>[^@/\\]+@)?(?<host>[^/\\:]{2,}):(?<path>[^/\\].*)$")]
    private static partial Regex ScpLike();

    /// <summary><paramref name="url"/> without its user part, or <paramref name="url"/> itself when it has none.</summary>
    public static string WithoutUserInfo(string url)
    {
        var trimmed = url.Trim();
        var user = WithScheme().Match(trimmed) is { Success: true } scheme ? scheme.Groups["user"]
            : ScpLike().Match(trimmed) is { Success: true } scp ? scp.Groups["user"]
            : null;
        return user is { Success: true } ? trimmed.Remove(user.Index, user.Length) : url;
    }
}
