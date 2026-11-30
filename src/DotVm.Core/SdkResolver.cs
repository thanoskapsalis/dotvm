using System.Globalization;
using DotVm.Core.Metadata;

namespace DotVm.Core;

/// <summary>An SDK version picked from the release metadata, with its downloads.</summary>
public sealed record ResolvedSdk(SdkVersion Version, string? RuntimeVersion, IReadOnlyList<ReleaseFile> Files)
{
    /// <summary>Returns the installer/archive for <paramref name="target"/>.</summary>
    public ReleaseFile SelectFile(PlatformTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var suffix = target.InstallerExtension;
        var expectedName = $"dotnet-sdk-{target.Rid}{suffix}";
        var file = Files.FirstOrDefault(f =>
                       string.Equals(f.Rid, target.Rid, StringComparison.OrdinalIgnoreCase)
                       && string.Equals(f.Name, expectedName, StringComparison.OrdinalIgnoreCase))
                   ?? Files.FirstOrDefault(f =>
                       string.Equals(f.Rid, target.Rid, StringComparison.OrdinalIgnoreCase)
                       && f.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (file is null)
        {
            throw new DotVmException(
                $".NET SDK {Version} has no {suffix} download for {target.Rid}.",
                ExitCodes.NotFound);
        }

        if (string.IsNullOrWhiteSpace(file.Hash))
        {
            throw new DotVmException(
                $"The {file.Name} download for .NET SDK {Version} has no published SHA-512 hash; refusing to install it.",
                ExitCodes.VerificationFailed);
        }

        return file;
    }
}

/// <summary>Turns a <see cref="VersionSpec"/> into one concrete SDK using the release metadata.</summary>
public sealed class SdkResolver
{
    private readonly IReleaseMetadataSource _source;

    public SdkResolver(IReleaseMetadataSource source) => _source = source;

    public async Task<ResolvedSdk> ResolveAsync(VersionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var channels = await _source.GetChannelsAsync(cancellationToken).ConfigureAwait(false);

        var candidates = channels.Where(c => ChannelMatches(spec, c.ChannelVersion)).ToList();
        if (candidates.Count == 0)
        {
            throw new DotVmException($"Microsoft has not released .NET {DescribeMajor(spec)}.", ExitCodes.NotFound);
        }

        var sdks = new List<(SdkVersion Version, SdkInfo Info)>();
        foreach (var channel in candidates)
        {
            var releases = await _source.GetChannelReleasesAsync(channel, cancellationToken).ConfigureAwait(false);
            foreach (var release in releases.Releases)
            {
                var all = release.Sdks is { Count: > 0 } ? release.Sdks : release.Sdk is null ? [] : [release.Sdk];
                foreach (var info in all)
                {
                    if (SdkVersion.TryParse(info.Version, out var version) && spec.Matches(version))
                    {
                        sdks.Add((version, info));
                    }
                }
            }
        }

        if (sdks.Count == 0)
        {
            throw new DotVmException(spec switch
            {
                VersionSpec.Exact e => $".NET SDK {e.Version} does not exist in Microsoft's release metadata.",
                VersionSpec.FeatureBand b => $"No stable .NET SDK has been released in the {b} feature band.",
                _ => $"No stable .NET {spec} SDK has been released yet.",
            }, ExitCodes.NotFound);
        }

        var best = sdks.MaxBy(s => s.Version)!;
        return new ResolvedSdk(best.Version, best.Info.RuntimeVersion, best.Info.Files);
    }

    private static bool ChannelMatches(VersionSpec spec, string channelVersion)
    {
        var parts = channelVersion.Split('.');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        return spec switch
        {
            VersionSpec.Exact e => e.Version.Major == major && e.Version.Minor == minor,
            VersionSpec.Major m => m.Value == major,
            VersionSpec.FeatureBand b => b.MajorVersion == major && b.Minor == minor,
            _ => false,
        };
    }

    private static string DescribeMajor(VersionSpec spec) => spec switch
    {
        VersionSpec.Exact e => e.Version.Channel,
        VersionSpec.FeatureBand b => b.Channel,
        _ => spec.ToString(),
    };
}
