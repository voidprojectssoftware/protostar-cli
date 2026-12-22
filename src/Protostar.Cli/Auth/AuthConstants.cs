namespace Protostar.Cli.Auth;

/// <summary>
/// Shared constants for the OAuth loopback flow against the protostar registry. These mirror what
/// the registry seeds for the <c>protostar-cli</c> public client (client id, callback path, scopes).
/// </summary>
internal static class AuthConstants
{
    public const string ClientId = "protostar-cli";
    public const string CallbackPath = "/callback";

    /// <summary>The path of the registry's MCP endpoint, which is also its resource identifier's path (RFC 8707).</summary>
    public const string McpPath = "/mcp";

    // offline_access yields a refresh token (the client is granted the refresh-token flow).
    public const string Scopes = "openid profile email registry offline_access";

    /// <summary>The administrator's sign-in's scopes: the everyday ones and <c>registry:admin</c> (registry ADR 0021).</summary>
    /// <remarks>Asked for only by <see cref="AdministratorSession"/>, whose tokens only <c>protostar registry</c> sends.</remarks>
    public const string AdministratorScopes = "openid profile email registry registry:admin offline_access";

    // The API major this CLI speaks. Checked against the registry's advertised apiMajors on connect.
    public const int SupportedApiMajor = 1;

    public const string RegistryEnvVar = "PROTOSTAR_REGISTRY_URL";

    /// <summary>Holds an access token, used instead of any stored session. See <see cref="IEnvironmentToken"/>.</summary>
    public const string TokenEnvVar = "PROTOSTAR_TOKEN";

    // Dev default: the registry's pinned local Aspire port. Used when there is no --registry,
    // PROTOSTAR_REGISTRY_URL or saved default (this becomes the deployed URL once a registry is hosted).
    public const string DefaultRegistryUrl = "https://localhost:7443";
}
