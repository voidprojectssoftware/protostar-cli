namespace Protostar.Cli.Registry;

/// <summary>The registry's redacted skill read, for <c>protostar skills show</c>.</summary>
/// <remarks>Apart from <see cref="IRegistryApi"/>, whose download installs a skill and must never be redacted.</remarks>
internal interface ISkillReadApi
{
    /// <summary>Downloads one version of the caller's skill with known secrets redacted (<c>GET /v1/skills/{name}/files?redacted=true</c>).</summary>
    /// <param name="registry">The registry base URL.</param>
    /// <param name="accessToken">A current bearer token for that registry.</param>
    /// <param name="name">The skill's exact name.</param>
    /// <param name="projectId">The skill's project; <c>null</c> for a global skill.</param>
    /// <param name="version">The version to read; <c>null</c> for the current one.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <remarks>
    /// Callers check the <c>skill-redacted-read</c> capability first: an older registry ignores <c>redacted</c> and sends the
    /// stored bytes. A file that is not UTF-8 text comes back empty, marked <see cref="RegistrySkillFile.Binary"/>.
    /// </remarks>
    Task<RegistrySkillDownload> GetRedactedSkillFilesAsync(
        Uri registry, string accessToken, string name, Guid? projectId, int? version, CancellationToken cancellationToken);
}
