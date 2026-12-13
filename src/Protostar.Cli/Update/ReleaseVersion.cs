using System.Globalization;
using System.Text.RegularExpressions;

namespace Protostar.Cli.Update;

/// <summary>A release track, as in the install script's <c>--channel</c>.</summary>
internal enum ReleaseChannel
{
    /// <summary>The latest tagged release.</summary>
    Stable,

    /// <summary>The rolling prerelease built from the tip of <c>main</c>.</summary>
    Edge,
}

/// <summary>A version as MinVer stamps it: <c>0.6.0</c>, or <c>0.6.0-alpha.0.3</c> for an edge build. Ordered as SemVer orders them.</summary>
internal sealed partial record ReleaseVersion : IComparable<ReleaseVersion>
{
    private readonly int[] _core;
    private readonly string[] _prerelease;

    private ReleaseVersion(string text, int[] core, string[] prerelease)
    {
        Text = text;
        _core = core;
        _prerelease = prerelease;
    }

    public string Text { get; }

    /// <summary>The track a build with this version came from.</summary>
    public ReleaseChannel Channel => _prerelease.Length == 0 ? ReleaseChannel.Stable : ReleaseChannel.Edge;

    /// <summary>Reads a version without a leading <c>v</c> or build metadata; <c>null</c> when <paramref name="text"/> is not one.</summary>
    public static ReleaseVersion? Parse(string? text)
    {
        if (text is null || Pattern().Match(text) is not { Success: true } match)
            return null;

        var core = new int[3];
        for (var i = 0; i < core.Length; i++)
            if (!int.TryParse(match.Groups[i + 1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out core[i]))
                return null;
        return new ReleaseVersion(text, core, match.Groups[4].Success ? match.Groups[4].Value.Split('.') : []);
    }

    /// <inheritdoc />
    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
            return 1;

        var core = _core.AsSpan().SequenceCompareTo(other._core);
        if (core != 0)
            return core;

        // A release comes after its own prereleases.
        if (_prerelease.Length == 0 || other._prerelease.Length == 0)
            return other._prerelease.Length.CompareTo(_prerelease.Length);

        for (var i = 0; i < Math.Min(_prerelease.Length, other._prerelease.Length); i++)
        {
            var part = ComparePart(_prerelease[i], other._prerelease[i]);
            if (part != 0)
                return part;
        }

        return _prerelease.Length.CompareTo(other._prerelease.Length);
    }

    public bool Equals(ReleaseVersion? other) => CompareTo(other) == 0;

    public override int GetHashCode() => Text.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Text;

    // SemVer: numbers compare as numbers and come before words.
    private static int ComparePart(string a, string b) =>
        (long.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var x), long.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var y)) switch
        {
            (true, true) => x.CompareTo(y),
            (true, false) => -1,
            (false, true) => 1,
            _ => string.CompareOrdinal(a, b),
        };

    [GeneratedRegex(@"\A(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
