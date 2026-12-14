using System.Diagnostics;

namespace Protostar.Cli.Infrastructure;

// DIAG (cli#302, to be removed): timestamps since process start on standard error when PROTOSTAR_DIAG_302 is set.
internal static class Diag302
{
    private static readonly bool On = Environment.GetEnvironmentVariable("PROTOSTAR_DIAG_302") == "1";
    private static readonly DateTime Started = On ? Process.GetCurrentProcess().StartTime.ToUniversalTime() : default;

    public static void Mark(string label)
    {
        if (On)
            Console.Error.WriteLine($"diag302 {label} {(DateTime.UtcNow - Started).TotalMilliseconds:0} t{Environment.CurrentManagedThreadId} pool{ThreadPool.ThreadCount}/{ThreadPool.PendingWorkItemCount}");
    }

    public sealed class Timing : DelegatingHandler
    {
        public Timing(HttpMessageHandler inner)
            : base(inner)
        {
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var name = Name(request);
            Mark($"send-sync-{name}");
            try
            {
                var response = base.Send(request, cancellationToken);
                Mark($"answer-sync-{name}");
                return response;
            }
            catch (Exception e)
            {
                Mark($"fail-sync-{name}-{e.GetType().Name}");
                throw;
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var name = Name(request);
            Mark($"send-async-{name}");
            try
            {
                var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                Mark($"answer-async-{name}");
                return response;
            }
            catch (Exception e)
            {
                Mark($"fail-async-{name}-{e.GetType().Name}");
                throw;
            }
        }

        private static string Name(HttpRequestMessage request) =>
            (request.RequestUri?.AbsolutePath.EndsWith("logs", StringComparison.Ordinal) == true ? "logs" : "traces") + (request.Content?.Headers.ContentLength == 0 ? "-empty" : "");
    }
}
