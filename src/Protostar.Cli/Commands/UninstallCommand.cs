using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Install;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>Removes an installed protostar binary and (on Windows) its PATH entry.</summary>
internal sealed class UninstallCommand : Command<UninstallCommand.Settings>
{
    private readonly IHookInstallService _hooks;
    private readonly IHarnessCatalog _catalog;

    public UninstallCommand(IHookInstallService hooks, IHarnessCatalog catalog)
    {
        _hooks = hooks;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("-d|--dir <DIR>")]
        [Description("The install folder. Defaults to the per-user one.")]
        public string? Dir { get; init; }

        [CommandOption("--no-modify-path")]
        [Description("Do not remove the install directory from PATH.")]
        public bool NoModifyPath { get; init; }

        [CommandOption("--no-hooks")]
        [Description("Do not remove capture hooks from detected harnesses.")]
        public bool NoHooks { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root when removing hooks.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        if ((settings.Dir ?? InstallLocations.DefaultDir()) is not { } chosen)
        {
            if (settings.Json)
                return SessionsJson.Error(InstallJson.InstallFailed, InstallLocations.NoDefaultDir);
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{InstallLocations.NoDefaultDir}[/]");
            return 1;
        }

        var dir = Path.GetFullPath(chosen);
        var dest = Path.Combine(dir, InstallLocations.ExecutableName);

        // Remove the capture hooks first: they point at the binary we are about to delete, so
        // leaving them would dangle. Opt out with --no-hooks.
        HookRunResult? hooks = null;
        if (!settings.NoHooks)
        {
            // Hook removal is best-effort: render its outcome but never let it fail the uninstall.
            hooks = _hooks.Uninstall(new HookInstallOptions
            {
                RootOverride = settings.HarnessHome,
            });
            if (!settings.Json)
                HookInstallPresenter.Render(hooks, dryRun: false, _catalog);
        }

        if (!File.Exists(dest))
        {
            if (settings.Json)
                return Json(InstallJson.Uninstall(InstallJson.OutcomeNotInstalled, dir, keptFolder: false, finishesOnExit: false, hooks, _catalog));
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Nothing to remove: {Markup.Escape(dest)} does not exist.[/]");
            return 0;
        }

        // Only protostar's own files go, and a folder only when nothing else is left in it: the default
        // ~/.local/bin is shared with claude and other tools.
        IReadOnlyList<string> files;
        IReadOnlyList<string> folders;
        bool keepsOthers;
        try
        {
            files = InstalledFiles.Files(dir);
            folders = InstalledFiles.Folders(dir);
            keepsOthers = InstalledFiles.HoldsOthers(dir, files, folders);
        }
        catch (Exception ex)
        {
            if (settings.Json)
                return SessionsJson.Error(InstallJson.InstallFailed, $"Uninstall failed: {ex.Message}");
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Uninstall failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }

        // On Windows the running image is locked, so a self-uninstall (the common case, where the user
        // typed `protostar uninstall` and PATH resolved to the installed binary) cannot delete its own
        // protostar.exe in-process. Hand that one case to a detached helper that finishes the removal
        // once we exit. Everywhere else, and on Unix, where a running binary can be unlinked, delete here.
        var self = SelfRemoval.IsRunningExecutable(dest);
        var deferred = OperatingSystem.IsWindows() && self;
        // A single-file program reads assemblies from its own file as it first needs them, so load them
        // all before that file is gone, or the next line written to the console crashes.
        if (self && !deferred)
            LoadedProgram.LoadAll();
        try
        {
            if (deferred)
            {
                SelfRemoval.ScheduleAfterExit(files, folders);
            }
            else
            {
                foreach (var file in files)
                    File.Delete(file);
                InstalledFiles.RemoveEmptyFolders(folders);
            }
        }
        catch (Exception ex)
        {
            if (settings.Json)
                return SessionsJson.Error(InstallJson.InstallFailed, $"Uninstall failed: {ex.Message}");
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Uninstall failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }

        // The other tools in a kept folder may still need it on PATH.
        if (!settings.NoModifyPath && !keepsOthers)
            PathManager.RemoveFromPath(dir);
        if (settings.Json)
            return Json(InstallJson.Uninstall(InstallJson.OutcomeRemoved, dir, keptFolder: keepsOthers, finishesOnExit: deferred, hooks, _catalog));
        AnsiConsole.MarkupLine($"Removed [{Theme.Accent}]protostar[/] from [{Theme.Muted}]{Markup.Escape(dir)}[/].");
        if (keepsOthers)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Kept the folder, its other files and its PATH entry.[/]");
        if (deferred)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]The running executable finishes deleting itself as this process exits.[/]");
        return 0;
    }

    // Hook removal never fails an uninstall, with --json too: its record says what happened in each harness.
    private static int Json(System.Text.Json.Nodes.JsonObject record)
    {
        SessionsJson.WriteObject(record);
        return 0;
    }
}
