using System.Text.Json.Serialization;

namespace DotVm.Core.Metadata;

// Shapes of Microsoft's release metadata:
//   https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json
//   https://builds.dotnet.microsoft.com/dotnet/release-metadata/<channel>/releases.json
// Only the fields dotvm uses are mapped.

public sealed class ReleasesIndex
{
    [JsonPropertyName("releases-index")]
    public List<ChannelInfo> Channels { get; set; } = [];
}

public sealed class ChannelInfo
{
    [JsonPropertyName("channel-version")]
    public string ChannelVersion { get; set; } = string.Empty;

    [JsonPropertyName("latest-sdk")]
    public string? LatestSdk { get; set; }

    [JsonPropertyName("support-phase")]
    public string? SupportPhase { get; set; }

    [JsonPropertyName("release-type")]
    public string? ReleaseType { get; set; }

    [JsonPropertyName("releases.json")]
    public string? ReleasesJson { get; set; }
}

public sealed class ChannelReleases
{
    [JsonPropertyName("channel-version")]
    public string ChannelVersion { get; set; } = string.Empty;

    [JsonPropertyName("support-phase")]
    public string? SupportPhase { get; set; }

    [JsonPropertyName("releases")]
    public List<Release> Releases { get; set; } = [];
}

public sealed class Release
{
    [JsonPropertyName("release-version")]
    public string ReleaseVersion { get; set; } = string.Empty;

    [JsonPropertyName("sdk")]
    public SdkInfo? Sdk { get; set; }

    [JsonPropertyName("sdks")]
    public List<SdkInfo>? Sdks { get; set; }
}

public sealed class SdkInfo
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("runtime-version")]
    public string? RuntimeVersion { get; set; }

    [JsonPropertyName("vs-version")]
    public string? VsVersion { get; set; }

    [JsonPropertyName("files")]
    public List<ReleaseFile> Files { get; set; } = [];
}

public sealed class ReleaseFile
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("rid")]
    public string? Rid { get; set; }

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("hash")]
    public string? Hash { get; set; }
}

[JsonSourceGenerationOptions(ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(ReleasesIndex))]
[JsonSerializable(typeof(ChannelReleases))]
internal sealed partial class MetadataJsonContext : JsonSerializerContext;
