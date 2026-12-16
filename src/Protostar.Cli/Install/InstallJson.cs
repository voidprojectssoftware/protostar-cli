using System.Text.Json.Nodes;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;

namespace Protostar.Cli.Install;

/// <summary>What <c>install --json</c> and <c>uninstall --json</c> print (docs/reference/json-output.md).</summary>
internal static class InstallJson
{
    /// <summary>The error code of an install or uninstall that could not copy or remove the binary, or find where to.</summary>
    public const string InstallFailed = "install_failed";

    /// <summary><c>outcome</c> of an install that copied the binary.</summary>
    public const string OutcomeInstalled = "installed";

    /// <summary><c>outcome</c> of an install run from the binary it would have copied over.</summary>
    public const string OutcomeAlreadyInstalled = "alreadyInstalled";

    /// <summary><c>outcome</c> of an uninstall that removed the binary.</summary>
    public const string OutcomeRemoved = "removed";

    /// <summary><c>outcome</c> of an uninstall that found no binary to remove.</summary>
    public const string OutcomeNotInstalled = "notInstalled";

    /// <summary>The <c>install --json</c> object.</summary>
    /// <param name="outcome"><see cref="OutcomeInstalled"/> or <see cref="OutcomeAlreadyInstalled"/>.</param>
    /// <param name="path">The installed binary.</param>
    /// <param name="frameworkDependent">The whole build output was copied, and it needs the .NET runtime.</param>
    /// <param name="onPath">Its folder is on PATH, or was added to it.</param>
    /// <param name="pathHint">What to do to put it on PATH; <c>null</c> when nothing is needed.</param>
    /// <param name="hooks">The capture hooks installed; <c>null</c> with <c>--no-hooks</c>.</param>
    public static JsonObject Install(string outcome, string path, bool frameworkDependent, bool onPath, string? pathHint, HookRunResult? hooks, IHarnessCatalog catalog)
    {
        var record = new JsonObject { ["outcome"] = outcome, ["path"] = path, ["version"] = CliInfo.Version };
        if (frameworkDependent)
            record["frameworkDependent"] = true;
        record["onPath"] = onPath;
        if (pathHint is not null)
            record["pathHint"] = pathHint;
        if (hooks is not null)
            record["hooks"] = HookInstallPresenter.Record(hooks, dryRun: false, catalog);
        return record;
    }

    /// <summary>The <c>uninstall --json</c> object.</summary>
    /// <param name="outcome"><see cref="OutcomeRemoved"/> or <see cref="OutcomeNotInstalled"/>.</param>
    /// <param name="dir">The install folder.</param>
    /// <param name="keptFolder">The folder holds other files, so it and its PATH entry were kept.</param>
    /// <param name="finishesOnExit">The running binary deletes itself as the process exits (Windows).</param>
    /// <param name="hooks">The capture hooks removed; <c>null</c> with <c>--no-hooks</c>.</param>
    public static JsonObject Uninstall(string outcome, string dir, bool keptFolder, bool finishesOnExit, HookRunResult? hooks, IHarnessCatalog catalog)
    {
        var record = new JsonObject { ["outcome"] = outcome, ["dir"] = dir };
        if (keptFolder)
            record["keptFolder"] = true;
        if (finishesOnExit)
            record["finishesOnExit"] = true;
        if (hooks is not null)
            record["hooks"] = HookInstallPresenter.Record(hooks, dryRun: false, catalog);
        return record;
    }

    /// <summary>Whether a hook run stopped before any harness or failed in one; <c>false</c> for none.</summary>
    public static bool HooksFailed(HookRunResult? hooks) =>
        hooks is not null && (hooks.Failure != HookRunFailure.None || hooks.Results.Any(r => r.Failed));
}
