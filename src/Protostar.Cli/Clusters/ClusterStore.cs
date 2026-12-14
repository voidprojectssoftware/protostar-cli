using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Protostar.Cli.Auth;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;

namespace Protostar.Cli.Clusters;

/// <summary>Remembers, per registry, the cluster this machine keeps to.</summary>
internal interface IClusterStore
{
    /// <summary>The remembered cluster.</summary>
    /// <remarks>A record that exists but cannot be read is not the same as none: taking it for none would sync everything.</remarks>
    StoredCluster Load(Uri registry);

    /// <summary>Remembers <paramref name="cluster"/>; returns false when it cannot be written.</summary>
    bool Save(Uri registry, ChosenCluster cluster);

    /// <summary>Forgets the remembered cluster; returns false when it cannot be removed.</summary>
    bool Forget(Uri registry);
}

/// <summary>What <see cref="IClusterStore.Load"/> found.</summary>
/// <param name="Cluster">The remembered cluster; <c>null</c> for none, or when it is not readable.</param>
/// <param name="Readable">False when there is a record and it cannot be read.</param>
internal sealed record StoredCluster(ChosenCluster? Cluster, bool Readable = true);

/// <summary>The cluster this machine keeps to, as of its last sync.</summary>
/// <param name="Id">The cluster's id, which a rename keeps.</param>
/// <param name="Name">Its name at the last sync.</param>
/// <param name="Since">When this machine took it on.</param>
/// <param name="Members">What was in it at the last sync.</param>
/// <param name="LeftAlone">
/// Full paths of the personal skills (folders) and agents (files) here that are neither pushed nor pulled: those that were
/// here already when the machine took the cluster on, and those taken out of it since.
/// </param>
/// <param name="Mentioned">Full paths of the personal skills and agents made here since, whose <c>clusters add</c> command was already printed.</param>
internal sealed record ChosenCluster(
    Guid Id, string Name, DateTimeOffset Since, IReadOnlyList<ChosenMember> Members, IReadOnlyList<string> LeftAlone, IReadOnlyList<string> Mentioned);

/// <summary>A member of the remembered cluster, with its name at the last sync.</summary>
internal sealed record ChosenMember(ClusterItemKind Kind, Guid Id, string Name);

/// <summary>Production <see cref="IClusterStore"/>: one file per registry under <c>~/.protostar/clusters/</c>.</summary>
internal sealed class ClusterStore : IClusterStore
{
    private static readonly JsonSerializerOptions Options = new(TranscriptJson.Options) { WriteIndented = true };

    /// <inheritdoc />
    public StoredCluster Load(Uri registry)
    {
        try
        {
            var path = FilePath(registry);
            if (!File.Exists(path))
                return new StoredCluster(null);
            var cluster = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path), Options)?.Cluster;
            return cluster is { Name: not null, Members: not null, LeftAlone: not null, Mentioned: not null }
                ? new StoredCluster(cluster)
                : new StoredCluster(null, Readable: false);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new StoredCluster(null, Readable: false);
        }
    }

    /// <inheritdoc />
    public bool Save(Uri registry, ChosenCluster cluster)
    {
        try
        {
            var path = FilePath(registry);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(new Stored(RegistryEndpoint.CredentialKey(registry), cluster), Options));
            FileRetry.Replace(temp, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool Forget(Uri registry)
    {
        try
        {
            var path = FilePath(registry);
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The registry is there for a person reading the file, whose name is only a hash.
    private sealed record Stored(string Registry, ChosenCluster Cluster);

    private static string FilePath(Uri registry) => Path.Combine(
        ProtostarPaths.ConfigDir(), "clusters",
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(RegistryEndpoint.CredentialKey(registry))))[..16] + ".json");
}
