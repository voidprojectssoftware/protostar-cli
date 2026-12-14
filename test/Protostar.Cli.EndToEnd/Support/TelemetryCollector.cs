using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;

namespace Protostar.Cli.EndToEnd.Support;

/// <summary>The OpenTelemetry Collector both programs export to: OTLP over HTTP in, OTLP JSON lines to a file out.</summary>
/// <remarks>
/// <para>
/// Copied from the registry's acceptance suite (registry PR #192, <c>TelemetryCollector</c>) until the monorepo, with
/// the same pinned image and configuration, and a network alias so the registry's container reaches it as
/// <c>collector</c> while the CLI on the host reaches it on a mapped port.
/// </para>
/// <para>
/// No batch processor, so a span is in the file as soon as a program exports it, and the file exporter flushes every
/// 100 ms. Metrics are received and dropped (<c>nop</c>). The image is built from scratch: no shell and no
/// <c>/tmp</c>, and the collector runs as user 10001, so the output file is copied in empty and writable before the
/// start, and read back through Docker's archive API (<see cref="IContainer.ReadFileAsync"/>).
/// </para>
/// </remarks>
public static class TelemetryCollector
{
    /// <summary>The image: <c>otel/opentelemetry-collector-contrib:0.141.0</c>, by its digest, as the registry's suite pins it.</summary>
    public const string Image =
        "otel/opentelemetry-collector-contrib@sha256:b14234c4bc1b7364629af272e564913bb57bdc9736d45b8b6db5ab3417dc75f9";

    /// <summary>The name the registry's container reaches the collector by.</summary>
    public const string Alias = "collector";

    /// <summary>The OTLP/HTTP port, inside the network.</summary>
    public const int OtlpHttpPort = 4318;

    private const string OutputPath = "/telemetry/telemetry.jsonl";
    private const string ConfigPath = "/etc/otelcol-contrib/config.yaml";
    private const uint CollectorUser = 10001;

    private static readonly string Config = $"""
        receivers:
          otlp:
            protocols:
              http:
                endpoint: 0.0.0.0:{OtlpHttpPort}
        exporters:
          file:
            path: {OutputPath}
            format: json
            flush_interval: 100ms
          nop:
        service:
          pipelines:
            traces:
              receivers: [otlp]
              exporters: [file]
            logs:
              receivers: [otlp]
              exporters: [file]
            metrics:
              receivers: [otlp]
              exporters: [nop]
        """;

    /// <summary>The collector's container on <paramref name="network"/>, labelled <paramref name="label"/>, not yet started.</summary>
    public static IContainer Build(INetwork network, string label) =>
        new ContainerBuilder(Image)
            .WithLabel(label, "collector")
            .WithNetwork(network)
            .WithNetworkAliases(Alias)
            .WithResourceMapping(Encoding.UTF8.GetBytes(Config), ConfigPath, fileMode: Unix.FileMode644)
            .WithResourceMapping([], OutputPath, CollectorUser, CollectorUser, Unix.FileMode644)
            .WithPortBinding(OtlpHttpPort, assignRandomHostPort: true)
            // The receiver answers any path once it listens; a 404 for GET / is its answer.
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r
                .ForPort(OtlpHttpPort).ForPath("/").ForStatusCodeMatching(status => (int)status < 500)))
            .Build();

    /// <summary>The OTLP/HTTP base URL the CLI on the host exports to; the exporter appends <c>/v1/traces</c> and <c>/v1/logs</c>.</summary>
    public static string Url(IContainer collector) =>
        $"http://localhost:{collector.GetMappedPublicPort(OtlpHttpPort)}";

    /// <summary>The whole output file as text.</summary>
    public static async Task<string> ReadAsync(IContainer collector) =>
        Encoding.UTF8.GetString(await collector.ReadFileAsync(OutputPath));
}
