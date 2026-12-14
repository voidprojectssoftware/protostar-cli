using Protostar.Cli.EndToEnd.Support;
using Reqnroll;

namespace Protostar.Cli.EndToEnd.Steps;

/// <summary>Starts the stack once for the run and removes it at the end, and brings the object store back after the scenario that stops it.</summary>
[Binding]
public sealed class StackHooks
{
    /// <summary>Where the run leaves the collector's file and the registry's console, for reading a failure (CI uploads it).</summary>
    public static readonly string ArtifactsFolder = Path.Combine(AppContext.BaseDirectory, "e2e-artifacts");

    [BeforeTestRun]
    public static Task StartStackAsync() => EndToEndStack.StartAsync();

    [AfterTestRun]
    public static async Task StopStackAsync()
    {
        try
        {
            await EndToEndStack.SaveAsync(ArtifactsFolder);
        }
        finally
        {
            await EndToEndStack.StopAsync();
        }
    }

    [AfterScenario("object-store-stopped")]
    public static Task StartObjectStoreAsync() => EndToEndStack.StartObjectStoreAsync();
}
