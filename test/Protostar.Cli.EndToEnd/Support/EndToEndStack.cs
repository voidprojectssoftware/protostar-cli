using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Testcontainers.PostgreSql;

namespace Protostar.Cli.EndToEnd.Support;

/// <summary>The stack one run shares: Postgres, RustFS, the registry image and the collector, on one Docker network.</summary>
/// <remarks>
/// <para>
/// CLI ADR 0006, "Proving it". The registry runs as its own CI smoke test runs it: <c>Development</c>, plain HTTP on
/// 8080, which it accepts only when the <c>Host</c> header is a loopback name (so the CLI is pointed at
/// <c>localhost:&lt;mapped port&gt;</c>, never the container's address), and the dev sign-in. It exports over
/// <c>http/protobuf</c> to <c>http://collector:4318</c> with a short batch delay, so the scenarios poll the collector's
/// file rather than wait out a five second batch.
/// </para>
/// <para>
/// Every image is pinned by digest: the registry's in <c>registry-image.txt</c>, bumped in a PR of its own, so a
/// registry regression shows up there and never as a CLI failure with no CLI change. Docker may be shared with other
/// work, so the containers get Docker's random names plus the <see cref="Label"/> label, and are only ever removed by
/// this class or by Testcontainers' reaper, which removes them if the run dies first.
/// </para>
/// </remarks>
public static class EndToEndStack
{
    /// <summary>The label on every container this suite starts.</summary>
    public const string Label = "dev.protostar.cli-end-to-end";

    /// <summary><c>postgres:18</c>, by its digest.</summary>
    public const string PostgresImage = "postgres@sha256:64c8b0d31e4ab6ea665e8426ea406a94bf52de3c05b3a4a8bf713704eefa9328";

    /// <summary><c>rustfs/rustfs:1.0.5</c>, by its digest.</summary>
    public const string ObjectStoreImage = "rustfs/rustfs@sha256:b81d16a90ee25bd9511280127ca1471788c6e874cf0f0da759645f46b2dc1d74";

    private const int RegistryPort = 8080;
    private const int S3Port = 9000;
    private const string DatabasePassword = "end-to-end";
    private const string AccessKey = "end-to-end-access";
    private const string SecretKey = "end-to-end-secret-0123456789abcdefghij";

    private static INetwork? _network;
    private static PostgreSqlContainer? _postgres;
    private static IContainer? _objectStore;
    private static IContainer? _collector;
    private static IContainer? _registry;

    /// <summary>
    /// The registry image the run uses: <c>PROTOSTAR_E2E_REGISTRY_IMAGE</c> when set, for a registry built locally from a branch not yet released,
    /// otherwise the one line of <c>registry-image.txt</c> that is not a comment.
    /// </summary>
    public static string RegistryImage { get; } = Environment.GetEnvironmentVariable("PROTOSTAR_E2E_REGISTRY_IMAGE") is { Length: > 0 } image ? image : File.ReadLines(Path.Combine(AppContext.BaseDirectory, "registry-image.txt"))
        .Select(line => line.Trim())
        .Single(line => line.Length > 0 && !line.StartsWith('#'));

    /// <summary>The registry's URL for the CLI: <c>localhost</c> and the mapped port, a loopback name the registry serves plain HTTP to.</summary>
    public static string RegistryUrl => $"http://localhost:{Registry.GetMappedPublicPort(RegistryPort)}";

    /// <summary>The collector's OTLP/HTTP base URL, for the CLI's <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>.</summary>
    public static string CollectorUrl => TelemetryCollector.Url(Collector);

    public static async Task StartAsync()
    {
        _network = new NetworkBuilder().WithLabel(Label, "network").Build();
        await _network.CreateAsync();

        _postgres = new PostgreSqlBuilder(PostgresImage)
            .WithLabel(Label, "postgres")
            .WithNetwork(_network)
            .WithNetworkAliases("postgres")
            .WithDatabase("registry")
            .WithUsername("registry")
            .WithPassword(DatabasePassword)
            .Build();

        _objectStore = new ContainerBuilder(ObjectStoreImage)
            .WithLabel(Label, "objectstore")
            .WithNetwork(_network)
            .WithNetworkAliases("objectstore")
            .WithEnvironment("RUSTFS_ACCESS_KEY", AccessKey)
            .WithEnvironment("RUSTFS_SECRET_KEY", SecretKey)
            .WithPortBinding(S3Port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(S3Port).ForPath("/health")))
            .Build();

        _collector = TelemetryCollector.Build(_network, Label);

        await Task.WhenAll(_postgres.StartAsync(), _objectStore.StartAsync(), _collector.StartAsync());

        _registry = new ContainerBuilder(RegistryImage)
            .WithLabel(Label, "registry")
            .WithNetwork(_network)
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("ConnectionStrings__registrydb",
                $"Host=postgres;Database=registry;Username=registry;Password={DatabasePassword};GSS Encryption Mode=Disable")
            .WithEnvironment("ObjectStore__ServiceUrl", $"http://objectstore:{S3Port}")
            .WithEnvironment("ObjectStore__AccessKey", AccessKey)
            .WithEnvironment("ObjectStore__SecretKey", SecretKey)
            .WithEnvironment("OTEL_EXPORTER_OTLP_ENDPOINT", $"http://{TelemetryCollector.Alias}:{TelemetryCollector.OtlpHttpPort}")
            .WithEnvironment("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf")
            // The batch processors' delay, 5 s by default, for spans and log records: the scenarios poll, never sleep.
            .WithEnvironment("OTEL_BSP_SCHEDULE_DELAY", "100")
            .WithEnvironment("OTEL_BLRP_SCHEDULE_DELAY", "100")
            .WithPortBinding(RegistryPort, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r
                .ForPort(RegistryPort).ForPath("/health").ForResponseMessageMatching(async response =>
                    (await response.Content.ReadAsStringAsync()).Contains("Healthy", StringComparison.Ordinal))))
            .Build();

        await _registry.StartAsync();
    }

    /// <summary>The capabilities the registry's <c>/v1/meta</c> lists, so a scenario that needs a newer registry than the pinned one can skip.</summary>
    public static async Task<IReadOnlyList<string>> CapabilitiesAsync()
    {
        using var http = new HttpClient();
        using var meta = JsonDocument.Parse(await http.GetStringAsync($"{RegistryUrl}/v1/meta"));
        return meta.RootElement.TryGetProperty("capabilities", out var listed)
            ? [.. listed.EnumerateArray().Select(c => c.GetString()!)]
            : [];
    }

    /// <summary>Writes the collector's file and the registry's console to <paramref name="folder"/>, for a run that failed to be read.</summary>
    public static async Task SaveAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        if (_collector is not null && _collector.State == TestcontainersStates.Running)
            await File.WriteAllTextAsync(Path.Combine(folder, "telemetry.jsonl"), await TelemetryCollector.ReadAsync(_collector));
        if (_registry is not null)
        {
            var (stdout, stderr) = await _registry.GetLogsAsync();
            await File.WriteAllTextAsync(Path.Combine(folder, "registry.log"), stdout + stderr);
        }
    }

    public static async Task StopAsync()
    {
        foreach (var container in new IAsyncDisposable?[] { _registry, _collector, _objectStore, _postgres })
        {
            if (container is not null)
                await container.DisposeAsync();
        }

        if (_network is not null)
            await _network.DisposeAsync();
    }

    /// <summary>Everything the collector has written so far: OTLP JSON, one export request per line.</summary>
    public static Task<string> ReadCollectedAsync() => TelemetryCollector.ReadAsync(Collector);

    /// <summary>Stops the object store, so the registry's next store call fails; <see cref="StartObjectStoreAsync"/> brings it back.</summary>
    public static Task StopObjectStoreAsync() => ObjectStore.StopAsync();

    /// <summary>Starts the stopped object store again, with the bucket and objects it held.</summary>
    public static async Task StartObjectStoreAsync()
    {
        if (ObjectStore.State != TestcontainersStates.Running)
            await ObjectStore.StartAsync();
    }

    private static IContainer Registry =>
        _registry ?? throw new InvalidOperationException("The test run's containers have not been started.");

    private static IContainer Collector =>
        _collector ?? throw new InvalidOperationException("The test run's containers have not been started.");

    private static IContainer ObjectStore =>
        _objectStore ?? throw new InvalidOperationException("The test run's containers have not been started.");
}
