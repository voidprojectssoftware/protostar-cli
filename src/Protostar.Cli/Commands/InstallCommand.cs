using System.ComponentModel;
using Protostar.Cli.Harness;
using Protostar.Cli.Hooks;
using Protostar.Cli.Install;
using Protostar.Cli.Sessions;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Protostar.Cli.Commands;

/// <summary>
/// Self-installs the running binary: copies it into a per-user directory, ensures that directory is
/// on PATH (unless --no-modify-path), then wires capture hooks into detected harnesses (unless
/// --no-hooks). A single-file publish is copied alone; a framework-dependent build has its whole
/// output copied so the launcher can find its .dll.
/// </summary>
internal sealed class InstallCommand : Command<InstallCommand.Settings>
{
    private readonly IHookInstallService _hooks;
    private readonly IHarnessCatalog _catalog;

    public InstallCommand(IHookInstallService hooks, IHarnessCatalog catalog)
    {
        _hooks = hooks;
        _catalog = catalog;
    }

    public sealed class Settings : CommandSettings
    {
        [CommandOption("-d|--dir <DIR>")]
        [Description("Install directory. Defaults to a per-user location.")]
        public string? Dir { get; init; }

        [CommandOption("--no-modify-path")]
        [Description("Do not add the install directory to PATH.")]
        public bool NoModifyPath { get; init; }

        [CommandOption("--no-hooks")]
        [Description("Do not install capture hooks into detected harnesses.")]
        public bool NoHooks { get; init; }

        [CommandOption("--harness-home <DIR>")]
        [Description("Override the harness config root when installing hooks.")]
        public string? HarnessHome { get; init; }

        [CommandOption("--json")]
        [Description("Print one JSON object instead of text.")]
        public bool Json { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellation)
    {
        var source = Environment.ProcessPath;
        if (source is null || !File.Exists(source))
        {
            if (settings.Json)
                return SessionsJson.Error(InstallJson.InstallFailed, "Could not determine the running executable to install.");
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Could not determine the running executable to install.[/]");
            return 1;
        }

        if ((settings.Dir ?? InstallLocations.DefaultDir()) is not { } dir)
        {
            if (settings.Json)
                return SessionsJson.Error(InstallJson.InstallFailed, InstallLocations.NoDefaultDir);
            AnsiConsole.MarkupLine($"[{Theme.Fail}]{InstallLocations.NoDefaultDir}[/]");
            return 1;
        }

        var dest = Path.Combine(dir, InstallLocations.ExecutableName);

        if (PathsEqual(source, dest))
        {
            if (settings.Json)
                return Json(settings, dir, dest, InstallJson.OutcomeAlreadyInstalled, frameworkDependent: false);
            AnsiConsole.MarkupLine($"[{Theme.Ok}]protostar[/] is already installed at [{Theme.Muted}]{Markup.Escape(dest)}[/].");
            ReportPath(dir, settings.NoModifyPath);
            return InstallHooksTail(settings, dest);
        }

        // A framework-dependent build leaves "<name>.dll" beside the apphost ".exe"; that whole set
        // must travel together or the installed launcher cannot find its program. A single-file
        // self-contained publish has no such sibling and is copied alone.
        var sourceDir = Path.GetDirectoryName(source)!;
        var isSingleFile = !File.Exists(Path.Combine(sourceDir, Path.GetFileNameWithoutExtension(source) + ".dll"));

        try
        {
            Directory.CreateDirectory(dir);
            if (isSingleFile)
                File.Copy(source, dest, overwrite: true);
            else
                InstalledFiles.Record(dir, CopyDirectory(sourceDir, dir, ""));

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(dest,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }
        catch (Exception ex)
        {
            if (settings.Json)
                return SessionsJson.Error(InstallJson.InstallFailed, $"Install failed: {ex.Message}");
            AnsiConsole.MarkupLine($"[{Theme.Fail}]Install failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }

        if (settings.Json)
            return Json(settings, dir, dest, InstallJson.OutcomeInstalled, frameworkDependent: !isSingleFile);
        AnsiConsole.MarkupLine($"Installed [{Theme.Accent}]protostar[/] [{Theme.Muted}]v{CliInfo.Version}[/] → [{Theme.Muted}]{Markup.Escape(dest)}[/]");
        if (!isSingleFile)
            AnsiConsole.MarkupLine($"[{Theme.Muted}]Framework-dependent build: copied the full build output; requires the .NET runtime.[/]");
        ReportPath(dir, settings.NoModifyPath);
        return InstallHooksTail(settings, dest);
    }

    // Returns the copied files relative to destDir, for the uninstall to remove exactly those.
    private static List<string> CopyDirectory(string sourceDir, string destDir, string relative)
    {
        var copied = new List<string>();
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
            copied.Add(Path.Combine(relative, Path.GetFileName(file)));
        }
        foreach (var sub in Directory.EnumerateDirectories(sourceDir))
            copied.AddRange(CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)), Path.Combine(relative, Path.GetFileName(sub))));
        return copied;
    }

    // After placing the binary, wire capture hooks into every detected harness (non-interactive,
    // pointing the hooks at the binary we just installed). Opt out with --no-hooks.
    private int InstallHooksTail(Settings settings, string dest)
    {
        if (settings.NoHooks)
            return 0;

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[{Theme.Muted}]Installing capture hooks into detected harnesses...[/]");
        var result = _hooks.Install(new HookInstallOptions
        {
            RootOverride = settings.HarnessHome,
            ExePathOverride = dest,
        });
        return HookInstallPresenter.Render(result, dryRun: false, _catalog);
    }

    // --json: the PATH and the hooks as the text does them, said in one object (InstallJson.Install).
    private int Json(Settings settings, string dir, string dest, string outcome, bool frameworkDependent)
    {
        var hint = settings.NoModifyPath ? null : PathManager.EnsureOnPath(dir);
        var hooks = settings.NoHooks ? null : _hooks.Install(new HookInstallOptions
        {
            RootOverride = settings.HarnessHome,
            ExePathOverride = dest,
        });
        var onPath = settings.NoModifyPath ? PathManager.IsOnPath(dir) : hint is null;
        SessionsJson.WriteObject(InstallJson.Install(outcome, dest, frameworkDependent, onPath, hint, hooks, _catalog));
        return InstallJson.HooksFailed(hooks) ? 1 : 0;
    }

    private static void ReportPath(string dir, bool noModifyPath)
    {
        if (noModifyPath)
        {
            if (!PathManager.IsOnPath(dir))
                AnsiConsole.MarkupLine($"[{Theme.Muted}]{Markup.Escape(dir)} is not on PATH (left unchanged).[/]");
            return;
        }

        var hint = PathManager.EnsureOnPath(dir);
        if (hint is not null)
            AnsiConsole.MarkupLine($"[{Theme.Warn}]{Markup.Escape(hint)}[/]");
    }

    private static bool PathsEqual(string a, string b)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), comparison);
    }
}
