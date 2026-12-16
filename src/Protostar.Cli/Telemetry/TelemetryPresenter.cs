using System.Globalization;
using System.Text.Json.Nodes;
using Protostar.Cli.Infrastructure;
using Protostar.Cli.Sessions;
using Spectre.Console;

namespace Protostar.Cli.Telemetry;

/// <summary>The console face of <c>protostar telemetry</c>: a short report, or one JSON object with <c>--json</c>.</summary>
/// <remarks>
/// Nothing here can print a header value or an endpoint's credentials: <see cref="TelemetryReport"/> holds neither. JSON
/// follows the contract of every <c>--json</c> command, through <see cref="SessionsJson"/>: data only on standard output,
/// camelCase names, absent values left out, and a failure as <c>{"error":{"code":...,"message":...}}</c> on standard error.
/// </remarks>
internal static class TelemetryPresenter
{
    /// <summary>The <c>--json</c> error code of <c>telemetry test</c> with telemetry off.</summary>
    public const string Off = "telemetry_off";

    /// <summary>Renders <c>protostar telemetry</c> and returns 0.</summary>
    public static int RenderReport(TelemetryReport report, bool json)
    {
        if (json)
        {
            SessionsJson.WriteObject(ToJson(report));
            return 0;
        }

        Grid(report);
        Notes(report);
        AnsiConsole.WriteLine();
        Closing(report);
        return 0;
    }

    /// <summary>Renders a saved or cleared endpoint and returns 0.</summary>
    public static int RenderChange(TelemetryChange change, bool json)
    {
        var report = change.Report;
        if (json)
        {
            var record = ToJson(report);
            record["changed"] = change.Changed;
            SessionsJson.WriteObject(record);
            return 0;
        }

        var file = $"[{Theme.Muted}]({Markup.Escape(report.ConfigFile)})[/]";
        if (change.Cleared)
        {
            Theme.Line(change.Changed
                ? $"{Theme.Done}Removed the telemetry endpoint and its headers. {file}"
                : $"{Theme.Done}Already done: no telemetry endpoint is saved. {file}");
        }
        else
        {
            var headers = report.HeadersFrom == TelemetrySource.Setting
                ? $", with {Plural(report.HeaderNames.Count, "header")} [{Theme.Accent}]{Markup.Escape(string.Join(", ", report.HeaderNames))}[/] [{Theme.Muted}](values not shown)[/]"
                : "";
            var saved = report.Saved ?? "";
            Theme.Line($"{Theme.Done}Saved: hooks and commands send telemetry to [{Theme.Accent}]{Markup.Escape(saved)}[/]{headers}. {file}");
        }

        // What the shell this ran in does differently: the variable wins over the setting, and disabled wins over both.
        foreach (var note in report.Notes.Where(n => n.Code is "disabled" or "off" or "settingOverridden" or "invalidVariable" or "configUnreadable"))
            Theme.Line($"  - {Markup.Escape(note.Message)}");
        if (change.Cleared && report.On && report.Source == TelemetrySource.Relay)
            Theme.Line($"  - Telemetry still goes through the relay of the registry you are signed in to ({Markup.Escape(report.Registry!)}). `protostar telemetry off` stops it.");
        else if (change.Cleared && report.On)
            Theme.Line($"  - Telemetry is still on in this shell: {CliTelemetry.EndpointVariable} sends it to {Markup.Escape(report.Endpoint!)}.");
        return 0;
    }

    /// <summary>Renders <c>telemetry off</c> or <c>telemetry on</c> and returns 0.</summary>
    public static int RenderSwitch(TelemetrySwitch change, bool json)
    {
        var report = change.Report;
        if (json)
        {
            var record = ToJson(report);
            record["changed"] = change.Changed;
            SessionsJson.WriteObject(record);
            return 0;
        }

        var file = $"[{Theme.Muted}]({Markup.Escape(report.ConfigFile)})[/]";
        if (change.Off)
        {
            Theme.Line(change.Changed
                ? $"{Theme.Done}Telemetry is off: no command or hook on this machine sends any, whatever endpoint or relay is configured. {file}"
                : $"{Theme.Done}Already done: telemetry is off. {file}");
            Theme.Line($"  `protostar telemetry on` turns it back on.");
            return 0;
        }

        Theme.Line(change.Changed ? $"{Theme.Done}Telemetry is no longer turned off. {file}" : $"{Theme.Done}Already done: telemetry is not turned off. {file}");
        Theme.Line(report.On
            ? $"  It goes to [{Theme.Accent}]{Markup.Escape(report.Endpoint!)}[/] [{Theme.Muted}](from {Markup.Escape(From(report))})[/]."
            : $"  It is still off: {Markup.Escape(Reason(report))}.");
        return 0;
    }

    /// <summary>Renders a refused <c>telemetry endpoint</c> (nothing was saved) and returns 1.</summary>
    public static int RenderRefused(string code, string message, bool json)
    {
        if (json)
            return SessionsJson.Error(code, message);
        Theme.Line($"{Theme.Failed}[{Theme.Fail}]{Markup.Escape(message)}[/]");
        return 1;
    }

    /// <summary>Renders <c>telemetry test</c>: 0 when the collector accepted the span, 1 when it did not or telemetry is off.</summary>
    public static int RenderTest(TelemetryTest test, bool json)
    {
        var report = test.Report;
        if (test.Result is not { } result)
        {
            var why = $"Telemetry is off ({Reason(report)}), so nothing was sent. `protostar telemetry` says how to turn it on.";
            if (json)
                return SessionsJson.Error(Off, why);
            Theme.Line($"{Theme.NothingYet}{Markup.Escape(why)}");
            return 1;
        }

        var outcome = result.Accepted ? "accepted" : result.Elapsed >= test.Deadline ? "timedOut" : "refused";
        if (json)
        {
            var record = new JsonObject
            {
                ["accepted"] = result.Accepted,
                ["outcome"] = outcome,
                ["endpoint"] = report.Endpoint,
                ["source"] = Camel(report.Source),
                ["protocol"] = report.Protocol,
                ["elapsedMs"] = (long)result.Elapsed.TotalMilliseconds,
                ["deadlineMs"] = (long)test.Deadline.TotalMilliseconds,
            };
            SessionsJson.WriteObject(record);
            return result.Accepted ? 0 : 1;
        }

        var where = $"[{Theme.Accent}]{Markup.Escape(report.Endpoint!)}[/] [{Theme.Muted}]({report.Protocol}, from {Markup.Escape(From(report))})[/]";
        var collector = report.Source == TelemetrySource.Relay ? "the registry's relay" : "the collector";
        if (result.Accepted)
        {
            Theme.Line($"{Theme.Done}[{Theme.Ok}]Accepted:[/] {collector} at {where} took a test span in {Milliseconds(result.Elapsed)}.");
            return 0;
        }

        Theme.Line(outcome == "timedOut"
            ? $"{Theme.Failed}[{Theme.Fail}]Not accepted:[/] {collector} at {where} did not answer within {Seconds(test.Deadline)}."
            : $"{Theme.Failed}[{Theme.Fail}]Not accepted:[/] {collector} at {where} refused the test span or could not be reached, after {Milliseconds(result.Elapsed)}.");
        Theme.Line(report.Source == TelemetrySource.Relay
            ? "  The relay refuses a sign-in it does not accept, and drops what it cannot take (too large, too many at once, its queue full). Check `protostar status`, or try again in a minute."
            : $"  Check the address and port (4318 for http/protobuf, 4317 for grpc), {CliTelemetry.ProtocolVariable}, and any headers the collector needs.");
        return 1;
    }

    /// <summary>The <c>Telemetry</c> row of <c>protostar status</c>, as markup.</summary>
    public static string StatusLine(TelemetryReport report) => report.On
        ? $"[{Theme.Ok}]on[/], to {Markup.Escape(report.Endpoint!)} [{Theme.Muted}](from {Markup.Escape(From(report))})[/]"
        : $"off [{Theme.Muted}]({Markup.Escape(Reason(report))}; `protostar telemetry` says more)[/]";

    /// <summary>The <c>telemetry</c> field of <c>protostar status --json</c>.</summary>
    public static JsonObject StatusJson(TelemetryReport report)
    {
        var json = new JsonObject { ["on"] = report.On, ["source"] = Camel(report.Source) };
        if (report.Endpoint is { } endpoint)
            json["endpoint"] = endpoint;
        if (report.Registry is { } registry)
            json["registry"] = registry;
        if (!report.On)
            json["reason"] = Reason(report);
        return json;
    }

    /// <summary>The report as <c>protostar telemetry --json</c> prints it.</summary>
    internal static JsonObject ToJson(TelemetryReport report)
    {
        var json = new JsonObject
        {
            ["on"] = report.On,
            ["source"] = Camel(report.Source),
        };
        if (report.Endpoint is { } endpoint)
            json["endpoint"] = endpoint;
        json["protocol"] = report.Protocol;
        json["headers"] = new JsonArray([.. report.HeaderNames.Select(n => (JsonNode)JsonValue.Create(n)!)]);
        if (report.HeadersFrom != TelemetrySource.None)
            json["headersFrom"] = Camel(report.HeadersFrom);
        if (report.Disabled)
            json["disabled"] = true;
        if (report.Off)
            json["off"] = true;
        if (report.Registry is { } registry)
            json["registry"] = registry;
        if (report.Saved is { } saved)
            json["saved"] = saved;
        json["configFile"] = report.ConfigFile;
        json["notes"] = new JsonArray([.. report.Notes.Select(n => (JsonNode)new JsonObject { ["code"] = n.Code, ["message"] = n.Message })]);
        return json;
    }

    private static void Grid(TelemetryReport report)
    {
        var grid = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(2)).AddColumn();
        grid.AddRow($"[{Theme.Muted}]Telemetry[/]", report.On ? $"[{Theme.Ok}]on[/]" : $"off [{Theme.Muted}]({Markup.Escape(Reason(report))})[/]");
        grid.AddRow($"[{Theme.Muted}]Endpoint[/]", report.Endpoint is { } endpoint
            ? $"[{Theme.Accent}]{Markup.Escape(endpoint)}[/] [{Theme.Muted}](from {Markup.Escape(From(report))})[/]"
            : "none");
        if (report.Saved is { } saved && report.Source != TelemetrySource.Setting)
            grid.AddRow($"[{Theme.Muted}]Saved[/]", $"{Markup.Escape(saved)} [{Theme.Muted}]({TelemetryReport.EndpointSetting}, not in use)[/]");
        grid.AddRow($"[{Theme.Muted}]Protocol[/]", report.Protocol);
        grid.AddRow($"[{Theme.Muted}]Headers[/]", report.HeaderNames.Count == 0
            ? "none"
            : $"{Markup.Escape(string.Join(", ", report.HeaderNames))} [{Theme.Muted}](from {HeadersFrom(report.HeadersFrom)}; values are never shown)[/]");
        AnsiConsole.Write(grid);
    }

    private static void Notes(TelemetryReport report)
    {
        // The reason it is off is already on the first row; the rest are worth reading.
        var notes = report.Notes.Where(n => n.Code is not ("disabled" or "off")).ToList();
        if (notes.Count == 0)
            return;
        AnsiConsole.WriteLine();
        foreach (var note in notes)
            Theme.Line($"  - {Markup.Escape(note.Message)}");
    }

    private static void Closing(TelemetryReport report)
    {
        if (report.On && report.Source == TelemetrySource.Relay)
            Theme.Line($"{Theme.Done}Every protostar command and hook on this machine sends its trace through the registry you are signed in to, which forwards it to its collector. An endpoint of your own wins over it; `protostar telemetry off` stops it.");
        else if (report.On && report.Source == TelemetrySource.Setting)
            Theme.Line($"{Theme.Done}Every protostar command and hook on this machine sends its trace there. `protostar telemetry test` checks that the collector accepts it.");
        else if (report.On)
            Theme.Line(report.Saved is null
                ? $"{Theme.Done}Commands run from this shell send their trace there. Hooks run with your harness's environment: to have them send too, run `protostar telemetry endpoint URL`."
                : $"{Theme.Done}Commands run from this shell send their trace there. Hooks run with your harness's environment, so they use the saved setting unless it sets the variable too.");
        else if (report.Disabled)
            Theme.Line($"{Theme.NothingYet}Nothing is sent while {CliTelemetry.DisabledVariable} is true.");
        else if (report.Off)
            Theme.Line($"{Theme.NothingYet}Nothing is sent until `protostar telemetry on`.");
        else if (report.Notes.Any(n => n.Code is "invalidVariable" or "invalidSetting"))
            Theme.Line($"{Theme.Warning}[{Theme.Warn}]Nothing is sent[/] until the endpoint is fixed: `protostar telemetry endpoint URL` saves a new one.");
        else
            Theme.Line($"{Theme.NothingYet}Nothing is sent. `protostar telemetry endpoint URL` saves an endpoint for every command and hook, such as http://localhost:4318.");
    }

    // Why it is off, in a few words.
    private static string Reason(TelemetryReport report) =>
        report.Disabled ? $"{CliTelemetry.DisabledVariable} is true"
        : report.Off ? "turned off with `protostar telemetry off`"
        : report.Notes.Any(n => n.Code == "invalidVariable") ? $"{CliTelemetry.EndpointVariable} is not a usable URL"
        : report.Notes.Any(n => n.Code == "invalidSetting") ? $"{TelemetryReport.EndpointSetting} is not a usable URL"
        : "no endpoint is configured";

    private static string From(TelemetryReport report) => report.Source switch
    {
        TelemetrySource.Environment => report.Saved is null ? CliTelemetry.EndpointVariable : $"{CliTelemetry.EndpointVariable}, which wins over the setting",
        TelemetrySource.Relay => $"the relay of {report.Registry}, the registry you are signed in to",
        _ => $"{TelemetryReport.EndpointSetting} in {report.ConfigFile}",
    };

    private static string HeadersFrom(TelemetrySource source) => source switch
    {
        TelemetrySource.Environment => TelemetryReport.HeadersVariable,
        TelemetrySource.Relay => "your sign-in",
        _ => TelemetryReport.HeadersSetting,
    };

    private static string Camel(TelemetrySource source) => source switch
    {
        TelemetrySource.Environment => "environment",
        TelemetrySource.Setting => "setting",
        TelemetrySource.Relay => "relay",
        _ => "none",
    };

    private static string Plural(int count, string what) => count == 1 ? what : what + "s";

    private static string Milliseconds(TimeSpan elapsed) => $"{elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms";

    private static string Seconds(TimeSpan deadline) => $"{deadline.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s";
}
