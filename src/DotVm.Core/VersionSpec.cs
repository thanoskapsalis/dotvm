using System.Globalization;
using System.Text.RegularExpressions;

namespace DotVm.Core;

/// <summary>
/// What the user asked to install: an exact version (<c>10.0.303</c>), a major (<c>10</c>)
/// or a feature band (<c>10.0.3xx</c>). Only stable releases are supported in v1.
/// </summary>
public abstract partial record VersionSpec
{
    public sealed record Exact(SdkVersion Version) : VersionSpec
    {
        public override bool Matches(SdkVersion version) => version == Version;
        public override string ToString() => Version.ToString();
    }

    public sealed record Major(int Value) : VersionSpec
    {
        public override bool Matches(SdkVersion version) => !version.IsPrerelease && version.Major == Value;
        public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    }

    public sealed record FeatureBand(int MajorVersion, int Minor, int Band) : VersionSpec
    {
        public override bool Matches(SdkVersion version) =>
            !version.IsPrerelease
            && version.Major == MajorVersion
            && version.Minor == Minor
            && version.FeatureBand == Band;

        public string Channel => string.Create(CultureInfo.InvariantCulture, $"{MajorVersion}.{Minor}");
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{MajorVersion}.{Minor}.{Band}xx");
    }

    public abstract bool Matches(SdkVersion version);

    private const string Usage =
        "Use an exact version (10.0.303), a major version (10) or a feature band (10.0.3xx).";

    public static VersionSpec Parse(string? input)
    {
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            throw new DotVmException($"No version given. {Usage}", ExitCodes.InvalidInput);
        }

        var lower = text.ToLowerInvariant();
        if (lower is "latest" or "lts" or "sts" or "nightly" or "preview" || lower.Contains('@', StringComparison.Ordinal))
        {
            throw new DotVmException(
                $"'{text}' is not supported yet: dotvm v1 only installs stable releases. {Usage}",
                ExitCodes.InvalidInput);
        }

        if (MajorPattern().IsMatch(text))
        {
            return new Major(int.Parse(text, CultureInfo.InvariantCulture));
        }

        var band = BandPattern().Match(text);
        if (band.Success)
        {
            return new FeatureBand(
                int.Parse(band.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(band.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(band.Groups[3].Value, CultureInfo.InvariantCulture));
        }

        if (SdkVersion.TryParse(text, out var version))
        {
            if (version.IsPrerelease)
            {
                throw new DotVmException(
                    $"'{text}' is a preview release. dotvm v1 only installs stable releases.",
                    ExitCodes.InvalidInput);
            }

            return new Exact(version);
        }

        throw new DotVmException($"'{text}' is not a valid version. {Usage}", ExitCodes.InvalidInput);
    }

    /// <summary>Parses a value that must be one exact, stable SDK version (used by <c>remove</c>).</summary>
    public static SdkVersion ParseExact(string? input)
    {
        if (!SdkVersion.TryParse(input, out var version))
        {
            throw new DotVmException(
                $"'{input}' is not an exact SDK version. Use the full version, e.g. 10.0.303 (see 'dotvm list sdks').",
                ExitCodes.InvalidInput);
        }

        return version;
    }

    [GeneratedRegex(@"^\d{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex MajorPattern();

    [GeneratedRegex(@"^(\d{1,4})\.(\d{1,4})\.(\d)xx$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BandPattern();
}
