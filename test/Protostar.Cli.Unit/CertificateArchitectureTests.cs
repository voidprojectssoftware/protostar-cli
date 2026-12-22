using System.Net.Security;
using System.Reflection;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Registry;
using Protostar.Cli.Update;
using Xunit;

namespace Protostar.Cli.Unit;

/// <summary>The rules of ADR 0007 a reviewer could miss, read from the CLI's IL: one place decides about certificates, and every client uses it or is named here.</summary>
public sealed class CertificateArchitectureTests
{
    private static readonly Assembly Cli = typeof(RegistryConnections).Assembly;

    // Clients of something that is not the registry. A remembered key must never reach these, so they may not use RegistryConnections.
    private static readonly Type[] NotTheRegistry = [typeof(ReleaseFeed), typeof(OtlpConnections)];

    [Fact]
    public void Every_client_goes_over_RegistryConnections_or_is_known_not_to_be_the_registrys()
    {
        var clients = Il.Methods(Cli).Where(m => Il.Calls(m).Any(c => Makes(c, typeof(HttpMessageInvoker)))).ToList();
        Assert.Contains(clients, m => m.DeclaringType == typeof(RegistryApi));
        Assert.Contains(clients, m => m.DeclaringType == typeof(ReleaseFeed));

        var offenders = clients
            .Where(m => !Il.IsInside(m.DeclaringType, typeof(RegistryConnections)))
            .Where(m => !NotTheRegistry.Any(t => Il.IsInside(m.DeclaringType, t)))
            .Where(m => !Il.Calls(m).Any(IsRegistryConnections))
            // These are handed their handler, and whoever makes one is held to the test below.
            .Where(m => !(m.DeclaringType == typeof(RegistryApi) && (m is ConstructorInfo || m.Name == nameof(RegistryApi.McpHttp))))
            .Select(Il.Name)
            .ToList();

        Assert.True(offenders.Count == 0,
            "Make a client for the registry over RegistryConnections, so the key trusted for it counts there too. One for anything "
            + "else goes over UntracedHttp.Handler() and is added to NotTheRegistry:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void What_is_not_the_registry_never_uses_its_connections()
    {
        var offenders = Il.Methods(Cli)
            .Where(m => NotTheRegistry.Any(t => Il.IsInside(m.DeclaringType, t)))
            .Where(m => Il.Calls(m).Any(IsRegistryConnections))
            .Select(Il.Name)
            .ToList();
        Assert.True(offenders.Count == 0, "A key trusted for a registry never counts for anything else:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Connections_are_opened_in_two_places_only()
    {
        // Every other handler is given one of these, so none can validate certificates its own way.
        Only("open connections of their own. Use RegistryConnections, or UntracedHttp for what is not the registry",
            c => Makes(c, typeof(HttpClientHandler)) || Makes(c, typeof(SocketsHttpHandler)) || Makes(c, typeof(SslStream)),
            typeof(RegistryConnections), typeof(UntracedHttp));
    }

    [Fact]
    public void Only_RegistryConnections_decides_about_a_certificate()
    {
        Only("decide about a certificate themselves",
            c => c.Name.Contains("CertificateValidationCallback", StringComparison.Ordinal)
                || c.Name.Contains("CertificateCustomValidationCallback", StringComparison.Ordinal)
                || c.Name.Contains("DangerousAcceptAnyServerCertificate", StringComparison.Ordinal)
                || c.Name == "set_" + nameof(SslClientAuthenticationOptions.CertificateChainPolicy),
            typeof(RegistryConnections));
    }

    private static void Only(string what, Func<MethodBase, bool> does, params Type[] allowed)
    {
        var found = Il.Methods(Cli).Where(m => Il.Calls(m).Any(does)).ToList();
        Assert.NotEmpty(found);
        var offenders = found.Where(m => !allowed.Any(t => Il.IsInside(m.DeclaringType, t))).Select(Il.Name).ToList();
        Assert.True(offenders.Count == 0, $"These {what} (ADR 0007):\n" + string.Join("\n", offenders));
    }

    private static bool Makes(MethodBase call, Type type) => call is ConstructorInfo && type.IsAssignableFrom(call.DeclaringType);

    private static bool IsRegistryConnections(MethodBase call) =>
        call.DeclaringType == typeof(RegistryConnections) && call.Name is nameof(RegistryConnections.Traced) or nameof(RegistryConnections.Untraced);
}
