using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Protostar.Cli.Update;

/// <summary>One change in a release, as one bullet of <c>CHANGELOG.md</c> reads once its links are taken out.</summary>
/// <param name="Group">The heading it is under, such as <c>Features</c> or <c>Bug Fixes</c>.</param>
/// <param name="Scope">The conventional commit scope (<c>cli</c>), when it had one.</param>
/// <param name="Text">The change, as plain text.</param>
internal sealed record ReleaseChange(string Group, string? Scope, string Text);

/// <summary>A release's section of <c>CHANGELOG.md</c>.</summary>
/// <param name="Version">Its version, always one <see cref="ReleaseVersion.Parse"/> reads.</param>
/// <param name="Date">The date in its heading, as written (<c>2026-12-14</c>).</param>
internal sealed record ReleaseSection(string Version, string? Date, IReadOnlyList<ReleaseChange> Changes)
{
    [JsonIgnore]
    public ReleaseVersion Parsed => ReleaseVersion.Parse(Version)!;
}

/// <summary>What <c>protostar changelog --json</c> prints.</summary>
/// <param name="Version">The protostar that printed it; absent when its version is not one a release could have.</param>
/// <param name="Since">The <c>--since</c> version, when one was given.</param>
/// <param name="Releases">The releases asked for, newest first.</param>
/// <param name="Changelog">Where the whole changelog is on GitHub.</param>
/// <param name="Unreleased">
/// An edge build's changes since the newest release it contains, when it was built with them (<see cref="ReleaseNotes.Unreleased"/>);
/// absent otherwise, and with <c>--since</c>.
/// </param>
internal sealed record ReleaseNotesJson(
    string? Version, string? Since, IReadOnlyList<ReleaseSection> Releases, string Changelog, IReadOnlyList<ReleaseChange>? Unreleased = null);

/// <summary>The release notes this build carries: its own <c>CHANGELOG.md</c>, embedded when it was built.</summary>
/// <remarks>
/// The file is written by release-please from conventional commits (ADR 0005). Reading it never fails: a missing,
/// empty or malformed file is a build with no notes, and a section whose heading has no version is left out.
/// </remarks>
internal sealed partial class ReleaseNotes
{
    public const string ChangelogUrl = "https://github.com/voidprojectssoftware/protostar-cli/blob/main/CHANGELOG.md";

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public ReleaseNotes(IReadOnlyList<ReleaseSection> releases, IReadOnlyList<ReleaseChange>? unreleased = null)
    {
        Releases = [.. releases.OrderByDescending(r => r.Parsed)];
        Unreleased = unreleased ?? [];
    }

    /// <summary>Every release in the file, newest first.</summary>
    public IReadOnlyList<ReleaseSection> Releases { get; }

    /// <summary>For an edge build, the changes merged since the newest release it contains; empty for a release and a local build.</summary>
    /// <remarks>
    /// The edge workflow writes the subjects of the commits since the last release tag to a file and embeds it
    /// (<c>EdgeChangesFile</c>), so <c>protostar changelog</c> on edge shows what is new in it, not only the last release's
    /// notes (council wave 4). Only the kinds release-please lists are kept: features, fixes and performance.
    /// </remarks>
    public IReadOnlyList<ReleaseChange> Unreleased { get; }

    /// <summary>The notes embedded in this binary; none when the resource is missing.</summary>
    public static ReleaseNotes Embedded()
    {
        var notes = Parse(Resource("CHANGELOG.md"));
        return Resource("EDGE-CHANGES.txt") is { } edge ? new ReleaseNotes(notes.Releases, ParseCommits(edge)) : notes;
    }

    private static string? Resource(string name)
    {
        using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream(name);
        if (stream is null)
            return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Reads conventional commit subjects, one a line, newest first, as release-please would list them.</summary>
    /// <remarks>
    /// <c>feat(cli): a thing (#12) (#34)</c> is a feature of scope <c>cli</c>, "a thing": the pull request numbers at the end go,
    /// as the changelog's links do. Any other kind (<c>test</c>, <c>chore</c>, <c>docs</c>) and any line that is not a
    /// conventional commit is left out, as release-please leaves it out of a release.
    /// </remarks>
    public static IReadOnlyList<ReleaseChange> ParseCommits(string? subjects)
    {
        var changes = new List<ReleaseChange>();
        foreach (var line in (subjects ?? "").Split('\n'))
        {
            if (Commit().Match(line.Trim()) is not { Success: true } commit)
                continue;
            var group = commit.Groups["type"].Value switch
            {
                "feat" => "Features",
                "fix" => "Bug Fixes",
                "perf" => "Performance Improvements",
                _ => null,
            };
            var text = Whitespace().Replace(PullRequests().Replace(commit.Groups["text"].Value, ""), " ").Trim();
            if (group is not null && text.Length > 0)
                changes.Add(new ReleaseChange(group, commit.Groups["scope"].Success ? commit.Groups["scope"].Value : null, text));
        }

        // Grouped as a release is, Features first; newest first within each group.
        string[] order = ["Features", "Bug Fixes", "Performance Improvements"];
        return [.. changes.OrderBy(c => Array.IndexOf(order, c.Group))];
    }

    /// <summary>The newest release no newer than <paramref name="version"/>: its own, or for an edge build the newest it contains.</summary>
    /// <param name="version">The running version; <c>null</c> for the newest of all.</param>
    public ReleaseSection? For(ReleaseVersion? version) =>
        Releases.FirstOrDefault(r => version is null || r.Parsed.CompareTo(version) <= 0);

    /// <summary>The releases after <paramref name="after"/> up to and including <paramref name="upTo"/>, newest first.</summary>
    /// <param name="upTo"><c>null</c> for no upper bound.</param>
    /// <remarks>Sections are stable versions only, so between two edge builds with no release between them there are none.</remarks>
    public IReadOnlyList<ReleaseSection> Between(ReleaseVersion after, ReleaseVersion? upTo) =>
        [.. Releases.Where(r => r.Parsed.CompareTo(after) > 0 && (upTo is null || r.Parsed.CompareTo(upTo) <= 0))];

    /// <summary>Reads release-please's <c>CHANGELOG.md</c>.</summary>
    public static ReleaseNotes Parse(string? markdown)
    {
        var releases = new List<ReleaseSection>();
        string? version = null, date = null, group = null;
        var changes = new List<ReleaseChange>();
        string? entry = null;

        void EndEntry()
        {
            if (entry is not null && Change(group ?? "Changes", entry) is { } change)
                changes.Add(change);
            entry = null;
        }

        void EndRelease()
        {
            EndEntry();
            if (version is not null && releases.All(r => r.Version != version))
                releases.Add(new ReleaseSection(version, date, [.. changes]));
            version = date = group = null;
            changes = [];
        }

        foreach (var raw in (markdown ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("## ", StringComparison.Ordinal) || line == "##")
            {
                EndRelease();
                if (ReleaseHeading().Match(line) is { Success: true } heading && ReleaseVersion.Parse(heading.Groups["version"].Value) is not null)
                {
                    version = heading.Groups["version"].Value;
                    date = heading.Groups["date"].Success ? heading.Groups["date"].Value : null;
                }
            }
            else if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                EndEntry();
                group = GroupName(line[4..]);
            }
            else if (line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("- ", StringComparison.Ordinal))
            {
                EndEntry();
                entry = line[2..];
            }
            else if (entry is not null && line.Length > 0 && char.IsWhiteSpace(line[0]))
            {
                entry += " " + line.Trim();
            }
            else if (line.Trim().Length == 0)
            {
                EndEntry();
            }
        }

        EndRelease();
        return new ReleaseNotes(releases);
    }

    /// <summary>Reads what <c>protostar changelog --json</c> printed; <c>null</c> when it is not that.</summary>
    public static IReadOnlyList<ReleaseSection>? FromJson(string json)
    {
        try
        {
            var notes = JsonSerializer.Deserialize<ReleaseNotesJson>(json, JsonOptions);
            return notes?.Releases?.Where(r => ReleaseVersion.Parse(r.Version) is not null && r.Changes is not null).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A bullet without its links: "**cli:** memory delete ([#164](...)) ([22406d2](...))" is scope "cli" and "memory delete".
    private static ReleaseChange? Change(string group, string bullet)
    {
        var text = IssueOrCommitLink().Replace(bullet, "");
        text = Link().Replace(text, "$1");
        string? scope = null;
        if (Scope().Match(text) is { Success: true } match)
        {
            scope = match.Groups["scope"].Value.Trim();
            text = text[match.Length..];
        }

        text = Whitespace().Replace(text, " ").Trim();
        return text.Length == 0 ? null : new ReleaseChange(group, scope, text);
    }

    // release-please writes "### ⚠ BREAKING CHANGES"; the symbol is decoration.
    private static string GroupName(string heading) => heading.Trim().TrimStart('⚠', ' ').Trim();

    // "## [0.10.0](https://...compare/v0.9.0...v0.10.0) (2026-12-14)", or "## 0.1.0 (2026-06-04)" for a first release.
    [GeneratedRegex(@"\A##\s+\[?v?(?<version>[0-9][0-9A-Za-z.\-]*)\]?(?:\([^)]*\))?(?:\s+\((?<date>[^)]*)\))?", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseHeading();

    // "([#209](...))" and "([f078c41](...))", the tails release-please adds to every bullet.
    [GeneratedRegex(@"\s*\(\[(?:#\d+|[0-9a-f]{7,40})\]\([^)]*\)\)", RegexOptions.CultureInvariant)]
    private static partial Regex IssueOrCommitLink();

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    [GeneratedRegex(@"\A\s*\*\*(?<scope>[^*]+?):\*\*\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Scope();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    // "feat(cli)!: a thing", "fix: a thing".
    [GeneratedRegex(@"\A(?<type>[a-z]+)(?:\((?<scope>[^)]+)\))?!?:\s*(?<text>.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Commit();

    // The " (#12) (#34)" a squash merge puts at the end of a subject.
    [GeneratedRegex(@"(?:\s*\(#\d+\))+\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PullRequests();
}
