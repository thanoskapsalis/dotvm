using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace DotVm.Core;

/// <summary>
/// A .NET SDK version such as <c>10.0.303</c> or <c>11.0.100-rc.2.25502.107</c>.
/// The feature band is the hundreds digit of the patch (<c>10.0.303</c> is band <c>3xx</c>).
/// </summary>
public sealed record SdkVersion : IComparable<SdkVersion>
{
    public SdkVersion(int major, int minor, int patch, string? prerelease = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(major);
        ArgumentOutOfRangeException.ThrowIfNegative(minor);
        ArgumentOutOfRangeException.ThrowIfNegative(patch);
        Major = major;
        Minor = minor;
        Patch = patch;
        Prerelease = string.IsNullOrEmpty(prerelease) ? null : prerelease;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? Prerelease { get; }

    public int FeatureBand => Patch / 100;
    public bool IsPrerelease => Prerelease is not null;

    /// <summary>The release channel, e.g. <c>10.0</c>.</summary>
    public string Channel => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");

    public static SdkVersion Parse(string text) =>
        TryParse(text, out var version)
            ? version
            : throw new FormatException($"'{text}' is not a valid .NET SDK version.");

    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out SdkVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var span = text.Trim();
        var plus = span.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            span = span[..plus];
        }

        string? prerelease = null;
        var dash = span.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            prerelease = span[(dash + 1)..];
            span = span[..dash];
            if (prerelease.Length == 0)
            {
                return false;
            }
        }

        var parts = span.Split('.');
        if (parts.Length != 3
            || !TryParseNumber(parts[0], out var major)
            || !TryParseNumber(parts[1], out var minor)
            || !TryParseNumber(parts[2], out var patch))
        {
            return false;
        }

        version = new SdkVersion(major, minor, patch, prerelease);
        return true;
    }

    private static bool TryParseNumber(string s, out int value) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    public int CompareTo(SdkVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // A stable release sorts after any prerelease of the same version.
        if (Prerelease is null) return other.Prerelease is null ? 0 : 1;
        if (other.Prerelease is null) return -1;
        return ComparePrerelease(Prerelease, other.Prerelease);
    }

    private static int ComparePrerelease(string a, string b)
    {
        var left = a.Split('.');
        var right = b.Split('.');
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var leftIsNumber = TryParseNumber(left[i], out var l);
            var rightIsNumber = TryParseNumber(right[i], out var r);
            var c = (leftIsNumber, rightIsNumber) switch
            {
                (true, true) => l.CompareTo(r),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(left[i], right[i]),
            };
            if (c != 0) return c;
        }

        return left.Length.CompareTo(right.Length);
    }

    public static bool operator <(SdkVersion? left, SdkVersion? right) => Compare(left, right) < 0;
    public static bool operator >(SdkVersion? left, SdkVersion? right) => Compare(left, right) > 0;
    public static bool operator <=(SdkVersion? left, SdkVersion? right) => Compare(left, right) <= 0;
    public static bool operator >=(SdkVersion? left, SdkVersion? right) => Compare(left, right) >= 0;

    private static int Compare(SdkVersion? left, SdkVersion? right) =>
        left is null ? (right is null ? 0 : -1) : left.CompareTo(right);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}")
        + (Prerelease is null ? string.Empty : "-" + Prerelease);
}
