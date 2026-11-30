using System.Net.Http.Json;
using System.Text.Json;

namespace DotVm.Core.Metadata;

public interface IReleaseMetadataSource
{
    Task<IReadOnlyList<ChannelInfo>> GetChannelsAsync(CancellationToken cancellationToken);
    Task<ChannelReleases> GetChannelReleasesAsync(ChannelInfo channel, CancellationToken cancellationToken);
}

/// <summary>Reads Microsoft's official release metadata over HTTPS.</summary>
public sealed class HttpReleaseMetadataSource : IReleaseMetadataSource
{
    public static readonly Uri DefaultIndexUri =
        new("https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json");

    private readonly HttpClient _http;
    private readonly Uri _indexUri;

    public HttpReleaseMetadataSource(HttpClient http, Uri? indexUri = null)
    {
        _http = http;
        _indexUri = indexUri ?? DefaultIndexUri;
    }

    public async Task<IReadOnlyList<ChannelInfo>> GetChannelsAsync(CancellationToken cancellationToken)
    {
        var index = await GetAsync(_indexUri, MetadataJsonContext.Default.ReleasesIndex, cancellationToken).ConfigureAwait(false);
        return index.Channels;
    }

    public async Task<ChannelReleases> GetChannelReleasesAsync(ChannelInfo channel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (string.IsNullOrEmpty(channel.ReleasesJson))
        {
            throw new DotVmException($"Release metadata for .NET {channel.ChannelVersion} has no releases.json link.");
        }

        var uri = Downloads.RequireHttps(channel.ReleasesJson);
        return await GetAsync(uri, MetadataJsonContext.Default.ChannelReleases, cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> GetAsync<T>(Uri uri, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _http.GetFromJsonAsync(uri, typeInfo, cancellationToken).ConfigureAwait(false);
            return result ?? throw new DotVmException($"Empty release metadata from {uri}.");
        }
        catch (HttpRequestException ex)
        {
            throw new DotVmException($"Could not download release metadata from {uri}: {ex.Message}", ex);
        }
        catch (JsonException ex)
        {
            throw new DotVmException($"Release metadata from {uri} could not be read: {ex.Message}", ex);
        }
    }
}
